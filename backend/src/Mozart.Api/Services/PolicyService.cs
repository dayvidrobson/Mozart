using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;

namespace Mozart.Api.Services;

public record RuleInput(string? RuleKey, string RuleName, string? Description, string? SuccessEvent, string AuthoringMode,
    string? Expression, JsonNode? ConditionTree, bool Enabled = true, string? Tags = null);

public record PolicyDraftInput(string Name, string? Description, string DefaultResult, string? Tags, List<int> BureauIds,
    List<RuleInput> Rules, string? ChangeNote);

public record PolicyCreateInput(string Name, string? Description);

public record PolicyTestInput(List<RuleInput> Rules, string DefaultResult, List<int> BureauIds, JsonNode? Input, Dictionary<string, JsonNode?>? Bureaus, JsonNode? Context = null);

public record CompileInput(string AuthoringMode, string? Expression, JsonNode? ConditionTree, List<int>? BureauIds);

public record TestCaseInput(string Name, JsonNode? Input, string ExpectedResult);

public class PolicyService : IVersionedHandler
{
    private readonly MozartDbContext _db;
    private readonly CurrentUser _user;
    private readonly FieldCatalog _fields;

    public PolicyService(MozartDbContext db, CurrentUser user, FieldCatalog fields)
    {
        _db = db; _user = user; _fields = fields;
    }

    public string EntityType => "POLICY";

    public static string ResultLabel(string? r) => r switch
    {
        RuleResults.Approved => "Aprovado", RuleResults.Rejected => "Reprovado", RuleResults.Pending => "Análise", null => "", _ => r
    };

