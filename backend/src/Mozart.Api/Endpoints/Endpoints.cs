using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;
using Mozart.Api.Services;

namespace Mozart.Api.Endpoints;

public record FieldInput(string FieldKey, string Name, int Type, string Path, string? Description, string Source);

public static class Endpoints
{
    public static void MapMozart(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ---------------------------------------------------------------- sessão e catálogos
        api.MapGet("/me", async (CurrentUser u, MozartDbContext db) =>
        {
            var user = await db.Users.FindAsync(u.Id);
            return new { u.Id, user?.Name, user?.Email, Roles = u.Roles };
        });
        api.MapGet("/users", async (MozartDbContext db) =>
            (await db.Users.Include(x => x.Roles).ThenInclude(r => r.Role).Where(x => x.Status != "DISABLED").OrderBy(x => x.UserId).ToListAsync())
            .Select(x => new { Id = x.UserId, x.Name, x.Email, Roles = x.Roles.Select(r => r.Role!.Name) }));

        api.MapGet("/lookups", async (MozartDbContext db, WorkflowService wf, FieldCatalog fields) =>
        {
            var pv = await db.PolicyVersions.Where(v => v.Status == VersionStatus.Published || v.Status == VersionStatus.Retired)
                .Select(v => new { v.Id, v.PolicyId, v.VersionNumber, v.Status }).ToListAsync();
            var wv = await db.WorkflowVersions.Where(v => v.Status == VersionStatus.Published || v.Status == VersionStatus.Retired)
                .Select(v => new { v.Id, v.WorkflowId, v.VersionNumber, v.Status }).ToListAsync();
            var bp = await fields.BureauParamsAsync();
            var policyBureaus = (await db.BureausAssociatedInPolicys.Select(a => new { a.PolicyVersionId, a.BureauId }).ToListAsync())
                .GroupBy(a => a.PolicyVersionId).ToDictionary(g => g.Key, g => g.Select(x => x.BureauId).ToList());
            return new
            {
                Categories = await db.BureauCategories.OrderBy(c => c.Name).ToListAsync(),
                BureauStatuses = BureauService.Statuses,
                PriorityTiers = await db.PriorityTiers.OrderBy(t => t.Rank).Select(t => new { t.PriorityTierId, t.Code, t.Name, t.ReservedForSync }).ToListAsync(),
                StepTypes = await wf.StepTypesAsync(),
                Results = RuleResults.All.Select(r => new { Code = r, Label = PolicyService.ResultLabel(r) }),
                Operators = ExpressionBuilder.Operators.Select(o => new { Code = o.Key, Label = o.Value }),
                FieldTypes = new[] { 1, 2, 3, 4 }.Select(t => new { Code = t, Label = FieldTypes.Label(t) }),
                Bureaus = (await db.Bureaus.OrderBy(b => b.Name).ToListAsync()).Select(b => new
                {
                    b.Id, b.Name, b.Enabled, b.Status, Parameter = bp.TryGetValue(b.Id, out var x) ? x.Param : null,
                    SampleResponse = bp.TryGetValue(b.Id, out var y) ? Json.Node(y.Sample) : null,
                }),
                Policies = (await db.Policies.OrderBy(p => p.PolicyName).ToListAsync()).Select(p => new
                {
                    Id = p.PolicyId, Name = p.PolicyName, p.CurrentVersionId,
                    CurrentVersionNumber = pv.FirstOrDefault(v => v.Id == p.CurrentVersionId)?.VersionNumber,
                    BureauIds = p.CurrentVersionId.HasValue ? policyBureaus.GetValueOrDefault(p.CurrentVersionId.Value, new()) : new(),
                    VersionBureaus = pv.Where(v => v.PolicyId == p.PolicyId).ToDictionary(v => v.Id.ToString(), v => policyBureaus.GetValueOrDefault(v.Id, new())),
                    Versions = pv.Where(v => v.PolicyId == p.PolicyId).OrderByDescending(v => v.VersionNumber).Select(v => new { v.Id, v.VersionNumber }),
                }),
                Workflows = (await db.Workflows.OrderBy(w => w.WorkflowName).ToListAsync()).Select(w => new
                {
                    Id = w.WorkflowId, Name = w.WorkflowName, w.CurrentVersionId, w.Kind,
                    Versions = wv.Where(v => v.WorkflowId == w.WorkflowId).OrderByDescending(v => v.VersionNumber).Select(v => new { v.Id, v.VersionNumber }),
                }),
            };
        });

        // Campos que as regras podem ler. Os de bureau saem da versão publicada do bureau;
        // os de entrada (INPUT) são cadastrados aqui ("criar campos novos para receber").
        api.MapGet("/fields", async (FieldCatalog f, string? bureauIds, bool? all) =>
            await f.ListAsync(Ids(bureauIds), all ?? false));
        api.MapPost("/fields", async (FieldInput input, MozartDbContext db, CurrentUser u) =>
        {
            if (input.Source is not ("INPUT" or "CONTEXT")) throw new DomainException("Aqui só se cadastram campos de entrada ou de contexto; os de bureau vêm do bureau.");
            var path = input.Path.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(path, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$")) throw new DomainException("Caminho inválido (ex.: Customer.Income).");
            var param = input.Source == "INPUT" ? "input" : "context";
            var key = $"{param}.{path}";
            if (await db.FieldDefinitions.AnyAsync(x => x.FieldKey == key)) throw new DomainException("Esse campo já existe.", 409);
            var f = new FieldDefinition { FieldKey = key, Name = input.Name, Type = input.Type, JsonNameField = path, Description = input.Description, Source = input.Source, RuleParameterName = param };
            db.FieldDefinitions.Add(f);
            Audit.Log(db, u.Id, "FIELD", 0, "CREATED", input);
            await db.SaveChangesAsync();
            return Results2.Created(f.Id);
        });

        // ---------------------------------------------------------------- bureaus
        var bureaus = api.MapGroup("/bureaus");
        bureaus.MapGet("", (BureauService s, string? q) => s.ListAsync(q));
        bureaus.MapGet("/{id:int}", (BureauService s, int id) => s.GetAsync(id));
        bureaus.MapPost("", async (BureauService s, BureauIdentityInput input) => Results2.Created(await s.CreateAsync(input)));
        bureaus.MapPut("/{id:int}", async (BureauService s, int id, BureauIdentityInput input) => { await s.UpdateIdentityAsync(id, input); return Results2.Ok(); });
        bureaus.MapPut("/{id:int}/draft", (BureauService s, int id, BureauDraftInput input) => s.SaveDraftAsync(id, input));
        bureaus.MapDelete("/{id:int}/draft", async (BureauService s, int id) => { await s.DiscardDraftAsync(id); return Results2.Ok(); });
        bureaus.MapPost("/{id:int}/enabled", async (BureauService s, int id, BureauEnabledInput input) => { await s.SetEnabledAsync(id, input); return Results2.Ok(); });
        bureaus.MapPost("/{id:int}/submit", async (ApprovalService a, int id, SubmitInput input) => Results2.Created((await a.SubmitAsync("BUREAU", id, input)).Id));
        bureaus.MapPost("/{id:int}/rollback/{versionId:int}", async (ApprovalService a, int id, int versionId, RollbackInput input) => Results2.Created((await a.RollbackAsync("BUREAU", id, versionId, input)).Id));
        bureaus.MapPost("/suggest-fields", (JsonNode? sample) => BureauService.SuggestFields(sample));

        // ---------------------------------------------------------------- políticas
        var policies = api.MapGroup("/policies");
        policies.MapGet("", (PolicyService s, string? q, int? bureauId, string? situation) => s.ListAsync(q, bureauId, situation));
        policies.MapGet("/{id:int}", (PolicyService s, int id, int? versionId) => s.GetAsync(id, versionId));
        policies.MapPost("", async (PolicyService s, PolicyCreateInput input) => Results2.Created(await s.CreateAsync(input)));
        policies.MapPut("/{id:int}/draft", (PolicyService s, int id, PolicyDraftInput input) => s.SaveDraftAsync(id, input));
        policies.MapDelete("/{id:int}/draft", async (PolicyService s, int id) => { await s.DiscardDraftAsync(id); return Results2.Ok(); });
        policies.MapPost("/{id:int}/submit", async (ApprovalService a, int id, SubmitInput input) => Results2.Created((await a.SubmitAsync("POLICY", id, input)).Id));
        policies.MapPost("/{id:int}/rollback/{versionId:int}", async (ApprovalService a, int id, int versionId, RollbackInput input) => Results2.Created((await a.RollbackAsync("POLICY", id, versionId, input)).Id));
        policies.MapGet("/{id:int}/diff", (ApprovalService a, int id, int? from, int to) => a.Handler("POLICY").DiffAsync(from, to));
        policies.MapPost("/test", (PolicyService s, PolicyTestInput input) => s.TestAsync(input));
        policies.MapGet("/{id:int}/tests", (PolicyService s, int id) => s.TestCasesAsync(id));
        policies.MapPost("/{id:int}/tests", async (PolicyService s, int id, TestCaseInput input) => Results2.Created(await s.AddTestCaseAsync(id, input)));
        policies.MapDelete("/{id:int}/tests/{testId:int}", async (PolicyService s, int id, int testId) => { await s.DeleteTestCaseAsync(id, testId); return Results2.Ok(); });
        policies.MapPost("/{id:int}/tests/run/{versionId:int}", (PolicyService s, int id, int versionId) => s.RunTestCasesAsync(id, versionId));
        api.MapPost("/rules/compile", (PolicyService s, CompileInput input) => s.CompileAsync(input));

        // ---------------------------------------------------------------- workflows
        var workflows = api.MapGroup("/workflows");
        workflows.MapGet("", (WorkflowService s, string? q, string? kind) => s.ListAsync(q, kind));
        workflows.MapGet("/{id:int}", (WorkflowService s, int id, int? versionId) => s.GetAsync(id, versionId));
        workflows.MapPost("", async (WorkflowService s, WorkflowCreateInput input) => Results2.Created(await s.CreateAsync(input)));
        workflows.MapPut("/{id:int}/draft", (WorkflowService s, int id, WorkflowDraftInput input) => s.SaveDraftAsync(id, input));
        workflows.MapDelete("/{id:int}/draft", async (WorkflowService s, int id) => { await s.DiscardDraftAsync(id); return Results2.Ok(); });
        workflows.MapPost("/{id:int}/enabled", async (WorkflowService s, int id, WorkflowEnabledInput input) => { await s.SetEnabledAsync(id, input.Enabled); return Results2.Ok(); });
        workflows.MapPost("/{id:int}/validate/{versionId:int}", async (WorkflowService s, int versionId) =>
        {
            var r = await s.ValidateAsync(versionId);
            return new { r.Errors, r.Warnings, r.SyncSupport, r.MaxSyncLatencyMs, Definition = Json.Node(r.Definition) };
        });
        workflows.MapPost("/{id:int}/submit", async (ApprovalService a, int id, SubmitInput input) => Results2.Created((await a.SubmitAsync("WORKFLOW", id, input)).Id));
        workflows.MapPost("/{id:int}/rollback/{versionId:int}", async (ApprovalService a, int id, int versionId, RollbackInput input) => Results2.Created((await a.RollbackAsync("WORKFLOW", id, versionId, input)).Id));
        // valida expressões escritas no editor (condição de parada e rotas do redirecionamento)
        workflows.MapPost("/check-expression", async (WorkflowService s, CheckExpressionInput input) => await s.CheckExpressionAsync(input));
        workflows.MapPost("/{id:int}/simulate", (WorkflowRunner r, int id, SimulateInput input) => r.SimulateAsync(id, input));

        // ---------------------------------------------------------------- aprovações
        var crs = api.MapGroup("/change-requests");
        crs.MapGet("", (ApprovalService a, string? status) => a.ListAsync(status));
        crs.MapGet("/{id:int}", (ApprovalService a, int id) => a.DetailAsync(id));
        crs.MapPost("/{id:int}/review", async (ApprovalService a, int id, ReviewInput input) => { var cr = await a.ReviewAsync(id, input); return new { cr.Id, cr.Status }; });
        crs.MapPost("/{id:int}/cancel", async (ApprovalService a, int id) => { await a.CancelAsync(id); return Results2.Ok(); });
        api.MapGet("/change-requests/count", async (MozartDbContext db, CurrentUser u) =>
            new { Open = await db.ChangeRequests.CountAsync(c => c.Status == "OPEN" && c.RequestedBy != u.Id && !c.Reviews.Any(r => r.Reviewer == u.Id)) });

        // ---------------------------------------------------------------- parceiros
        var partners = api.MapGroup("/partners");
        partners.MapGet("", (AdminService s) => s.ListPartnersAsync());
        partners.MapGet("/{id:int}", (AdminService s, int id) => s.GetPartnerAsync(id));
        partners.MapPost("", async (AdminService s, PartnerInput i) => Results2.Created(await s.CreatePartnerAsync(i)));
        partners.MapPut("/{id:int}", async (AdminService s, int id, PartnerInput i) => { await s.UpdatePartnerAsync(id, i); return Results2.Ok(); });
        partners.MapPost("/{id:int}/clients", (AdminService s, int id, ApiClientInput i) => s.AddApiClientAsync(id, i));
        partners.MapPost("/{id:int}/clients/{cid:int}/revoke", async (AdminService s, int id, int cid) => { await s.RevokeApiClientAsync(id, cid); return Results2.Ok(); });
        partners.MapPost("/{id:int}/bindings", async (AdminService s, int id, BindingInput i) => Results2.Created(await s.AddBindingAsync(id, i)));
        partners.MapPut("/{id:int}/bindings/{bid:int}", async (AdminService s, int id, int bid, BindingInput i) => { await s.UpdateBindingAsync(id, bid, i); return Results2.Ok(); });
        partners.MapDelete("/{id:int}/bindings/{bid:int}", async (AdminService s, int id, int bid) => { await s.RemoveBindingAsync(id, bid); return Results2.Ok(); });
        partners.MapPost("/{id:int}/webhooks", async (AdminService s, int id, WebhookInput i) => Results2.Created(await s.AddWebhookAsync(id, i)));
        partners.MapPut("/{id:int}/webhooks/{hid:int}", async (AdminService s, int id, int hid, WebhookInput i) => { await s.UpdateWebhookAsync(id, hid, i); return Results2.Ok(); });
        partners.MapDelete("/{id:int}/webhooks/{hid:int}", async (AdminService s, int id, int hid) => { await s.RemoveWebhookAsync(id, hid); return Results2.Ok(); });

        // ---------------------------------------------------------------- usuários
        var users = api.MapGroup("/admin/users");
        users.MapGet("", (AdminService s) => s.ListUsersAsync());
        users.MapPost("", async (AdminService s, UserInput i) => Results2.Created(await s.CreateUserAsync(i)));
        users.MapPut("/{id:int}", async (AdminService s, int id, UserInput i) => { await s.UpdateUserAsync(id, i); return Results2.Ok(); });
        users.MapGet("/{id:int}/audit", (AdminService s, int id) => s.UserAuditAsync(id));

        // ---------------------------------------------------------------- auditoria
        api.MapGet("/audit", async (MozartDbContext db, string? entityType, int? entityId) =>
        {
            var users = await db.Users.ToDictionaryAsync(x => x.UserId, x => x.Name);
            var q = db.AuditLogs.AsQueryable();
            if (!string.IsNullOrEmpty(entityType)) q = q.Where(a => a.EntityType == entityType);
            if (entityId.HasValue) q = q.Where(a => a.EntityId == entityId);
            return (await q.OrderByDescending(a => a.OccurredAt).Take(200).ToListAsync())
                .Select(a => new { a.Id, a.OccurredAt, Actor = a.ActorId.HasValue ? users.GetValueOrDefault(a.ActorId.Value) : "sistema", a.EntityType, a.EntityId, a.VersionId, a.Action, Data = Json.Node(a.Data) });
        });
    }

    private static List<int> Ids(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var i) ? i : 0).Where(i => i > 0).ToList();
}

public static class Results2
{
    public static object Created(int id) => new { id };
    public static object Ok() => new { ok = true };
}
