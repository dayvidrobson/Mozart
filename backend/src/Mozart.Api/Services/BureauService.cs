using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;

namespace Mozart.Api.Services;

public record BureauFieldInput(string Path, string Name, int Type, string? Description);

public record BureauIdentityInput(string Name, string? Status, int? CategoryId, string? Description);

public record BureauDraftInput(string CallMode, int? TimeoutMs, int? CacheSeconds, string? Connector, string? Endpoint,
    string? CredentialRef, string? ParameterName, int? Retries, JsonNode? SampleResponse, List<BureauFieldInput> Fields, string? ChangeNote);

public record BureauEnabledInput(bool Enabled, string? Reason);

public class BureauService : IVersionedHandler
{
    private readonly MozartDbContext _db;
    private readonly CurrentUser _user;

    public BureauService(MozartDbContext db, CurrentUser user) { _db = db; _user = user; }

    public string EntityType => "BUREAU";

    public static readonly string[] Statuses = { "Ativo", "Em teste", "Inativo" };

    public async Task<List<object>> ListAsync(string? q)
    {
        var cats = await _db.BureauCategories.ToDictionaryAsync(c => c.Id, c => c.Name);
        var versions = await _db.BureauVersions.Select(v => new { v.Id, v.BureauId, v.VersionNumber, v.Status, v.CallMode }).ToListAsync();
        var bureaus = await _db.Bureaus.OrderBy(b => b.Name).ToListAsync();
        var policyCount = await (from b in _db.BureausAssociatedInPolicys
                                 join p in _db.Policies on b.PolicyVersionId equals p.CurrentVersionId
                                 group b by b.BureauId into g select new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        return bureaus.Where(b => string.IsNullOrWhiteSpace(q) || b.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(b =>
            {
                var cur = versions.FirstOrDefault(v => v.Id == b.CurrentVersionId);
                var inflight = versions.FirstOrDefault(v => v.BureauId == b.Id && v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
                return (object)new
                {
                    b.Id, b.Name, b.Status, b.Enabled, b.Description, Category = b.BureauCategoryId.HasValue ? cats.GetValueOrDefault(b.BureauCategoryId.Value) : null,
                    CurrentVersionNumber = cur?.VersionNumber, CallMode = cur?.CallMode,
                    InFlightVersionNumber = inflight?.VersionNumber, InFlightStatusLabel = inflight == null ? null : ApprovalService.StatusLabel(inflight.Status),
                    PoliciesCount = policyCount.GetValueOrDefault(b.Id),
                };
            }).ToList();
    }

    public async Task<object> GetAsync(int id)
    {
        var b = await _db.Bureaus.FindAsync(id) ?? throw new DomainException("Bureau não encontrado.", 404);
        var all = await _db.BureauVersions.Where(v => v.BureauId == id).OrderByDescending(v => v.VersionNumber).ToListAsync();
        var inflight = all.FirstOrDefault(v => v.Status is VersionStatus.Draft or VersionStatus.PendingApproval or VersionStatus.Approved);
        var shown = inflight ?? all.FirstOrDefault(v => v.Id == b.CurrentVersionId) ?? all.FirstOrDefault();
        var current = all.FirstOrDefault(v => v.Id == b.CurrentVersionId);
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);

        // onde cada campo é usado (políticas publicadas)
        var fieldUse = await (from pf in _db.PolicyVersionFields
                              join f in _db.FieldDefinitions on pf.FieldId equals f.Id
                              join p in _db.Policies on pf.PolicyVersionId equals p.CurrentVersionId
                              where f.BureauId == id
                              select new { f.JsonNameField, p.PolicyName }).ToListAsync();
        var currentFields = current == null ? new List<OutputField>() : OutputSchema.Parse(current.OutputSchema);

        var policies = await (from a in _db.BureausAssociatedInPolicys
                              join p in _db.Policies on a.PolicyVersionId equals p.CurrentVersionId
                              where a.BureauId == id select new { p.PolicyId, p.PolicyName }).ToListAsync();
        var partners = await (from a in _db.BureausAssociatedInPartners
                              join p in _db.Partners on a.PartnerBureauVersionId equals p.CurrentBureauVersionId
                              where a.BureauId == id
                              select new { p.Name, a.ContractMode, a.MonthlyCallLimit, a.MonthlyBudget, a.OnLimit, a.Enabled }).ToListAsync();
        var costs = await _db.BureauCosts.Include(c => c.Tiers).Where(c => c.BureauId == id && c.Status == VersionStatus.Published).ToListAsync();
        var partnerNames = await _db.Partners.ToDictionaryAsync(p => p.PartnerId, p => p.Name);
        var pendingCr = inflight == null ? null : await _db.ChangeRequestItems
            .Where(i => i.EntityType == EntityType && i.VersionId == inflight.Id)
            .Join(_db.ChangeRequests, i => i.ChangeRequestId, c => c.Id, (i, c) => new { c.Id, c.Status }).FirstOrDefaultAsync();

        object? Dto(BureauVersion? v)
        {
            if (v == null) return null;
            var cfg = BureauConfig.Parse(v.Config);
            return new
            {
                v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status), v.CallMode,
                TimeoutMs = v.DefaultTimeoutMs, CacheSeconds = v.DefaultCacheSeconds, cfg.Connector, cfg.Endpoint, cfg.CredentialRef,
                cfg.ParameterName, cfg.Retries, SampleResponse = Json.Node(cfg.SampleResponse), v.ChangeNote,
                Fields = OutputSchema.Parse(v.OutputSchema).Select(f => new
                {
                    f.Path, f.Name, f.Type, TypeLabel = FieldTypes.Label(f.Type), f.Description,
                    IsNew = current != null && current.Id != v.Id && currentFields.All(c => c.Path != f.Path),
                    UsedIn = fieldUse.Where(u => u.JsonNameField == f.Path).Select(u => u.PolicyName).Distinct().ToList(),
                }),
            };
        }

        return new
        {
            b.Id, b.Name, b.Status, b.Enabled, b.DisabledReason, b.Description, CategoryId = b.BureauCategoryId,
            CurrentVersionNumber = current?.VersionNumber,
            Editing = Dto(shown),
            InFlight = inflight == null ? null : new { inflight.Id, inflight.VersionNumber, inflight.Status, StatusLabel = ApprovalService.StatusLabel(inflight.Status) },
            ChangeRequest = pendingCr,
            Versions = all.Select(v => new
            {
                v.Id, v.VersionNumber, v.Status, StatusLabel = ApprovalService.StatusLabel(v.Status), v.ChangeNote, v.CreatedAt,
                CreatedBy = users.GetValueOrDefault(v.CreatedBy), v.PublishedAt,
                PublishedBy = v.PublishedBy.HasValue ? users.GetValueOrDefault(v.PublishedBy.Value) : null,
                CanRollback = v.Status == VersionStatus.Retired && inflight == null,
            }),
            Policies = policies,
            Partners = partners,
            Costs = costs.Select(c => new
            {
                Partner = c.PartnerId.HasValue ? partnerNames.GetValueOrDefault(c.PartnerId.Value) : "Todos (preço de tabela)",
                c.PricingModel, c.MonthlyFee, c.IncludedCalls, c.ValidFrom, c.ValidTo, c.Currency,
                Tiers = c.Tiers.OrderBy(t => t.FromCall).Select(t => new { t.FromCall, t.ToCall, t.UnitCost }),
            }),
            Audit = await _db.AuditLogs.Where(a => a.EntityType == EntityType && a.EntityId == id && (a.Action == "DISABLED" || a.Action == "ENABLED"))
                .OrderByDescending(a => a.OccurredAt).Take(5).Select(a => new { a.OccurredAt, a.Action, a.Data, a.ActorId }).ToListAsync(),
        };
    }

    public async Task<int> CreateAsync(BureauIdentityInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new DomainException("Informe o nome do bureau.");
        var b = new Bureau { Name = input.Name.Trim(), Status = input.Status ?? "Em teste", BureauCategoryId = input.CategoryId, Description = input.Description };
        _db.Bureaus.Add(b);
        await _db.SaveChangesAsync();
        var cfg = new BureauConfig { ParameterName = Keys.Slug(b.Name, upper: false) };
        _db.BureauVersions.Add(new BureauVersion
        {
            BureauId = b.Id, VersionNumber = 1, Config = cfg.ToJson(), OutputSchema = OutputSchema.ToJson(Array.Empty<OutputField>()),
            DefaultTimeoutMs = 3000, CreatedBy = _user.Id, ChangeNote = "Criação do bureau",
        });
        Audit.Log(_db, _user.Id, EntityType, b.Id, "CREATED");
        await _db.SaveChangesAsync();
        return b.Id;
    }

    // Nome, status, categoria e descrição não mudam o comportamento: salvam direto (com auditoria)
    public async Task UpdateIdentityAsync(int id, BureauIdentityInput input)
    {
        var b = await _db.Bureaus.FindAsync(id) ?? throw new DomainException("Bureau não encontrado.", 404);
        if (input.Status != null && !Statuses.Contains(input.Status)) throw new DomainException("Status inválido.");
        var before = new { b.Name, b.Status, b.BureauCategoryId, b.Description };
        b.Name = input.Name.Trim(); b.Status = input.Status; b.BureauCategoryId = input.CategoryId; b.Description = input.Description;
        Audit.Log(_db, _user.Id, EntityType, id, "UPDATED", new { before, after = input });
        await _db.SaveChangesAsync();
    }

    // Chave de emergência: vale na hora, sem aprovação, e fica auditada
    public async Task SetEnabledAsync(int id, BureauEnabledInput input)
    {
        var b = await _db.Bureaus.FindAsync(id) ?? throw new DomainException("Bureau não encontrado.", 404);
        if (!input.Enabled && string.IsNullOrWhiteSpace(input.Reason)) throw new DomainException("Informe o motivo para desligar o bureau.");
        b.Enabled = input.Enabled;
        b.DisabledReason = input.Enabled ? null : input.Reason;
        Audit.Log(_db, _user.Id, EntityType, id, input.Enabled ? "ENABLED" : "DISABLED", new { input.Reason });
        await _db.SaveChangesAsync();
    }

    private async Task<BureauVersion> GetOrCreateDraft(int id)
    {
        var inflight = await _db.BureauVersions.FirstOrDefaultAsync(v => v.BureauId == id &&
            (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
        if (inflight != null)
        {
            if (inflight.Status != VersionStatus.Draft) throw new DomainException($"A v{inflight.VersionNumber} está em aprovação. Aguarde a decisão para editar.", 409);
            return inflight;
        }
        var b = await _db.Bureaus.FindAsync(id) ?? throw new DomainException("Bureau não encontrado.", 404);
        return (BureauVersion)await CopyAsDraftAsync(id, b.CurrentVersionId ?? throw new DomainException("Bureau sem versão."), _user.Id, "");
    }

    public async Task<object> SaveDraftAsync(int id, BureauDraftInput input)
    {
        if (input.CallMode is not ("SYNC" or "ASYNC")) throw new DomainException("Modo de chamada inválido.");
        var paths = input.Fields.Select(f => f.Path.Trim()).ToList();
        if (paths.Any(string.IsNullOrWhiteSpace)) throw new DomainException("Todo campo precisa do caminho na resposta.");
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count) throw new DomainException("Há campos com o mesmo caminho.");
        if (paths.Any(p => !System.Text.RegularExpressions.Regex.IsMatch(p, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$")))
            throw new DomainException("Caminho inválido: use letras, números e ponto (ex.: Details.Score).");

        var draft = await GetOrCreateDraft(id);
        var cfg = BureauConfig.Parse(draft.Config);
        cfg.Connector = input.Connector ?? cfg.Connector;
        cfg.Endpoint = input.Endpoint;
        cfg.CredentialRef = input.CredentialRef;
        if (!string.IsNullOrWhiteSpace(input.ParameterName))
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(input.ParameterName, @"^[a-z][a-z0-9_]*$")) throw new DomainException("Nome nas regras: letras minúsculas, números e _.");
            cfg.ParameterName = input.ParameterName;
        }
        cfg.Retries = input.Retries ?? cfg.Retries;
        cfg.SampleResponse = input.SampleResponse?.ToJsonString();
        draft.Config = cfg.ToJson();
        draft.OutputSchema = OutputSchema.ToJson(input.Fields.Select(f => new OutputField(f.Path.Trim(), f.Name, f.Type, f.Description)));
        draft.CallMode = input.CallMode;
        draft.DefaultTimeoutMs = input.TimeoutMs;
        draft.DefaultCacheSeconds = input.CacheSeconds;
        draft.ChangeNote = input.ChangeNote ?? draft.ChangeNote;
        draft.UpdatedAt = DateTime.UtcNow;
        Audit.Log(_db, _user.Id, EntityType, id, "DRAFT_SAVED", null, draft.Id);
        await _db.SaveChangesAsync();
        return new { draft.Id, draft.VersionNumber };
    }

    public async Task DiscardDraftAsync(int id)
    {
        var draft = await _db.BureauVersions.FirstOrDefaultAsync(v => v.BureauId == id && v.Status == VersionStatus.Draft) ?? throw new DomainException("Não há rascunho.", 404);
        var b = await _db.Bureaus.FindAsync(id);
        if (b!.CurrentVersionId == null) throw new DomainException("O bureau nunca foi publicado: edite o rascunho.");
        foreach (var i in await _db.ChangeRequestItems.Where(i => i.EntityType == EntityType && i.VersionId == draft.Id).ToListAsync())
        {
            var cr = await _db.ChangeRequests.FindAsync(i.ChangeRequestId);
            if (cr != null) cr.Status = "CANCELLED";
            i.VersionId = null;
        }
        await _db.SaveChangesAsync();
        _db.BureauVersions.Remove(draft);
        await _db.SaveChangesAsync();
    }

    // "Colar resposta de exemplo": sugere campos a partir de um JSON
    public static List<object> SuggestFields(JsonNode? sample)
    {
        var list = new List<object>();
        void Walk(JsonNode? n, string prefix)
        {
            if (n is JsonObject o)
            {
                foreach (var (k, v) in o)
                {
                    var path = prefix.Length == 0 ? k : $"{prefix}.{k}";
                    if (v is JsonObject) Walk(v, path);
                    else list.Add(new { Path = path, Name = k, Type = TypeOf(v), TypeLabel = FieldTypes.Label(TypeOf(v)) });
                }
            }
        }
        Walk(sample, "");
        return list;
    }

    private static int TypeOf(JsonNode? v) => v?.GetValueKind() switch
    {
        JsonValueKind.Number => FieldTypes.Number,
        JsonValueKind.True or JsonValueKind.False => FieldTypes.Boolean,
        JsonValueKind.Array => FieldTypes.List,
        _ => FieldTypes.Text
    };

    // ------------------------------------------------------------------ IVersionedHandler
    public async Task<string> EntityNameAsync(int entityId) => (await _db.Bureaus.FindAsync(entityId))?.Name ?? $"Bureau {entityId}";
    public async Task<IVersionRow?> FindVersionAsync(int versionId) => await _db.BureauVersions.FindAsync(versionId);
    public async Task<IVersionRow?> InFlightAsync(int entityId) => await _db.BureauVersions.FirstOrDefaultAsync(v => v.BureauId == entityId &&
        (v.Status == VersionStatus.Draft || v.Status == VersionStatus.PendingApproval || v.Status == VersionStatus.Approved));
    public async Task<int?> CurrentVersionIdAsync(int entityId) => (await _db.Bureaus.FindAsync(entityId))?.CurrentVersionId;

    public async Task<List<string>> ValidateForSubmitAsync(int versionId)
    {
        var v = await _db.BureauVersions.FindAsync(versionId) ?? throw new DomainException("Versão não encontrada.");
        var errors = new List<string>();
        var cfg = BureauConfig.Parse(v.Config);
        if (string.IsNullOrWhiteSpace(cfg.ParameterName)) errors.Add("informe o nome do bureau nas regras");
        if (v.CallMode == "SYNC" && v.DefaultTimeoutMs is null) errors.Add("bureau síncrono precisa de timeout");
        var fields = OutputSchema.Parse(v.OutputSchema);
        if (fields.Count == 0) errors.Add("cadastre ao menos um campo da resposta");
        // campo usado por política publicada não pode sumir
        var b = await _db.Bureaus.FindAsync(v.BureauId);
        var used = await (from pf in _db.PolicyVersionFields
                          join f in _db.FieldDefinitions on pf.FieldId equals f.Id
                          join p in _db.Policies on pf.PolicyVersionId equals p.CurrentVersionId
                          where f.BureauId == v.BureauId select new { f.JsonNameField, p.PolicyName }).ToListAsync();
        foreach (var u in used.Where(u => fields.All(f => f.Path != u.JsonNameField)))
            errors.Add($"o campo {u.JsonNameField} é usado na política {u.PolicyName}");
        // parâmetro não pode repetir o de outro bureau
        var others = await _db.Bureaus.Where(x => x.Id != v.BureauId && x.CurrentVersionId != null)
            .Join(_db.BureauVersions, x => x.CurrentVersionId, bv => bv.Id, (x, bv) => new { x.Name, bv.Config }).ToListAsync();
        if (others.Any(o => BureauConfig.Parse(o.Config).ParameterName == cfg.ParameterName) || cfg.ParameterName == "input")
            errors.Add($"o nome nas regras \"{cfg.ParameterName}\" já é usado");
        if (cfg.SampleResponse != null)
        {
            var sample = Json.Node(cfg.SampleResponse);
            foreach (var f in fields.Where(f => Lookup(sample, f.Path) == null))
                errors.Add($"o campo {f.Path} não existe na resposta de exemplo");
        }
        _ = b;
        return errors;
    }

    private static JsonNode? Lookup(JsonNode? n, string path)
    {
        foreach (var part in path.Split('.')) { if (n is not JsonObject o || !o.TryGetPropertyValue(part, out n)) return null; }
        return n ?? JsonValue.Create("null");
    }

    public Task<JsonNode?> RunTestsAsync(int entityId, int versionId) => Task.FromResult<JsonNode?>(null);

    // Publicar o bureau atualiza o catálogo de campos (FieldDefinitions) que o construtor de regras usa
    public async Task OnPublishAsync(int entityId, IVersionRow version)
    {
        var v = (BureauVersion)version;
        var b = await _db.Bureaus.FindAsync(entityId) ?? throw new DomainException("Bureau não encontrado.");
        b.CurrentVersionId = v.Id;
        var cfg = BureauConfig.Parse(v.Config);
        var fields = OutputSchema.Parse(v.OutputSchema);
        var existing = await _db.FieldDefinitions.Where(f => f.BureauId == entityId).ToListAsync();
        foreach (var f in fields)
        {
            var key = $"bureau.{cfg.ParameterName}.{f.Path}";
            var row = existing.FirstOrDefault(e => e.FieldKey == key);
            if (row == null)
            {
                row = new FieldDefinition { FieldKey = key, Source = "BUREAU", BureauId = entityId };
                _db.FieldDefinitions.Add(row);
            }
            row.Name = f.Name; row.Type = f.Type; row.JsonNameField = f.Path; row.Description = f.Description;
            row.RuleParameterName = cfg.ParameterName; row.Enabled = true; row.UpdatedAt = DateTime.UtcNow;
        }
        foreach (var e in existing.Where(e => fields.All(f => $"bureau.{cfg.ParameterName}.{f.Path}" != e.FieldKey)))
            e.Enabled = false;
        await _db.SaveChangesAsync();
    }

    public async Task<IVersionRow> CopyAsDraftAsync(int entityId, int fromVersionId, int userId, string note)
    {
        var src = await _db.BureauVersions.FindAsync(fromVersionId) ?? throw new DomainException("Versão não encontrada.");
        var next = await _db.BureauVersions.Where(v => v.BureauId == entityId).MaxAsync(v => v.VersionNumber) + 1;
        var copy = new BureauVersion
        {
            BureauId = entityId, VersionNumber = next, CallMode = src.CallMode, Config = src.Config, OutputSchema = src.OutputSchema,
            DefaultTimeoutMs = src.DefaultTimeoutMs, DefaultCacheSeconds = src.DefaultCacheSeconds, BasedOnVersionId = src.Id,
            CreatedBy = userId, ChangeNote = string.IsNullOrEmpty(note) ? null : note,
        };
        _db.BureauVersions.Add(copy);
        await _db.SaveChangesAsync();
        return copy;
    }

    public async Task<List<DiffEntry>> DiffAsync(int? baseVersionId, int versionId)
    {
        var v = await _db.BureauVersions.FindAsync(versionId) ?? throw new DomainException("Versão não encontrada.");
        var b = baseVersionId is int id ? await _db.BureauVersions.FindAsync(id) : null;
        var diff = new List<DiffEntry>();
        var cv = BureauConfig.Parse(v.Config);
        var cb = b == null ? null : BureauConfig.Parse(b.Config);
        void F(string key, string label, string? before, string? after)
        {
            if ((before ?? "") != (after ?? "")) diff.Add(new DiffEntry(key, label, b == null ? "nova" : "alterada", before, after));
        }
        F("callMode", "Modo", b?.CallMode == "ASYNC" ? "Assíncrono" : b == null ? null : "Síncrono", v.CallMode == "ASYNC" ? "Assíncrono" : "Síncrono");
        F("timeout", "Timeout (ms)", b?.DefaultTimeoutMs?.ToString(), v.DefaultTimeoutMs?.ToString());
        F("cache", "Cache (s)", b?.DefaultCacheSeconds?.ToString(), v.DefaultCacheSeconds?.ToString());
        F("endpoint", "Endpoint", cb?.Endpoint, cv.Endpoint);
        F("credential", "Credencial", cb?.CredentialRef, cv.CredentialRef);
        F("param", "Nome nas regras", cb?.ParameterName, cv.ParameterName);
        var before = b == null ? new() : OutputSchema.Parse(b.OutputSchema).ToDictionary(f => f.Path);
        var after = OutputSchema.Parse(v.OutputSchema);
        foreach (var f in after)
        {
            var desc = $"{f.Name} · {FieldTypes.Label(f.Type)}";
            if (!before.TryGetValue(f.Path, out var o)) diff.Add(new DiffEntry(f.Path, f.Path, "nova", null, desc));
            else if (o.Name != f.Name || o.Type != f.Type || o.Description != f.Description) diff.Add(new DiffEntry(f.Path, f.Path, "alterada", $"{o.Name} · {FieldTypes.Label(o.Type)}", desc));
        }
        foreach (var o in before.Values.Where(o => after.All(f => f.Path != o.Path)))
            diff.Add(new DiffEntry(o.Path, o.Path, "removida", o.Name, null));
        return diff;
    }

    public async Task<List<ImpactEntry>> ImpactAsync(int entityId, int versionId)
    {
        // workflows que chamam o bureau por uma política ou por um step BUREAU_CALL
        var viaPolicy = await (from s in _db.Steps
                               join wv in _db.WorkflowVersions on s.WorkflowVersionId equals wv.Id
                               join w in _db.Workflows on wv.WorkflowId equals w.WorkflowId
                               join p in _db.Policies on s.PolicyId equals p.PolicyId
                               join a in _db.BureausAssociatedInPolicys on p.CurrentVersionId equals a.PolicyVersionId
                               where w.CurrentVersionId == wv.Id && a.BureauId == entityId
                               select new { w.WorkflowId, w.WorkflowName, p.PolicyName }).ToListAsync();
        var direct = await (from c in _db.ConfigurationBureaus
                            join wv in _db.WorkflowVersions on c.WorkflowVersionId equals wv.Id
                            join w in _db.Workflows on wv.WorkflowId equals w.WorkflowId
                            where w.CurrentVersionId == wv.Id && c.BureauId == entityId
                            select new { w.WorkflowId, w.WorkflowName }).ToListAsync();
        var list = viaPolicy.GroupBy(x => new { x.WorkflowId, x.WorkflowName })
            .Select(g => new ImpactEntry(g.Key.WorkflowId, g.Key.WorkflowName, "pela política " + string.Join(", ", g.Select(x => x.PolicyName).Distinct()), "usa esta versão ao publicar")).ToList();
        list.AddRange(direct.Where(d => list.All(l => l.WorkflowId != d.WorkflowId))
            .Select(d => new ImpactEntry(d.WorkflowId, d.WorkflowName, "chamada direta", "usa esta versão ao publicar")));
        return list;
    }
}