    // ------------------------------------------------------------------ leitura
    public async Task<List<object>> ListAsync(string? q, int? bureauId, string? situation)
    {
        var policies = await _db.Policies.OrderBy(p => p.PolicyName).ToListAsync();
        var versions = await _db.PolicyVersions.Include(v => v.BureauRows)
            .Select(v => new { v.Id, v.PolicyId, v.VersionNumber, v.Status, v.PolicyDescription, Rules = v.RuleRows.Count, Bureaus = v.BureauRows.Select(b => b.BureauId).ToList() })
            .ToListAsync();
        var bureaus = await _db.Bureaus.ToDictionaryAsync(b => b.Id, b => b.Name);
        var usage = await UsageAsync(null);
        var result = new List<object>();
        foreach (var p in policies)
        {
            var current = versions.FirstOrDefault(v => v.Id == p.CurrentVersionId);
            var inflight = versions.FirstOrDefault(v => v.PolicyId == p.PolicyId && v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
            var shown = current ?? inflight;
            var bIds = shown?.Bureaus ?? new();
            if (!string.IsNullOrWhiteSpace(q) && !p.PolicyName.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !(p.PolicyDescription ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            if (bureauId.HasValue && !bIds.Contains(bureauId.Value)) continue;
            if (situation == "draft" && inflight?.Status != VersionStatus.Draft) continue;
            if (situation == "pending" && inflight?.Status != VersionStatus.PendingApproval) continue;
            if (situation == "published" && current == null) continue;
            var used = usage.Where(u => u.PolicyId == p.PolicyId).ToList();
            result.Add(new
            {
                Id = p.PolicyId, Name = p.PolicyName, Description = p.PolicyDescription, p.Enabled,
                RulesCount = shown?.Rules ?? 0,
                Bureaus = bIds.Select(id => bureaus.GetValueOrDefault(id)).Where(n => n != null).ToList(),
                CurrentVersionNumber = current?.VersionNumber,
                InFlightVersionNumber = inflight?.VersionNumber, InFlightStatus = inflight?.Status,
                InFlightStatusLabel = inflight == null ? null : ApprovalService.StatusLabel(inflight.Status),
                UsedInCount = used.Select(u => u.WorkflowId).Distinct().Count(),
            });
        }
        return result;
    }

    private record Usage(int PolicyId, int WorkflowId, string WorkflowName, string Mode, int? PinnedVersionId, int? PinnedVersionNumber, int WorkflowVersionNumber);

    // Workflows (versão em produção) que usam a política
    private async Task<List<Usage>> UsageAsync(int? policyId)
    {
        var rows = await (from s in _db.Steps
                          join wv in _db.WorkflowVersions on s.WorkflowVersionId equals wv.Id
                          join w in _db.Workflows on wv.WorkflowId equals w.WorkflowId
                          where s.PolicyId != null && w.CurrentVersionId == wv.Id && (policyId == null || s.PolicyId == policyId)
                          select new { PolicyId = s.PolicyId!.Value, w.WorkflowId, w.WorkflowName, s.VersionMode, s.PolicyVersionId, wv.VersionNumber })
            .ToListAsync();
        var pinned = rows.Where(r => r.PolicyVersionId.HasValue).Select(r => r.PolicyVersionId!.Value).Distinct().ToList();
        var numbers = await _db.PolicyVersions.Where(v => pinned.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VersionNumber);
        return rows.Select(r => new Usage(r.PolicyId, r.WorkflowId, r.WorkflowName, r.VersionMode ?? "FOLLOW_CURRENT",
            r.PolicyVersionId, r.PolicyVersionId.HasValue ? numbers.GetValueOrDefault(r.PolicyVersionId.Value) : null, r.VersionNumber)).ToList();
    }

    public async Task<object> GetAsync(int id, int? versionId)
    {
        var p = await _db.Policies.FindAsync(id) ?? throw new DomainException("Política não encontrada.", 404);
        var all = await _db.PolicyVersions.Where(v => v.PolicyId == id).OrderByDescending(v => v.VersionNumber).ToListAsync();
        var inflight = all.FirstOrDefault(v => v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
        var shownId = versionId ?? inflight?.Id ?? p.CurrentVersionId ?? all.FirstOrDefault()?.Id;
        var shown = shownId == null ? null : await LoadVersion(shownId.Value);
        var current = p.CurrentVersionId == null ? null : await LoadVersion(p.CurrentVersionId.Value);
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var usage = await UsageAsync(id);
        var pendingCr = inflight == null ? null : await _db.ChangeRequestItems
            .Where(i => i.EntityType == EntityType && i.VersionId == inflight.Id)
            .Join(_db.ChangeRequests, i => i.ChangeRequestId, c => c.Id, (i, c) => new { c.Id, c.Status })
            .FirstOrDefaultAsync();
        var bureauIds = shown?.BureauRows.Select(b => b.BureauId).ToList() ?? new();

        return new
        {
            Id = p.PolicyId, Name = p.PolicyName, Description = p.PolicyDescription, p.Tags, p.Enabled,
            CurrentVersionId = p.CurrentVersionId, CurrentVersionNumber = current?.VersionNumber,
            Editing = shown == null ? null : ToDto(shown, current),
            IsEditable = shown != null && shown.Status == VersionStatus.Draft || (shown != null && shown.Id == p.CurrentVersionId && inflight == null),
            InFlight = inflight == null ? null : new { inflight.Id, inflight.VersionNumber, inflight.Status, StatusLabel = ApprovalService.StatusLabel(inflight.Status) },
            ChangeRequest = pendingCr,
            Versions = all.Select(v => new
            {
                v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status), v.ChangeNote,
                v.CreatedAt, CreatedBy = users.GetValueOrDefault(v.CreatedBy), v.PublishedAt,
                PublishedBy = v.PublishedBy.HasValue ? users.GetValueOrDefault(v.PublishedBy.Value) : null,
                BasedOn = all.FirstOrDefault(b => b.Id == v.BasedOnVersionId)?.VersionNumber,
                CanRollback = v.Status is VersionStatus.Retired && inflight == null,
            }),
            UsedIn = usage.Select(u => new
            {
                u.WorkflowId, u.WorkflowName, u.Mode, u.PinnedVersionNumber,
                Label = u.Mode == "PINNED" ? $"fixado na v{u.PinnedVersionNumber}" : "segue a versão publicada"
            }),
            TestCases = await TestCasesAsync(id),
            Fields = await _fields.ListAsync(bureauIds),
        };
    }

    private async Task<PolicyVersion?> LoadVersion(int id) =>
        await _db.PolicyVersions.Include(v => v.RuleRows).Include(v => v.BureauRows).FirstOrDefaultAsync(v => v.Id == id);

    private static object ToDto(PolicyVersion v, PolicyVersion? current)
    {
        var currentRules = current?.RuleRows.ToDictionary(r => r.RuleKey) ?? new();
        return new
        {
            v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status),
            Name = v.PolicyName, Description = v.PolicyDescription, v.DefaultResult, v.Tags, v.ChangeNote,
            BureauIds = v.BureauRows.Select(b => b.BureauId).ToList(),
            Rules = v.RuleRows.OrderBy(r => r.PositionExecute).Select(r => new
            {
                r.RuleKey, r.RuleName, r.Description, r.SuccessEvent, SuccessEventLabel = ResultLabel(r.SuccessEvent),
                r.AuthoringMode, r.Expression, ConditionTree = Json.Node(r.ConditionTree), r.Enabled, r.Tags, Position = r.PositionExecute,
                Change = current == null || current.Id == v.Id ? null
                    : !currentRules.TryGetValue(r.RuleKey, out var c) ? "nova"
                    : RuleChanged(c, r) ? "alterada" : null,
            }),
            RemovedRules = current == null || current.Id == v.Id ? new List<string>()
                : currentRules.Keys.Except(v.RuleRows.Select(r => r.RuleKey)).Select(k => currentRules[k].RuleName).ToList(),
        };
    }

    private static bool RuleChanged(Rule a, Rule b) =>
        a.RuleName != b.RuleName || a.Expression != b.Expression || a.SuccessEvent != b.SuccessEvent || a.Enabled != b.Enabled || a.Description != b.Description;

    // ------------------------------------------------------------------ escrita
    private async Task<int> DefaultEngineId() =>
        await _db.RuleEngines.Where(e => e.Enabled && e.Code == "RULES_ENGINE").OrderByDescending(e => e.RuleEngineId).Select(e => e.RuleEngineId).FirstAsync();

    public async Task<int> CreateAsync(PolicyCreateInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new DomainException("Informe o nome da política.");
        if (await _db.Policies.AnyAsync(p => p.PolicyName == input.Name)) throw new DomainException("Já existe uma política com esse nome.", 409);
        var p = new Policy { PolicyName = input.Name.Trim(), PolicyDescription = input.Description, CreatedBy = _user.Id };
        _db.Policies.Add(p);
        await _db.SaveChangesAsync();
        _db.PolicyVersions.Add(new PolicyVersion
        {
            PolicyId = p.PolicyId, VersionNumber = 1, PolicyName = p.PolicyName, PolicyDescription = p.PolicyDescription,
            DefaultResult = RuleResults.Approved, RuleEngineId = await DefaultEngineId(), CreatedBy = _user.Id, ChangeNote = "Criação da política",
        });
        Audit.Log(_db, _user.Id, EntityType, p.PolicyId, "CREATED");
        await _db.SaveChangesAsync();
        return p.PolicyId;
    }

    private async Task<PolicyVersion> GetOrCreateDraft(int policyId)
    {
        var inflight = await _db.PolicyVersions.Include(v => v.RuleRows).Include(v => v.BureauRows)
            .FirstOrDefaultAsync(v => v.PolicyId == policyId && (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
        if (inflight != null)
        {
            if (inflight.Status != VersionStatus.Draft)
                throw new DomainException($"A v{inflight.VersionNumber} está em aprovação. Aguarde a decisão ou cancele o pedido para editar.", 409);
            return inflight;
        }
        var p = await _db.Policies.FindAsync(policyId) ?? throw new DomainException("Política não encontrada.", 404);
        if (p.CurrentVersionId == null) throw new DomainException("A política não tem versão para copiar.");
        return (PolicyVersion)await CopyAsDraftAsync(policyId, p.CurrentVersionId.Value, _user.Id, "");
    }

    public async Task<object> SaveDraftAsync(int policyId, PolicyDraftInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new DomainException("Informe o nome da política.");
        if (!RuleResults.All.Contains(input.DefaultResult)) throw new DomainException("Resultado padrão inválido.");
        await using var tx = await _db.Database.BeginTransactionAsync();
        var draft = await GetOrCreateDraft(policyId);
        var fields = await _fields.RefsAsync(input.BureauIds);
        var samples = await _fields.SamplesAsync(input.BureauIds);

        draft.PolicyName = input.Name.Trim();
        draft.PolicyDescription = input.Description;
        draft.DefaultResult = input.DefaultResult;
        draft.Tags = input.Tags;
        draft.ChangeNote = input.ChangeNote ?? draft.ChangeNote;
        draft.UpdatedAt = DateTime.UtcNow;

        // regras e bureaus: apaga e grava de novo (a versão está em DRAFT)
        _db.Rules.RemoveRange(draft.RuleRows);
        _db.BureausAssociatedInPolicys.RemoveRange(draft.BureauRows);
        _db.PolicyVersionFields.RemoveRange(_db.PolicyVersionFields.Where(f => f.PolicyVersionId == draft.Id));
        await _db.SaveChangesAsync();

        var usedKeys = new HashSet<string>();
        var validation = new List<object>();
        var allFieldsUsed = new HashSet<string>();
        var pos = 1;
        foreach (var r in input.Rules)
        {
            var key = Keys.Unique(string.IsNullOrWhiteSpace(r.RuleKey) ? Keys.Slug(r.RuleName) : r.RuleKey!, usedKeys);
            var tree = r.AuthoringMode == "BUILDER" ? ConditionNode.Parse(r.ConditionTree?.ToJsonString()) : null;
            var compiled = await RuleCompiler.CompileAsync(r.AuthoringMode, r.Expression, tree, fields, samples);
            foreach (var f in compiled.FieldsUsed) allFieldsUsed.Add(f);
            validation.Add(new { RuleKey = key, r.RuleName, compiled.Ok, compiled.Errors, compiled.Warnings });
            _db.Rules.Add(new Rule
            {
                PolicyVersionId = draft.Id, RuleKey = key, RuleName = r.RuleName.Trim(), Description = r.Description,
                SuccessEvent = r.SuccessEvent, AuthoringMode = r.AuthoringMode == "CODE" ? "CODE" : "BUILDER",
                Expression = compiled.Expression ?? r.Expression ?? "",
                ConditionTree = r.AuthoringMode == "CODE" ? null : (tree ?? new ConditionNode { Type = "group", Op = "AND", Children = new() }).ToJson(),
                Enabled = r.Enabled, Tags = r.Tags, PositionExecute = pos++,
            });
        }
        foreach (var b in input.BureauIds.Distinct())
            _db.BureausAssociatedInPolicys.Add(new BureauAssociatedInPolicy { BureauId = b, PolicyVersionId = draft.Id });
        var fieldIds = await _db.FieldDefinitions.Where(f => allFieldsUsed.Contains(f.FieldKey)).Select(f => f.Id).ToListAsync();
        foreach (var fid in fieldIds) _db.PolicyVersionFields.Add(new PolicyVersionField { PolicyVersionId = draft.Id, FieldId = fid });
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, EntityType, policyId, "DRAFT_SAVED", null, draft.Id);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return new { draft.Id, draft.VersionNumber, Validation = validation };
    }

    public async Task DiscardDraftAsync(int policyId)
    {
        var draft = await _db.PolicyVersions.FirstOrDefaultAsync(v => v.PolicyId == policyId && v.Status == VersionStatus.Draft)
            ?? throw new DomainException("Não há rascunho.", 404);
        var p = await _db.Policies.FindAsync(policyId);
        if (p!.CurrentVersionId == null) throw new DomainException("A política nunca foi publicada: não há versão para voltar. Edite o rascunho.");
        // pedidos devolvidos que apontam para o rascunho
        var items = await _db.ChangeRequestItems.Where(i => i.EntityType == EntityType && i.VersionId == draft.Id).ToListAsync();
        foreach (var i in items)
        {
            var cr = await _db.ChangeRequests.FindAsync(i.ChangeRequestId);
            if (cr != null) cr.Status = "CANCELLED";
            i.VersionId = null;
        }
        await _db.SaveChangesAsync();
        _db.PolicyVersions.Remove(draft);
        Audit.Log(_db, _user.Id, EntityType, policyId, "DRAFT_DISCARDED", new { draft.VersionNumber });
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ regras: compilar e testar
    public async Task<CompileResult> CompileAsync(CompileInput input)
    {
        var ids = input.BureauIds ?? new();
        var fields = await _fields.RefsAsync(ids);
        var samples = await _fields.SamplesAsync(ids);
        var tree = input.AuthoringMode == "BUILDER" ? ConditionNode.Parse(input.ConditionTree?.ToJsonString()) : null;
        return await RuleCompiler.CompileAsync(input.AuthoringMode, input.Expression, tree, fields, samples);
    }

    public async Task<object> TestAsync(PolicyTestInput input)
    {
        var fields = await _fields.RefsAsync(input.BureauIds);
        var rules = new List<RuleToRun>();
        foreach (var r in input.Rules)
        {
            var expr = r.Expression ?? "";
            if (r.AuthoringMode == "BUILDER")
            {
                try { expr = ExpressionBuilder.Build(ConditionNode.Parse(r.ConditionTree?.ToJsonString()) ?? new ConditionNode(), fields); }
                catch (ExpressionBuildException) { expr = "false"; }
            }
            rules.Add(new RuleToRun(r.RuleKey ?? Keys.Slug(r.RuleName), r.RuleName, expr, r.SuccessEvent, r.Enabled));
        }
        var responses = input.Bureaus?.ToDictionary(k => int.Parse(k.Key), k => k.Value?.ToJsonString()) ?? new();
        var outcome = await EvaluateAsync(rules, input.DefaultResult, input.BureauIds, input.Input, responses, context: input.Context);
        return Present(outcome, input.DefaultResult);
    }

    private static object Present(PolicyOutcome o, string defaultResult) => new
    {
        o.Result, ResultLabel = ResultLabel(o.Result), o.DecidedBy, UsedDefault = o.DecidedBy == null, DefaultResult = defaultResult,
        Rules = o.Rules.Select(r => new { r.RuleKey, r.RuleName, r.Hit, r.SuccessEvent, SuccessEventLabel = ResultLabel(r.SuccessEvent), r.Error })
    };

    // Monta os parâmetros (input + um por bureau) e roda no RulesEngine.
    // Bureau sem resposta informada usa a resposta de exemplo publicada.
    public async Task<PolicyOutcome> EvaluateAsync(List<RuleToRun> rules, string defaultResult, IEnumerable<int> bureauIds,
        JsonNode? input, Dictionary<int, string?> responses, bool useSamples = true, JsonNode? context = null)
    {
        var bp = await _fields.BureauParamsAsync(bureauIds);
        var parameters = new Dictionary<string, object>
        {
            ["input"] = RuleRunner.ToExpando(input?.ToJsonString()),
            // resultado das políticas que já rodaram (no teste: o que a tela informar; o resto "não rodou")
            ["context"] = RuleRunner.ToExpando((await _fields.ContextAsync(context)).ToJsonString()),
        };
        foreach (var (bid, info) in bp)
        {
            if (responses.TryGetValue(bid, out var json)) { if (json != null) parameters[info.Param] = RuleRunner.ToExpando(json); }
            else if (useSamples) parameters[info.Param] = RuleRunner.ToExpando(info.Sample);
        }
        return await RuleRunner.RunPolicyAsync(rules, defaultResult, parameters);
    }

    public async Task<(PolicyOutcome Outcome, PolicyVersion Version)> EvaluateVersionAsync(int versionId, JsonNode? input, Dictionary<int, string?> responses, bool useSamples, JsonNode? context = null)
    {
        var v = await LoadVersion(versionId) ?? throw new DomainException("Versão da política não encontrada.");
        var rules = v.RuleRows.OrderBy(r => r.PositionExecute).Select(r => new RuleToRun(r.RuleKey, r.RuleName, r.Expression, r.SuccessEvent, r.Enabled)).ToList();
        var o = await EvaluateAsync(rules, v.DefaultResult, v.BureauRows.Select(b => b.BureauId), input, responses, useSamples, context);
        return (o, v);
    }

    // ------------------------------------------------------------------ casos de teste
    public async Task<List<object>> TestCasesAsync(int policyId) =>
        (await _db.PolicyTestCases.Where(t => t.PolicyId == policyId).OrderBy(t => t.Id).ToListAsync())
        .Select(t => (object)new { t.Id, t.Name, Input = Json.Node(t.Input), t.ExpectedResult, ExpectedResultLabel = ResultLabel(t.ExpectedResult) }).ToList();

    public async Task<int> AddTestCaseAsync(int policyId, TestCaseInput input)
    {
        if (!RuleResults.All.Contains(input.ExpectedResult)) throw new DomainException("Resultado esperado inválido.");
        var t = new PolicyTestCase { PolicyId = policyId, Name = input.Name, Input = input.Input?.ToJsonString() ?? "{}", ExpectedResult = input.ExpectedResult, CreatedBy = _user.Id };
        _db.PolicyTestCases.Add(t);
        await _db.SaveChangesAsync();
        return t.Id;
    }

    public async Task DeleteTestCaseAsync(int policyId, int id)
    {
        var t = await _db.PolicyTestCases.FirstOrDefaultAsync(x => x.Id == id && x.PolicyId == policyId) ?? throw new DomainException("Teste não encontrado.", 404);
        _db.PolicyTestCases.Remove(t);
        await _db.SaveChangesAsync();
    }

    public async Task<JsonNode> RunTestCasesAsync(int policyId, int versionId)
    {
        var cases = await _db.PolicyTestCases.Where(t => t.PolicyId == policyId).OrderBy(t => t.Id).ToListAsync();
        var arr = new JsonArray();
        var passed = 0;
        foreach (var c in cases)
        {
            var node = Json.Node(c.Input);
            var responses = new Dictionary<int, string?>();
            if (node?["bureaus"] is JsonObject bo)
                foreach (var kv in bo) if (int.TryParse(kv.Key, out var bid)) responses[bid] = kv.Value?.ToJsonString();
            var (o, _) = await EvaluateVersionAsync(versionId, node?["input"], responses, useSamples: true, context: node?["context"]);
            var ok = o.Result == c.ExpectedResult;
            if (ok) passed++;
            arr.Add(new JsonObject
            {
                ["name"] = c.Name, ["expected"] = ResultLabel(c.ExpectedResult), ["actual"] = ResultLabel(o.Result), ["ok"] = ok, ["decidedBy"] = o.DecidedBy
            });
        }
        return new JsonObject { ["total"] = cases.Count, ["passed"] = passed, ["failed"] = cases.Count - passed, ["cases"] = arr };
    }

    // ------------------------------------------------------------------ IVersionedHandler
    public async Task<string> EntityNameAsync(int entityId) => (await _db.Policies.FindAsync(entityId))?.PolicyName ?? $"Política {entityId}";
    public async Task<IVersionRow?> FindVersionAsync(int versionId) => await _db.PolicyVersions.FindAsync(versionId);
    public async Task<IVersionRow?> InFlightAsync(int entityId) => await _db.PolicyVersions.FirstOrDefaultAsync(v => v.PolicyId == entityId &&
        (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
    public async Task<int?> CurrentVersionIdAsync(int entityId) => (await _db.Policies.FindAsync(entityId))?.CurrentVersionId;

    public async Task<List<string>> ValidateForSubmitAsync(int versionId)
    {
        var v = await LoadVersion(versionId) ?? throw new DomainException("Versão não encontrada.");
        var errors = new List<string>();
        if (v.RuleRows.Count == 0) errors.Add("a política precisa de ao menos uma regra");
        if (await _db.Policies.AnyAsync(p => p.PolicyName == v.PolicyName && p.PolicyId != v.PolicyId)) errors.Add("já existe outra política com esse nome");
        var bureauIds = v.BureauRows.Select(b => b.BureauId).ToList();
        var fields = await _fields.RefsAsync(bureauIds);
        var samples = await _fields.SamplesAsync(bureauIds);
        foreach (var r in v.RuleRows.OrderBy(r => r.PositionExecute))
        {
            if (!RuleResults.All.Contains(r.SuccessEvent ?? "")) errors.Add($"{r.RuleName}: escolha o resultado da regra");
            var c = await RuleCompiler.CompileAsync(r.AuthoringMode, r.Expression, ConditionNode.Parse(r.ConditionTree), fields, samples);
            if (!c.Ok) errors.Add($"{r.RuleName}: {string.Join(", ", c.Errors)}");
        }
        if (errors.Count == 0)
        {
            // snapshot no formato do motor e hash do conteúdo (versão ainda em DRAFT: pode gravar)
            var snapshot = Json.Serialize(new
            {
                WorkflowName = v.PolicyName,
                Rules = v.RuleRows.OrderBy(r => r.PositionExecute).Where(r => r.Enabled)
                    .Select(r => new { RuleName = r.RuleKey, r.Expression, r.SuccessEvent, RuleExpressionType = "LambdaExpression" })
            });
            v.Rules = snapshot;
            v.Bureaus = Json.Serialize(bureauIds);
            v.ContentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot + v.Bureaus + v.DefaultResult)))[..16].ToLowerInvariant();
            await _db.SaveChangesAsync();
        }
        return errors;
    }

    public async Task<JsonNode?> RunTestsAsync(int entityId, int versionId) => await RunTestCasesAsync(entityId, versionId);

    public async Task OnPublishAsync(int entityId, IVersionRow version)
    {
        var v = (PolicyVersion)version;
        var p = await _db.Policies.FindAsync(entityId) ?? throw new DomainException("Política não encontrada.");
        p.CurrentVersionId = v.Id;
        p.PolicyName = v.PolicyName;
        p.PolicyDescription = v.PolicyDescription;
        p.Tags = v.Tags;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    public async Task<IVersionRow> CopyAsDraftAsync(int entityId, int fromVersionId, int userId, string note)
    {
        var src = await LoadVersion(fromVersionId) ?? throw new DomainException("Versão não encontrada.");
        var next = await _db.PolicyVersions.Where(v => v.PolicyId == entityId).MaxAsync(v => v.VersionNumber) + 1;
        var copy = new PolicyVersion
        {
            PolicyId = entityId, VersionNumber = next, PolicyName = src.PolicyName, PolicyDescription = src.PolicyDescription,
            DefaultResult = src.DefaultResult, ConditionStopRulesResult = src.ConditionStopRulesResult, Tags = src.Tags,
            Enabled = src.Enabled, RuleEngineId = src.RuleEngineId, BasedOnVersionId = src.Id, CreatedBy = userId,
            ChangeNote = string.IsNullOrEmpty(note) ? null : note, Rules = src.Rules, Bureaus = src.Bureaus, ContentHash = src.ContentHash,
        };
        _db.PolicyVersions.Add(copy);
        await _db.SaveChangesAsync();
        foreach (var r in src.RuleRows)
            _db.Rules.Add(new Rule
            {
                PolicyVersionId = copy.Id, RuleKey = r.RuleKey, RuleName = r.RuleName, Description = r.Description, SuccessEvent = r.SuccessEvent,
                ErrorType = r.ErrorType, ErrorMessage = r.ErrorMessage, AuthoringMode = r.AuthoringMode, Expression = r.Expression,
                ConditionTree = r.ConditionTree, Actions = r.Actions, Tags = r.Tags, Enabled = r.Enabled, PositionExecute = r.PositionExecute,
            });
        foreach (var b in src.BureauRows) _db.BureausAssociatedInPolicys.Add(new BureauAssociatedInPolicy { BureauId = b.BureauId, PolicyVersionId = copy.Id });
        foreach (var f in await _db.PolicyVersionFields.Where(f => f.PolicyVersionId == src.Id).ToListAsync())
            _db.PolicyVersionFields.Add(new PolicyVersionField { PolicyVersionId = copy.Id, FieldId = f.FieldId });
        await _db.SaveChangesAsync();
        return copy;
    }

    public async Task<List<DiffEntry>> DiffAsync(int? baseVersionId, int versionId)
    {
        var v = await LoadVersion(versionId) ?? throw new DomainException("Versão não encontrada.");
        var b = baseVersionId is int id ? await LoadVersion(id) : null;
        var diff = new List<DiffEntry>();
        var bureaus = await _db.Bureaus.ToDictionaryAsync(x => x.Id, x => x.Name);
        string Bs(PolicyVersion? x) => x == null ? "" : string.Join(", ", x.BureauRows.Select(r => bureaus.GetValueOrDefault(r.BureauId)).OrderBy(n => n));
        void Field(string key, string label, string? before, string? after)
        {
            if ((before ?? "") != (after ?? "")) diff.Add(new DiffEntry(key, label, b == null ? "nova" : "alterada", before, after));
        }
        Field("name", "Nome", b?.PolicyName, v.PolicyName);
        Field("description", "Descrição", b?.PolicyDescription, v.PolicyDescription);
        Field("default", "Resultado padrão", ResultLabel(b?.DefaultResult), ResultLabel(v.DefaultResult));
        Field("bureaus", "Bureaus", Bs(b), Bs(v));
        Field("tags", "Tags", b?.Tags, v.Tags);

        var before = b?.RuleRows.ToDictionary(r => r.RuleKey) ?? new();
        foreach (var r in v.RuleRows.OrderBy(r => r.PositionExecute))
        {
            if (!before.TryGetValue(r.RuleKey, out var o)) { diff.Add(new DiffEntry(r.RuleKey, r.RuleName, "nova", null, Describe(r))); continue; }
            if (RuleChanged(o, r)) diff.Add(new DiffEntry(r.RuleKey, r.RuleName, "alterada", Describe(o), Describe(r)));
            else if (o.PositionExecute != r.PositionExecute) diff.Add(new DiffEntry(r.RuleKey, r.RuleName, "movida", $"posição {o.PositionExecute}", $"posição {r.PositionExecute}"));
        }
        foreach (var o in before.Values.Where(o => v.RuleRows.All(r => r.RuleKey != o.RuleKey)))
            diff.Add(new DiffEntry(o.RuleKey, o.RuleName, "removida", Describe(o), null));
        return diff;
    }

    private static string Describe(Rule r) => $"{r.Expression} → {ResultLabel(r.SuccessEvent)}{(r.Enabled ? "" : " (desligada)")}";

    public async Task<List<ImpactEntry>> ImpactAsync(int entityId, int versionId)
    {
        var usage = await UsageAsync(entityId);
        return usage.Select(u => new ImpactEntry(u.WorkflowId, u.WorkflowName,
            u.Mode == "PINNED" ? $"fixado na v{u.PinnedVersionNumber}" : "segue a versão publicada",
            u.Mode == "PINNED" ? "não muda" : "passa a usar esta versão ao publicar")).ToList();
    }
}
