using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;

namespace Mozart.Api.Services;

public record BureauStepConfig(int BureauId, bool EnabledCache, int? CacheSeconds, bool EnabledTimeout, int? Timeout, string? TimeUnit);
public record InputValidationInput(string Name, string Expression);
public record StepInput(string Key, string? Name, string Type, bool IsStart, int? PolicyId, string? VersionMode, int? PinnedVersionId,
    int? SubWorkflowId, int? PinnedSubVersionId, JsonNode? Config, BureauStepConfig? Bureau, List<InputValidationInput>? InputValidations, double? X, double? Y);
public record TransitionInput(string From, string Result, string To);
public record WorkflowDraftInput(string Name, string? Description, string? Tags, bool EnabledReversion, List<StepInput> Steps, List<TransitionInput> Transitions, string? ChangeNote, JsonNode? StopCondition = null);
public record WorkflowCreateInput(string Name, string? Description, string? Identity, string? Kind = null);
public record WorkflowEnabledInput(bool Enabled);
public record CheckExpressionInput(string Kind, string? Expression);

public class WorkflowService : IVersionedHandler
{
    private readonly MozartDbContext _db;
    private readonly CurrentUser _user;
    private readonly FieldCatalog _fields;

    public WorkflowService(MozartDbContext db, CurrentUser user, FieldCatalog fields) { _db = db; _user = user; _fields = fields; }

    // ------------------------------------------------------------------ condição de parada
    // Avaliada pelo Maestro depois de cada decisão (política, sub-workflow, junção). Se for
    // verdadeira, o workflow encerra ali com o resultado configurado, sem rodar o resto.
    public static readonly string[] StopModes = { "NONE", "FIRST_REJECT", "FIRST_REJECT_OR_PENDING", "CUSTOM" };
    public static readonly string[] StopResults = { "REJECTED", "PENDING", "APPROVED", "LAST", "CONSOLIDATED" };

    public static string StopLabel(JsonNode? sc)
    {
        var mode = Json.Str(sc, "mode") ?? "NONE";
        return mode switch
        {
            "FIRST_REJECT" => "Para na primeira reprovação (encerra Reprovado)",
            "FIRST_REJECT_OR_PENDING" => "Para na primeira reprovação ou análise (encerra com o resultado dela)",
            "CUSTOM" => $"Quando {Json.Str(sc, "expression")} → {StopResultLabel(Json.Str(sc, "result"))}",
            _ => "Sem condição: segue as ligações do desenho",
        };
    }

    public static string StopResultLabel(string? r) => r switch
    {
        "LAST" => "resultado da decisão que parou", "CONSOLIDATED" => "consolidado (pior resultado até ali)", _ => OutcomeLabel(r ?? "REJECTED")
    };

    // pior resultado: reprovado > análise > aprovado (erro conta como análise)
    public static string Consolidate(IEnumerable<string> outcomes)
    {
        var l = outcomes.ToList();
        if (l.Contains("REJECTED") || l.Contains("INVALID")) return "REJECTED";
        if (l.Any(o => o is "PENDING" or "ERROR" or "TIMEOUT" or "UNAVAILABLE")) return "PENDING";
        return "APPROVED";
    }

    // objeto "run" que as expressões de parada leem
    public static Dictionary<string, object> StopParameters(IEnumerable<string> outcomes, string? last, string? lastStep, JsonNode? input, JsonNode? context)
    {
        var l = outcomes.ToList();
        var run = new System.Dynamic.ExpandoObject() as IDictionary<string, object?>;
        run["Rejected"] = (long)l.Count(o => o == "REJECTED");
        run["Pending"] = (long)l.Count(o => o == "PENDING");
        run["Approved"] = (long)l.Count(o => o == "APPROVED");
        run["Errors"] = (long)l.Count(o => o is "ERROR" or "TIMEOUT" or "UNAVAILABLE");
        run["Executed"] = (long)l.Count;
        run["Last"] = last ?? "";
        run["LastStep"] = lastStep ?? "";
        return new Dictionary<string, object>
        {
            ["run"] = run, ["input"] = RuleRunner.ToExpando(input?.ToJsonString()), ["context"] = RuleRunner.ToExpando(context?.ToJsonString()),
        };
    }

    public string EntityType => "WORKFLOW";

    public static string OutcomeLabel(string? o) => o switch
    {
        "APPROVED" => "Aprovado", "REJECTED" => "Reprovado", "PENDING" => "Análise", "ERROR" => "Erro", "TIMEOUT" => "Timeout",
        "UNAVAILABLE" => "Indisponível", "NOT_FOUND" => "Não encontrado", "SUCCESS" => "Respondeu", "VALID" => "Válida", "INVALID" => "Inválida",
        "*" => "Qualquer outro resultado", "CONSOLIDATED" => "Consolidado", "NOT_RUN" => "Não rodou", null => "", _ => o
    };

    // ------------------------------------------------------------------ tipos de step
    public async Task<List<StepTypeInfo>> StepTypesAsync() =>
        (await (from t in _db.StepTypes join v in _db.StepTypeVersions on t.CurrentVersionId equals v.Id
                select new { t.Code, t.Name, t.Description, t.Category, v.Id, v.Outcomes, v.SupportsSync, v.DefaultTimeoutMs }).ToListAsync())
        .Select(x => new StepTypeInfo(x.Code, x.Name, x.Description, x.Category, x.Id, x.Outcomes, x.SupportsSync, x.DefaultTimeoutMs))
        .OrderBy(x => Array.IndexOf(StepTypeOrder, x.Code)).ToList();

    private static readonly string[] StepTypeOrder = { "INPUT_VALIDATION", "POLICY", "BUREAU_CALL", "PARALLEL", "JOIN", "SUB_WORKFLOW", "REDIRECT", "MANUAL_ANALYSIS", "END" };

    public record StepTypeInfo(string Code, string Name, string? Description, string Category, int VersionId, string[] Outcomes, bool SupportsSync, int? DefaultTimeoutMs);

    // ------------------------------------------------------------------ leitura
    public async Task<List<object>> ListAsync(string? q, string? kind = null)
    {
        var wfs = await _db.Workflows.Where(w => kind == null || w.Kind == kind).OrderBy(w => w.WorkflowName).ToListAsync();
        var versions = await _db.WorkflowVersions.Select(v => new { v.Id, v.WorkflowId, v.VersionNumber, v.Status, v.SyncSupport, Steps = v.Steps.Count }).ToListAsync();
        var clients = await ClientIdsAsync();
        // roteadores: rotas da versão publicada (para a lista mostrar para onde cada um manda)
        var routerVersionIds = wfs.Where(w => w.Kind == "ROUTER" && w.CurrentVersionId != null).Select(w => w.CurrentVersionId!.Value).ToList();
        var names = await _db.Workflows.ToDictionaryAsync(x => x.WorkflowId, x => x.WorkflowName);
        var routes = (await _db.Steps.Where(st => routerVersionIds.Contains(st.WorkflowVersionId) && st.IsStart).ToListAsync())
            .ToDictionary(st => st.WorkflowVersionId, st =>
            {
                var cfg = Json.Node(st.Config);
                var list = (cfg?["rules"]?.AsArray() ?? new JsonArray()).Select(r => (object)new { Name = Json.Str(r, "name"), Workflow = names.GetValueOrDefault(Json.Int(r, "workflowId") ?? 0) }).ToList();
                var def = Json.Int(cfg, "defaultWorkflowId");
                return (object)new { Rules = list, Default = def.HasValue ? names.GetValueOrDefault(def.Value) : null };
            });
        return wfs.Where(w => string.IsNullOrWhiteSpace(q) || w.WorkflowName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (w.WorkflowDescription ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                || clients.GetValueOrDefault(w.WorkflowId, new()).Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(w =>
            {
                var cur = versions.FirstOrDefault(v => v.Id == w.CurrentVersionId);
                var inflight = versions.FirstOrDefault(v => v.WorkflowId == w.WorkflowId && v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
                return (object)new
                {
                    Id = w.WorkflowId, Name = w.WorkflowName, Description = w.WorkflowDescription, w.Enabled, w.WorkflowIdentity, w.Kind,
                    ClientIds = clients.GetValueOrDefault(w.WorkflowId, new()),
                    Routes = w.Kind == "ROUTER" && cur != null ? routes.GetValueOrDefault(cur.Id) : null,
                    CurrentVersionNumber = cur?.VersionNumber, SyncSupport = cur?.SyncSupport, StepsCount = cur?.Steps ?? inflight?.Steps ?? 0,
                    InFlightVersionNumber = inflight?.VersionNumber, InFlightStatusLabel = inflight == null ? null : ApprovalService.StatusLabel(inflight.Status),
                };
            }).ToList();
    }

    private async Task<Dictionary<int, List<string>>> ClientIdsAsync() =>
        (await (from b in _db.WorkflowBindings
                join c in _db.PartnerApiClients on b.PartnerId equals c.PartnerId
                where b.Status == VersionStatus.Published && c.Enabled
                select new { b.WorkflowId, c.CognitoClientId }).ToListAsync())
        .GroupBy(x => x.WorkflowId).ToDictionary(g => g.Key, g => g.Select(x => x.CognitoClientId).Distinct().ToList());

    public async Task<WorkflowVersion?> LoadVersion(int id) =>
        await _db.WorkflowVersions.Include(v => v.Steps).Include(v => v.Transitions).FirstOrDefaultAsync(v => v.Id == id);

    public async Task<object> GetAsync(int id, int? versionId)
    {
        var w = await _db.Workflows.FindAsync(id) ?? throw new DomainException("Workflow não encontrado.", 404);
        var all = await _db.WorkflowVersions.Where(v => v.WorkflowId == id).OrderByDescending(v => v.VersionNumber).ToListAsync();
        var inflight = all.FirstOrDefault(v => v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
        var shownId = versionId ?? inflight?.Id ?? w.CurrentVersionId ?? all.FirstOrDefault()?.Id;
        var shown = shownId == null ? null : await LoadVersion(shownId.Value);
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var clients = await ClientIdsAsync();
        var bindings = await (from b in _db.WorkflowBindings join p in _db.Partners on b.PartnerId equals p.PartnerId
                              where b.WorkflowId == id && b.Status == VersionStatus.Published
                              select new { Partner = p.Name, b.Product, b.Channel, b.ExecutionMode, b.SyncTimeoutMs }).ToListAsync();
        var pendingCr = inflight == null ? null : await _db.ChangeRequestItems
            .Where(i => i.EntityType == EntityType && i.VersionId == inflight.Id)
            .Join(_db.ChangeRequests, i => i.ChangeRequestId, c => c.Id, (i, c) => new { c.Id, c.Status }).FirstOrDefaultAsync();
        return new
        {
            Id = w.WorkflowId, Name = w.WorkflowName, Description = w.WorkflowDescription, w.Enabled, w.WorkflowIdentity, w.Tags, w.Kind,
            ClientIds = clients.GetValueOrDefault(id, new()), Bindings = bindings,
            CurrentVersionId = w.CurrentVersionId, CurrentVersionNumber = all.FirstOrDefault(v => v.Id == w.CurrentVersionId)?.VersionNumber,
            Editing = shown == null ? null : await ToDtoAsync(shown),
            InFlight = inflight == null ? null : new { inflight.Id, inflight.VersionNumber, inflight.Status, StatusLabel = ApprovalService.StatusLabel(inflight.Status) },
            ChangeRequest = pendingCr,
            Versions = all.Select(v => new
            {
                v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status), v.ChangeNote, v.CreatedAt,
                CreatedBy = users.GetValueOrDefault(v.CreatedBy), v.PublishedAt,
                PublishedBy = v.PublishedBy.HasValue ? users.GetValueOrDefault(v.PublishedBy.Value) : null,
                CanRollback = v.Status == VersionStatus.Retired && inflight == null,
            }),
        };
    }

    private async Task<object> ToDtoAsync(WorkflowVersion v)
    {
        var types = (await StepTypesAsync()).ToDictionary(t => t.VersionId);
        var allTypes = await _db.StepTypeVersions.Join(_db.StepTypes, sv => sv.StepTypeId, t => t.StepTypeId, (sv, t) => new { sv.Id, t.Code }).ToDictionaryAsync(x => x.Id, x => x.Code);
        var policies = await _db.Policies.ToDictionaryAsync(p => p.PolicyId);
        var pvNumbers = await _db.PolicyVersions.ToDictionaryAsync(p => p.Id, p => p.VersionNumber);
        var wfNames = await _db.Workflows.ToDictionaryAsync(x => x.WorkflowId, x => x.WorkflowName);
        var wvNumbers = await _db.WorkflowVersions.ToDictionaryAsync(x => x.Id, x => x.VersionNumber);
        var cfgBureaus = await _db.ConfigurationBureaus.Where(c => c.WorkflowVersionId == v.Id).ToDictionaryAsync(c => c.StepId);
        var validations = await _db.InputValidations.Where(c => c.WorkflowVersionId == v.Id).OrderBy(c => c.PositionExecute).ToListAsync();
        var layout = Json.Node(v.Layout) as JsonObject;
        var keyById = v.Steps.ToDictionary(s => s.StepId, s => s.StepKey);
        return new
        {
            v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status), Name = v.WorkflowName, Description = v.WorkflowDescription,
            v.Tags, v.EnabledReversion, v.ChangeNote, v.SyncSupport, v.MaxSyncLatencyMs,
            StopCondition = Json.Node(v.StopCondition), StopConditionLabel = StopLabel(Json.Node(v.StopCondition)),
            Steps = v.Steps.OrderBy(s => s.Position).Select(s =>
            {
                var code = allTypes.GetValueOrDefault(s.StepTypeVersionId) ?? "";
                cfgBureaus.TryGetValue(s.StepId, out var cb);
                var policy = s.PolicyId.HasValue ? policies.GetValueOrDefault(s.PolicyId.Value) : null;
                return new
                {
                    Key = s.StepKey, s.Name, Type = code, s.IsStart, s.PolicyId, PolicyName = policy?.PolicyName, s.VersionMode,
                    PinnedVersionId = s.PolicyVersionId, PinnedVersionNumber = s.PolicyVersionId.HasValue ? pvNumbers.GetValueOrDefault(s.PolicyVersionId.Value) : (int?)null,
                    PolicyCurrentVersionNumber = policy?.CurrentVersionId is int pc ? pvNumbers.GetValueOrDefault(pc) : (int?)null,
                    s.SubWorkflowId, SubWorkflowName = s.SubWorkflowId.HasValue ? wfNames.GetValueOrDefault(s.SubWorkflowId.Value) : null,
                    PinnedSubVersionId = s.SubWorkflowVersionId, PinnedSubVersionNumber = s.SubWorkflowVersionId.HasValue ? wvNumbers.GetValueOrDefault(s.SubWorkflowVersionId.Value) : (int?)null,
                    Config = Json.Node(s.Config),
                    Bureau = cb == null ? null : new BureauStepConfig(cb.BureauId, cb.EnabledCache, cb.TimeStampCache, cb.EnabledTimeout, cb.TimeStampTimeout, cb.TimeUnit),
                    InputValidations = code == "INPUT_VALIDATION" ? validations.Where(x => x.StepId == s.StepId).Select(x => new InputValidationInput(x.InputValidationName, x.Expression)).ToList() : null,
                    X = layout?[s.StepKey]?["x"]?.GetValue<double>(), Y = layout?[s.StepKey]?["y"]?.GetValue<double>(),
                };
            }),
            Transitions = v.Transitions.Select(t => new TransitionInput(keyById[t.FromStepId], t.ActionResult, keyById[t.ToStepId])),
        };
    }

    // ------------------------------------------------------------------ escrita
    public async Task<int> CreateAsync(WorkflowCreateInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new DomainException("Informe o nome do workflow.");
        var identity = string.IsNullOrWhiteSpace(input.Identity) ? Keys.Slug(input.Name, upper: false) : input.Identity!;
        if (await _db.Workflows.AnyAsync(w => w.WorkflowIdentity == identity)) throw new DomainException("Já existe um workflow com esse identificador.", 409);
        var kind = input.Kind ?? "FLOW";
        if (kind is not ("FLOW" or "ROUTER")) throw new DomainException("Tipo de workflow inválido.");
        var w = new Workflow { WorkflowName = input.Name.Trim(), WorkflowDescription = input.Description, WorkflowIdentity = identity, Kind = kind, CreatedBy = _user.Id };
        _db.Workflows.Add(w);
        await _db.SaveChangesAsync();
        var v = new WorkflowVersion { WorkflowId = w.WorkflowId, VersionNumber = 1, WorkflowName = w.WorkflowName, WorkflowDescription = w.WorkflowDescription, CreatedBy = _user.Id, ChangeNote = "Criação do workflow" };
        _db.WorkflowVersions.Add(v);
        await _db.SaveChangesAsync();
        var types = (await StepTypesAsync()).ToDictionary(t => t.Code);
        if (kind == "ROUTER")
        {
            // redirecionamento de workflows: um único passo que escolhe a jornada
            _db.Steps.Add(new Step { WorkflowVersionId = v.Id, StepKey = "redirecionar", Name = "Redirecionamento", StepTypeVersionId = types["REDIRECT"].VersionId, Position = 1, IsStart = true,
                Config = """{"rules":[],"defaultWorkflowId":null}""" });
            Audit.Log(_db, _user.Id, EntityType, w.WorkflowId, "CREATED");
            await _db.SaveChangesAsync();
            return w.WorkflowId;
        }
        // começa com validação de entrada -> fim aprovado
        var s1 = new Step { WorkflowVersionId = v.Id, StepKey = "valida_entrada", Name = "Validação de entrada", StepTypeVersionId = types["INPUT_VALIDATION"].VersionId, Position = 1, IsStart = true };
        var s2 = new Step { WorkflowVersionId = v.Id, StepKey = "fim_aprovado", Name = "Aprovado", StepTypeVersionId = types["END"].VersionId, Position = 2, Config = """{"result":"APPROVED"}""" };
        _db.Steps.AddRange(s1, s2);
        await _db.SaveChangesAsync();
        _db.StepTransitions.Add(new StepTransition { WorkflowVersionId = v.Id, FromStepId = s1.StepId, ActionResult = "VALID", ToStepId = s2.StepId });
        Audit.Log(_db, _user.Id, EntityType, w.WorkflowId, "CREATED");
        await _db.SaveChangesAsync();
        return w.WorkflowId;
    }

    // "Estado do workflow": liga/desliga na hora (como hoje), com auditoria
    public async Task SetEnabledAsync(int id, bool enabled)
    {
        var w = await _db.Workflows.FindAsync(id) ?? throw new DomainException("Workflow não encontrado.", 404);
        w.Enabled = enabled;
        Audit.Log(_db, _user.Id, EntityType, id, enabled ? "ENABLED" : "DISABLED");
        await _db.SaveChangesAsync();
    }

    private async Task<WorkflowVersion> GetOrCreateDraft(int id)
    {
        var inflight = await _db.WorkflowVersions.Include(v => v.Steps).Include(v => v.Transitions).FirstOrDefaultAsync(v => v.WorkflowId == id &&
            (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
        if (inflight != null)
        {
            if (inflight.Status != VersionStatus.Draft) throw new DomainException($"A v{inflight.VersionNumber} está em aprovação. Aguarde a decisão para editar.", 409);
            return inflight;
        }
        var w = await _db.Workflows.FindAsync(id) ?? throw new DomainException("Workflow não encontrado.", 404);
        var copy = (WorkflowVersion)await CopyAsDraftAsync(id, w.CurrentVersionId ?? throw new DomainException("Workflow sem versão."), _user.Id, "");
        return (await LoadVersion(copy.Id))!;
    }

    private static readonly Regex KeyRx = new("^[a-z][a-z0-9_]*$");

    public async Task<object> SaveDraftAsync(int id, WorkflowDraftInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new DomainException("Informe o nome do workflow.");
        var keys = input.Steps.Select(s => s.Key).ToList();
        if (keys.Any(k => !KeyRx.IsMatch(k ?? ""))) throw new DomainException("Chave de passo inválida: use letras minúsculas, números e _ (ex.: blacklist).");
        if (keys.Distinct().Count() != keys.Count) throw new DomainException("Há passos com a mesma chave.");
        var types = (await StepTypesAsync()).ToDictionary(t => t.Code);
        foreach (var s in input.Steps)
        {
            if (!types.ContainsKey(s.Type)) throw new DomainException($"Tipo de passo desconhecido: {s.Type}.");
            if (s.Type == "POLICY" && s.PolicyId == null) throw new DomainException($"O passo {s.Key} precisa de uma política.");
            if (s.Type == "SUB_WORKFLOW" && s.SubWorkflowId == null) throw new DomainException($"O passo {s.Key} precisa de um workflow.");
            if (s.Type == "BUREAU_CALL" && s.Bureau == null) throw new DomainException($"O passo {s.Key} precisa de um bureau.");
        }
        foreach (var t in input.Transitions)
            if (!keys.Contains(t.From) || !keys.Contains(t.To)) throw new DomainException($"Ligação {t.From} → {t.To} aponta para um passo que não existe.");
        if (input.Steps.Count(s => s.IsStart) > 1) throw new DomainException("Só um passo pode ser o início.");
        var stop = NormalizeStop(input.StopCondition);
        var wf = await _db.Workflows.FindAsync(id) ?? throw new DomainException("Workflow não encontrado.", 404);
        if (wf.Kind == "ROUTER" && (input.Steps.Count != 1 || input.Steps[0].Type != "REDIRECT"))
            throw new DomainException("Um redirecionamento de workflows tem um único passo de redirecionamento.");
        // rotas montadas no construtor de condições viram expressão (mesmo motor das regras)
        var inputFields = (await _fields.RefsAsync(Array.Empty<int>())).Where(kv => kv.Value.Source == "INPUT").ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var s in input.Steps)
        {
            if (s.Type == "REDIRECT" && s.Config?["rules"] is JsonArray rr)
                foreach (var r in rr.OfType<JsonObject>())
                {
                    if (Json.Str(r, "authoringMode") != "BUILDER") continue;
                    var tree = ConditionNode.Parse(r["conditionTree"]?.ToJsonString());
                    try { r["expression"] = tree == null ? null : ExpressionBuilder.Build(tree, inputFields); }
                    catch (ExpressionBuildException ex) { throw new DomainException($"Rota \"{Json.Str(r, "name")}\": {ex.Message}"); }
                }
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        var draft = await GetOrCreateDraft(id);
        draft.WorkflowName = input.Name.Trim();
        draft.WorkflowDescription = input.Description;
        draft.Tags = input.Tags;
        draft.EnabledReversion = input.EnabledReversion;
        draft.ChangeNote = input.ChangeNote ?? draft.ChangeNote;
        draft.StopCondition = stop.ToJsonString();
        draft.UpdatedAt = DateTime.UtcNow;
        var layout = new JsonObject();
        foreach (var s in input.Steps.Where(s => s.X.HasValue && s.Y.HasValue)) layout[s.Key] = new JsonObject { ["x"] = s.X, ["y"] = s.Y };
        draft.Layout = layout.ToJsonString();

        // apaga e grava de novo os passos (a versão está em DRAFT)
        _db.StepTransitions.RemoveRange(draft.Transitions);
        await _db.SaveChangesAsync();
        _db.Steps.RemoveRange(draft.Steps);
        await _db.SaveChangesAsync();

        var stepByKey = new Dictionary<string, Step>();
        var pos = 1;
        foreach (var s in input.Steps)
        {
            var isFollow = s.VersionMode != "PINNED";
            var step = new Step
            {
                WorkflowVersionId = draft.Id, StepKey = s.Key, Name = s.Name, StepTypeVersionId = types[s.Type].VersionId, Position = pos++, IsStart = s.IsStart,
                Config = s.Config?.ToJsonString() ?? "{}",
            };
            if (s.Type == "POLICY")
            {
                step.PolicyId = s.PolicyId; step.VersionMode = isFollow ? "FOLLOW_CURRENT" : "PINNED";
                step.PolicyVersionId = isFollow ? null : s.PinnedVersionId ?? throw new DomainException($"Escolha a versão fixada do passo {s.Key}.");
            }
            if (s.Type == "SUB_WORKFLOW")
            {
                if (s.SubWorkflowId == id) throw new DomainException("Um workflow não pode chamar a si mesmo.");
                step.SubWorkflowId = s.SubWorkflowId; step.VersionMode = isFollow ? "FOLLOW_CURRENT" : "PINNED";
                step.SubWorkflowVersionId = isFollow ? null : s.PinnedSubVersionId ?? throw new DomainException($"Escolha a versão fixada do passo {s.Key}.");
            }
            _db.Steps.Add(step);
            stepByKey[s.Key] = step;
        }
        await _db.SaveChangesAsync();
        foreach (var t in input.Transitions.DistinctBy(t => (t.From, t.Result, t.To)))
            _db.StepTransitions.Add(new StepTransition { WorkflowVersionId = draft.Id, FromStepId = stepByKey[t.From].StepId, ActionResult = t.Result, ToStepId = stepByKey[t.To].StepId });
        foreach (var s in input.Steps)
        {
            var step = stepByKey[s.Key];
            if (s.Type == "BUREAU_CALL" && s.Bureau != null)
                _db.ConfigurationBureaus.Add(new ConfigurationBureau
                {
                    StepId = step.StepId, WorkflowVersionId = draft.Id, BureauId = s.Bureau.BureauId, EnabledCache = s.Bureau.EnabledCache,
                    TimeStampCache = s.Bureau.CacheSeconds, EnabledTimeout = s.Bureau.EnabledTimeout, TimeStampTimeout = s.Bureau.Timeout,
                    TimeUnit = s.Bureau.TimeUnit ?? "Milissegundos",
                });
            if (s.Type == "INPUT_VALIDATION")
            {
                var p = 1;
                foreach (var iv in s.InputValidations ?? new())
                    _db.InputValidations.Add(new InputValidation
                    {
                        StepId = step.StepId, WorkflowVersionId = draft.Id, InputValidationName = iv.Name, Expression = iv.Expression,
                        ConditionTree = "{}", SuccessEvent = "VALID", ErrorType = "INVALID", PositionExecute = p++,
                    });
            }
        }
        Audit.Log(_db, _user.Id, EntityType, id, "DRAFT_SAVED", null, draft.Id);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        var problems = await ValidateAsync(draft.Id);
        return new { draft.Id, draft.VersionNumber, Problems = problems.Errors, problems.Warnings };
    }

    private static JsonObject NormalizeStop(JsonNode? sc)
    {
        var mode = Json.Str(sc, "mode") ?? "NONE";
        if (!StopModes.Contains(mode)) throw new DomainException("Condição de parada inválida.");
        var o = new JsonObject { ["mode"] = mode };
        if (mode == "CUSTOM")
        {
            var expr = Json.Str(sc, "expression");
            if (string.IsNullOrWhiteSpace(expr)) throw new DomainException("Escreva a expressão da condição de parada.");
            var result = Json.Str(sc, "result") ?? "REJECTED";
            if (!StopResults.Contains(result)) throw new DomainException("Resultado da condição de parada inválido.");
            o["expression"] = expr.Trim();
            o["result"] = result;
        }
        var desc = Json.Str(sc, "description");
        if (!string.IsNullOrWhiteSpace(desc)) o["description"] = desc.Trim();
        return o;
    }

    // compila a expressão de parada com dados de exemplo (mesmo jeito das regras)
    public async Task<List<string>> CheckStopExpressionAsync(string expression)
    {
        var ctx = await _fields.ContextAsync();
        var parameters = StopParameters(Array.Empty<string>(), "APPROVED", "x", new JsonObject(), ctx);
        var inputSample = RuleCompiler.BuildSamples((await _fields.RefsAsync(Array.Empty<int>())).Where(kv => kv.Value.Source == "INPUT").ToDictionary(kv => kv.Key, kv => kv.Value), new Dictionary<string, string?>());
        if (inputSample.TryGetValue("input", out var inp)) parameters["input"] = inp;
        var known = new[] { "Rejected", "Pending", "Approved", "Errors", "Executed", "Last", "LastStep" };
        var unknown = System.Text.RegularExpressions.Regex.Matches(expression, @"\brun\.(\w+)").Select(m => m.Groups[1].Value).Where(x => !known.Contains(x)).Distinct()
            .Select(x => $"run.{x} não existe: use {string.Join(", ", known.Select(k => "run." + k))}").ToList();
        if (unknown.Count > 0) return unknown;
        var r = await RuleRunner.EvaluateAsync(new[] { new RuleToRun("stop", "stop", expression, null) }, parameters);
        return r[0].Error == null ? new() : new() { r[0].Error! };
    }

    public async Task<object> CheckExpressionAsync(CheckExpressionInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Expression)) return new { Ok = false, Errors = new[] { "A expressão está vazia." }, Warnings = Array.Empty<string>() };
        var errors = new List<string>();
        var warnings = new List<string>();
        if (input.Kind == "STOP") errors.AddRange(await CheckStopExpressionAsync(input.Expression));
        else
        {
            var fields = (await _fields.RefsAsync(Array.Empty<int>())).Where(kv => kv.Value.Source == "INPUT").ToDictionary(kv => kv.Key, kv => kv.Value);
            var r = await RuleRunner.EvaluateAsync(new[] { new RuleToRun("r", "r", input.Expression, null) }, RuleCompiler.BuildSamples(fields, new Dictionary<string, string?>()));
            if (r[0].Error != null) errors.Add(r[0].Error!);
            if (System.Text.RegularExpressions.Regex.IsMatch(input.Expression, @"\bcontext\.")) warnings.Add("O redirecionamento roda antes de qualquer política: context ainda está vazio aqui.");
        }
        return new { Ok = errors.Count == 0, Errors = errors, Warnings = warnings };
    }

    public async Task DiscardDraftAsync(int id)
    {
        var draft = await _db.WorkflowVersions.FirstOrDefaultAsync(v => v.WorkflowId == id && v.Status == VersionStatus.Draft) ?? throw new DomainException("Não há rascunho.", 404);
        var w = await _db.Workflows.FindAsync(id);
        if (w!.CurrentVersionId == null) throw new DomainException("O workflow nunca foi publicado: edite o rascunho.");
        foreach (var i in await _db.ChangeRequestItems.Where(i => i.EntityType == EntityType && i.VersionId == draft.Id).ToListAsync())
        {
            var cr = await _db.ChangeRequests.FindAsync(i.ChangeRequestId);
            if (cr != null) cr.Status = "CANCELLED";
            i.VersionId = null;
        }
        await _db.SaveChangesAsync();
        _db.WorkflowVersions.Remove(draft);
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ validação do grafo
    public record ValidationResult(List<string> Errors, List<string> Warnings, string SyncSupport, int? MaxSyncLatencyMs, string Definition);

    public async Task<ValidationResult> ValidateAsync(int versionId)
    {
        var v = await LoadVersion(versionId) ?? throw new DomainException("Versão não encontrada.");
        var types = (await StepTypesAsync()).ToDictionary(t => t.VersionId);
        var errors = new List<string>();
        var warnings = new List<string>();
        var steps = v.Steps.ToDictionary(s => s.StepId);
        string Code(Step s) => types.TryGetValue(s.StepTypeVersionId, out var t) ? t.Code : "?";
        string Label(Step s) => s.Name ?? s.StepKey;

        var starts = v.Steps.Where(s => s.IsStart).ToList();
        if (starts.Count != 1) errors.Add("marque um passo como início");
        var outgoing = v.Transitions.GroupBy(t => t.FromStepId).ToDictionary(g => g.Key, g => g.ToList());
        var policies = await _db.Policies.ToDictionaryAsync(p => p.PolicyId);
        var cbRows = await _db.ConfigurationBureaus.Where(c => c.WorkflowVersionId == v.Id).ToListAsync();
        var bureauIds = cbRows.ToDictionary(c => c.StepId, c => c.BureauId);
        var bureaus = await _db.Bureaus.ToDictionaryAsync(b => b.Id);
        var bureauVersions = await _db.BureauVersions.ToDictionaryAsync(b => b.Id);

        foreach (var s in v.Steps)
        {
            var code = Code(s);
            var info = types.GetValueOrDefault(s.StepTypeVersionId);
            var outs = outgoing.GetValueOrDefault(s.StepId, new());
            foreach (var t in outs)
                if (t.ActionResult != "*" && info != null && !info.Outcomes.Contains(t.ActionResult))
                    errors.Add($"{Label(s)}: o resultado {OutcomeLabel(t.ActionResult)} não existe para {info.Name}");
            switch (code)
            {
                case "POLICY":
                    var p = s.PolicyId.HasValue ? policies.GetValueOrDefault(s.PolicyId.Value) : null;
                    if (p == null) errors.Add($"{Label(s)}: escolha a política");
                    else if (s.VersionMode == "FOLLOW_CURRENT" && p.CurrentVersionId == null) errors.Add($"{Label(s)}: a política {p.PolicyName} ainda não foi publicada");
                    break;
                case "END":
                    var endResult = Json.Str(Json.Node(s.Config), "result") ?? "";
                    if (!RuleResults.All.Contains(endResult) && endResult != "CONSOLIDATED") errors.Add($"{Label(s)}: escolha o resultado final");
                    if (outs.Count > 0) errors.Add($"{Label(s)}: um fim não tem próximo passo");
                    break;
                case "BUREAU_CALL":
                    if (!bureauIds.ContainsKey(s.StepId)) errors.Add($"{Label(s)}: escolha o bureau");
                    else if (!outs.Any(t => t.ActionResult == "SUCCESS")) warnings.Add($"{Label(s)}: sem caminho para quando o bureau responde");
                    break;
                case "PARALLEL":
                    if (outs.Count < 2) errors.Add($"{Label(s)}: paralelo precisa de ao menos dois caminhos");
                    break;
                case "REDIRECT":
                    var rules = Json.Node(s.Config)?["rules"]?.AsArray();
                    if (Json.Int(Json.Node(s.Config), "defaultWorkflowId") == null) errors.Add($"{Label(s)}: escolha o workflow padrão do redirecionamento");
                    var targets = (rules ?? new JsonArray()).Select(r => Json.Int(r, "workflowId")).Append(Json.Int(Json.Node(s.Config), "defaultWorkflowId")).Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
                    foreach (var r in rules ?? new JsonArray())
                    {
                        if (Json.Int(r, "workflowId") == null || string.IsNullOrWhiteSpace(Json.Str(r, "expression"))) { errors.Add($"{Label(s)}: rota \"{Json.Str(r, "name")}\" incompleta"); continue; }
                        var chk = await RuleRunner.EvaluateAsync(new[] { new RuleToRun("r", "r", Json.Str(r, "expression")!, null) },
                            RuleCompiler.BuildSamples((await _fields.RefsAsync(Array.Empty<int>())).Where(kv => kv.Value.Source == "INPUT").ToDictionary(kv => kv.Key, kv => kv.Value), new Dictionary<string, string?>()));
                        if (chk[0].Error != null) errors.Add($"{Label(s)}: rota \"{Json.Str(r, "name")}\" não compila: {chk[0].Error}");
                    }
                    if (targets.Contains(v.WorkflowId)) errors.Add($"{Label(s)}: o redirecionamento não pode mandar para ele mesmo");
                    foreach (var tid in targets)
                    {
                        var tw = await _db.Workflows.FindAsync(tid);
                        if (tw == null) errors.Add($"{Label(s)}: workflow de destino {tid} não existe");
                        else if (tw.CurrentVersionId == null) errors.Add($"{Label(s)}: {tw.WorkflowName} ainda não foi publicado");
                        else if (!tw.Enabled) warnings.Add($"{Label(s)}: {tw.WorkflowName} está desligado");
                    }
                    break;
            }
        }

        var sc = Json.Node(v.StopCondition);
        if (Json.Str(sc, "mode") == "CUSTOM")
            foreach (var e in await CheckStopExpressionAsync(Json.Str(sc, "expression") ?? "false")) errors.Add($"condição de parada não compila: {e}");

        // alcançável a partir do início e sem ciclos
        if (starts.Count == 1)
        {
            var seen = new HashSet<int>();
            var stack = new HashSet<int>();
            bool cycle = false;
            void Dfs(int id)
            {
                if (stack.Contains(id)) { cycle = true; return; }
                if (!seen.Add(id)) return;
                stack.Add(id);
                foreach (var t in outgoing.GetValueOrDefault(id, new())) Dfs(t.ToStepId);
                stack.Remove(id);
            }
            Dfs(starts[0].StepId);
            if (cycle) errors.Add("o fluxo tem um ciclo (um passo volta para um anterior)");
            foreach (var s in v.Steps.Where(s => !seen.Contains(s.StepId))) warnings.Add($"{Label(s)} não é alcançado a partir do início");
        }

        // fluxo síncrono: até onde dá para responder na mesma conexão e o pior tempo até lá
        var asyncSteps = v.Steps.Where(s =>
        {
            var code = Code(s);
            if (code == "MANUAL_ANALYSIS") return true;
            if (code == "BUREAU_CALL" && bureauIds.TryGetValue(s.StepId, out var bid) && bureaus.GetValueOrDefault(bid)?.CurrentVersionId is int cv)
                return bureauVersions.GetValueOrDefault(cv)?.CallMode == "ASYNC";
            return false;
        }).Select(s => s.StepId).ToHashSet();
        var sync = asyncSteps.Count == 0 ? "FULL" : starts.Count == 1 && asyncSteps.Contains(starts[0].StepId) ? "NONE" : "PARTIAL";
        int? latency = null;
        if (starts.Count == 1 && errors.Count == 0)
        {
            int Cost(Step s)
            {
                var code = Code(s);
                if (code == "BUREAU_CALL" && bureauIds.TryGetValue(s.StepId, out var bid))
                {
                    var cb = cbRows.FirstOrDefault(c => c.StepId == s.StepId);
                    if (cb?.EnabledTimeout == true && cb.TimeStampTimeout.HasValue) return cb.TimeStampTimeout.Value;
                    return bureaus.GetValueOrDefault(bid)?.CurrentVersionId is int cv ? bureauVersions.GetValueOrDefault(cv)?.DefaultTimeoutMs ?? 3000 : 3000;
                }
                if (code == "POLICY")
                {
                    var pcfg = Json.Node(s.Config)?["bureaus"] as JsonObject;
                    return 50 + (pcfg?.Select(kv => Json.Int(kv.Value, "timeoutMs") ?? 3000).DefaultIfEmpty(0).Max() ?? 0);
                }
                return 10;
            }
            var memo = new Dictionary<int, int>();
            int Worst(int id)
            {
                if (memo.TryGetValue(id, out var m)) return m;
                if (asyncSteps.Contains(id)) return memo[id] = 0;
                var s = steps[id];
                var next = outgoing.GetValueOrDefault(id, new()).Select(t => Worst(t.ToStepId)).DefaultIfEmpty(0).Max();
                return memo[id] = Cost(s) + next;
            }
            latency = Worst(starts[0].StepId);
        }

        var definition = Json.Serialize(new
        {
            workflow = v.WorkflowName,
            version = v.VersionNumber,
            stopCondition = Json.Node(v.StopCondition),
            steps = v.Steps.OrderBy(s => s.Position).Select(s => new
            {
                key = s.StepKey, type = Code(s), name = s.Name, start = s.IsStart, policyId = s.PolicyId, versionMode = s.VersionMode,
                policyVersionId = s.PolicyVersionId, subWorkflowId = s.SubWorkflowId, subWorkflowVersionId = s.SubWorkflowVersionId,
                bureauId = bureauIds.TryGetValue(s.StepId, out var b) ? b : (int?)null, config = Json.Node(s.Config),
                on = outgoing.GetValueOrDefault(s.StepId, new()).Select(t => new { result = t.ActionResult, to = steps[t.ToStepId].StepKey }),
            }),
        });
        return new ValidationResult(errors, warnings, sync, latency, definition);
    }

    // ------------------------------------------------------------------ IVersionedHandler
    public async Task<string> EntityNameAsync(int entityId) => (await _db.Workflows.FindAsync(entityId))?.WorkflowName ?? $"Workflow {entityId}";
    public async Task<IVersionRow?> FindVersionAsync(int versionId) => await _db.WorkflowVersions.FindAsync(versionId);
    public async Task<IVersionRow?> InFlightAsync(int entityId) => await _db.WorkflowVersions.FirstOrDefaultAsync(v => v.WorkflowId == entityId &&
        (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
    public async Task<int?> CurrentVersionIdAsync(int entityId) => (await _db.Workflows.FindAsync(entityId))?.CurrentVersionId;

    public async Task<List<string>> ValidateForSubmitAsync(int versionId)
    {
        var r = await ValidateAsync(versionId);
        if (r.Errors.Count == 0)
        {
            var v = await _db.WorkflowVersions.FindAsync(versionId);
            v!.Definition = r.Definition;
            v.SyncSupport = r.SyncSupport;
            v.MaxSyncLatencyMs = r.MaxSyncLatencyMs;
            await _db.SaveChangesAsync();
        }
        return r.Errors;
    }

    public async Task<JsonNode?> RunTestsAsync(int entityId, int versionId)
    {
        var r = await ValidateAsync(versionId);
        return new JsonObject
        {
            ["total"] = 0, ["passed"] = 0, ["failed"] = 0, ["cases"] = new JsonArray(),
            ["warnings"] = new JsonArray(r.Warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray()),
            ["syncSupport"] = r.SyncSupport, ["maxSyncLatencyMs"] = r.MaxSyncLatencyMs,
        };
    }

    public async Task OnPublishAsync(int entityId, IVersionRow version)
    {
        var v = (WorkflowVersion)version;
        var w = await _db.Workflows.FindAsync(entityId) ?? throw new DomainException("Workflow não encontrado.");
        w.CurrentVersionId = v.Id;
        w.WorkflowName = v.WorkflowName;
        w.WorkflowDescription = v.WorkflowDescription;
        w.Tags = v.Tags;
        w.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    public async Task<IVersionRow> CopyAsDraftAsync(int entityId, int fromVersionId, int userId, string note)
    {
        var src = await LoadVersion(fromVersionId) ?? throw new DomainException("Versão não encontrada.");
        var next = await _db.WorkflowVersions.Where(v => v.WorkflowId == entityId).MaxAsync(v => v.VersionNumber) + 1;
        var copy = new WorkflowVersion
        {
            WorkflowId = entityId, VersionNumber = next, WorkflowName = src.WorkflowName, WorkflowDescription = src.WorkflowDescription, Tags = src.Tags,
            EnabledReversion = src.EnabledReversion, Definition = src.Definition, ParametersSchema = src.ParametersSchema, Layout = src.Layout, StopCondition = src.StopCondition,
            SyncSupport = src.SyncSupport, MaxSyncLatencyMs = src.MaxSyncLatencyMs, BasedOnVersionId = src.Id, CreatedBy = userId,
            ChangeNote = string.IsNullOrEmpty(note) ? null : note,
        };
        _db.WorkflowVersions.Add(copy);
        await _db.SaveChangesAsync();
        var map = new Dictionary<int, Step>();
        foreach (var s in src.Steps)
        {
            var n = new Step
            {
                WorkflowVersionId = copy.Id, StepKey = s.StepKey, Name = s.Name, StepTypeVersionId = s.StepTypeVersionId, Position = s.Position, IsStart = s.IsStart,
                PolicyId = s.PolicyId, PolicyVersionId = s.PolicyVersionId, SubWorkflowId = s.SubWorkflowId, SubWorkflowVersionId = s.SubWorkflowVersionId,
                VersionMode = s.VersionMode, Config = s.Config, Inputs = s.Inputs,
            };
            _db.Steps.Add(n);
            map[s.StepId] = n;
        }
        await _db.SaveChangesAsync();
        foreach (var t in src.Transitions)
            _db.StepTransitions.Add(new StepTransition { WorkflowVersionId = copy.Id, FromStepId = map[t.FromStepId].StepId, ActionResult = t.ActionResult, ToStepId = map[t.ToStepId].StepId });
        foreach (var c in await _db.ConfigurationBureaus.Where(c => c.WorkflowVersionId == src.Id).ToListAsync())
            _db.ConfigurationBureaus.Add(new ConfigurationBureau
            {
                StepId = map[c.StepId].StepId, WorkflowVersionId = copy.Id, BureauId = c.BureauId, EnabledCache = c.EnabledCache, TimeStampCache = c.TimeStampCache,
                EnabledTimeout = c.EnabledTimeout, TimeStampTimeout = c.TimeStampTimeout, TimeUnit = c.TimeUnit, TimeMeasurement = c.TimeMeasurement, UseCacheTimeout = c.UseCacheTimeout,
            });
        foreach (var iv in await _db.InputValidations.Where(c => c.WorkflowVersionId == src.Id).ToListAsync())
            _db.InputValidations.Add(new InputValidation
            {
                StepId = map[iv.StepId].StepId, WorkflowVersionId = copy.Id, InputValidationName = iv.InputValidationName, Expression = iv.Expression,
                ConditionTree = iv.ConditionTree, SuccessEvent = iv.SuccessEvent, ErrorType = iv.ErrorType, PositionExecute = iv.PositionExecute,
            });
        await _db.SaveChangesAsync();
        return copy;
    }

    public async Task<List<DiffEntry>> DiffAsync(int? baseVersionId, int versionId)
    {
        var v = await LoadVersion(versionId) ?? throw new DomainException("Versão não encontrada.");
        var b = baseVersionId is int id ? await LoadVersion(id) : null;
        var types = await _db.StepTypeVersions.Join(_db.StepTypes, sv => sv.StepTypeId, t => t.StepTypeId, (sv, t) => new { sv.Id, t.Name }).ToDictionaryAsync(x => x.Id, x => x.Name);
        var policies = await _db.Policies.ToDictionaryAsync(p => p.PolicyId, p => p.PolicyName);
        var pv = await _db.PolicyVersions.ToDictionaryAsync(p => p.Id, p => p.VersionNumber);
        var bureauNames = await _db.Bureaus.ToDictionaryAsync(x => x.Id, x => x.Name);
        var wfNames = await _db.Workflows.ToDictionaryAsync(x => x.WorkflowId, x => x.WorkflowName);
        var diff = new List<DiffEntry>();
        string Describe(WorkflowVersion wv, Step s)
        {
            var d = types.GetValueOrDefault(s.StepTypeVersionId) ?? "";
            if (s.PolicyId.HasValue) d += $": {policies.GetValueOrDefault(s.PolicyId.Value)} ({(s.VersionMode == "PINNED" ? $"fixada v{pv.GetValueOrDefault(s.PolicyVersionId ?? 0)}" : "segue a publicada")})";
            var outs = wv.Transitions.Where(t => t.FromStepId == s.StepId).Select(t => $"{OutcomeLabel(t.ActionResult)} → {wv.Steps.First(x => x.StepId == t.ToStepId).StepKey}");
            var o = string.Join("; ", outs);
            var cfg = Json.Node(s.Config) as JsonObject;
            if (cfg?["bureaus"] is JsonObject bo)
                foreach (var (k, val) in bo)
                {
                    var bn = bureauNames.GetValueOrDefault(int.TryParse(k, out var bid) ? bid : 0) ?? k;
                    var fb = Json.Int(val, "fallbackBureauId");
                    d += $"\n{bn}: timeout {Json.Int(val, "timeoutMs")} ms, cache {(Json.Bool(val, "cache") ? "sim" : "não")}" + (fb.HasValue ? $", contingência {bureauNames.GetValueOrDefault(fb.Value)}" : "");
                }
            if (cfg?["rules"] is JsonArray routes)
            {
                var n = 1;
                foreach (var r in routes)
                    d += $"\nRota {n++} — {Json.Str(r, "name")}: {Json.Str(r, "expression")} → {wfNames.GetValueOrDefault(Json.Int(r, "workflowId") ?? 0)}";
                d += $"\nPadrão → {wfNames.GetValueOrDefault(Json.Int(cfg, "defaultWorkflowId") ?? 0) ?? "(nenhum)"}";
            }
            var rest = cfg?.Where(kv => kv.Key is not ("bureaus" or "rules" or "defaultWorkflowId")).Select(kv => $"{kv.Key}: {kv.Value?.ToJsonString()}").ToList() ?? new();
            if (rest.Count > 0) d += "\n" + string.Join(", ", rest);
            return o.Length > 0 ? $"{d}\nSaídas: {o}" : d;
        }
        if (b == null || b.WorkflowName != v.WorkflowName) diff.Add(new DiffEntry("name", "Nome", b == null ? "nova" : "alterada", b?.WorkflowName, v.WorkflowName));
        if ((b?.WorkflowDescription ?? "") != (v.WorkflowDescription ?? "")) diff.Add(new DiffEntry("description", "Descrição", "alterada", b?.WorkflowDescription, v.WorkflowDescription));
        var stopAfter = StopLabel(Json.Node(v.StopCondition));
        var stopBefore = b == null ? null : StopLabel(Json.Node(b.StopCondition));
        if (stopBefore != stopAfter && !(b == null && Json.Str(Json.Node(v.StopCondition), "mode") == "NONE"))
            diff.Add(new DiffEntry("stopCondition", "Condição de parada", b == null ? "nova" : "alterada", stopBefore, stopAfter));
        var before = b?.Steps.ToDictionary(s => s.StepKey) ?? new();
        foreach (var s in v.Steps.OrderBy(s => s.Position))
        {
            var after = Describe(v, s);
            if (!before.TryGetValue(s.StepKey, out var o)) diff.Add(new DiffEntry(s.StepKey, s.Name ?? s.StepKey, "nova", null, after));
            else
            {
                var bd = Describe(b!, o);
                if (bd != after) diff.Add(new DiffEntry(s.StepKey, s.Name ?? s.StepKey, "alterada", bd, after));
            }
        }
        foreach (var o in before.Values.Where(o => v.Steps.All(s => s.StepKey != o.StepKey)))
            diff.Add(new DiffEntry(o.StepKey, o.Name ?? o.StepKey, "removida", Describe(b!, o), null));
        return diff;
    }

    public async Task<List<ImpactEntry>> ImpactAsync(int entityId, int versionId)
    {
        var parents = await (from s in _db.Steps
                             join wv in _db.WorkflowVersions on s.WorkflowVersionId equals wv.Id
                             join w in _db.Workflows on wv.WorkflowId equals w.WorkflowId
                             where s.SubWorkflowId == entityId && w.CurrentVersionId == wv.Id
                             select new { w.WorkflowId, w.WorkflowName, s.VersionMode }).ToListAsync();
        var partners = await (from b in _db.WorkflowBindings join p in _db.Partners on b.PartnerId equals p.PartnerId
                              where b.WorkflowId == entityId && b.Status == VersionStatus.Published select p.Name).ToListAsync();
        var list = parents.Select(p => new ImpactEntry(p.WorkflowId, p.WorkflowName, p.VersionMode == "PINNED" ? "sub-workflow fixado" : "sub-workflow (segue a publicada)",
            p.VersionMode == "PINNED" ? "não muda" : "passa a usar esta versão ao publicar")).ToList();
        if (partners.Count > 0) list.Insert(0, new ImpactEntry(entityId, await EntityNameAsync(entityId), "partners: " + string.Join(", ", partners), "novas transações usam esta versão; as em andamento terminam na versão em que começaram"));
        return list;
    }
}
