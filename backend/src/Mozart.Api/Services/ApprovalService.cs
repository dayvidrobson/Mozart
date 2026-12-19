using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;

namespace Mozart.Api.Services;

public record DiffEntry(string Key, string Label, string Change, string? Before, string? After);

public record ImpactEntry(int WorkflowId, string WorkflowName, string Mode, string Effect);

// O que cada tipo versionado (política, workflow, bureau) precisa oferecer ao fluxo de aprovação
public interface IVersionedHandler
{
    string EntityType { get; }
    Task<string> EntityNameAsync(int entityId);
    Task<IVersionRow?> FindVersionAsync(int versionId);
    Task<IVersionRow?> InFlightAsync(int entityId);
    Task<int?> CurrentVersionIdAsync(int entityId);
    Task<List<string>> ValidateForSubmitAsync(int versionId);
    Task<JsonNode?> RunTestsAsync(int entityId, int versionId);
    Task OnPublishAsync(int entityId, IVersionRow version);
    Task<IVersionRow> CopyAsDraftAsync(int entityId, int fromVersionId, int userId, string note);
    Task<List<DiffEntry>> DiffAsync(int? baseVersionId, int versionId);
    Task<List<ImpactEntry>> ImpactAsync(int entityId, int versionId);
}

public record SubmitInput(string? Title, string? Justification);
public record ReviewInput(string Decision, string? Comment);
public record RollbackInput(string? Justification);

public class ApprovalService
{
    private readonly MozartDbContext _db;
    private readonly CurrentUser _user;
    private readonly Dictionary<string, IVersionedHandler> _handlers;

    public ApprovalService(MozartDbContext db, CurrentUser user, IEnumerable<IVersionedHandler> handlers)
    {
        _db = db; _user = user;
        _handlers = handlers.ToDictionary(h => h.EntityType);
    }

    public IVersionedHandler Handler(string entityType) =>
        _handlers.TryGetValue(entityType, out var h) ? h : throw new DomainException($"Tipo {entityType} não tem aprovação configurada.");

    private async Task<ApprovalPolicy> RulesFor(string entityType) =>
        await _db.ApprovalPolicies.FindAsync(entityType) ?? throw new DomainException($"Não há regra de aprovação para {entityType}.");

    // Envia o rascunho para aprovação
    public async Task<ChangeRequest> SubmitAsync(string entityType, int entityId, SubmitInput input)
    {
        var h = Handler(entityType);
        var version = await h.InFlightAsync(entityId) ?? throw new DomainException("Não há rascunho para enviar.");
        if (version.Status != VersionStatus.Draft) throw new DomainException("Esta versão já foi enviada para aprovação.", 409);

        var errors = await h.ValidateForSubmitAsync(version.Id);
        if (errors.Count > 0) throw new DomainException("Corrija antes de enviar: " + string.Join(" · ", errors));

        var rules = await RulesFor(entityType);
        var tests = await h.RunTestsAsync(entityId, version.Id);
        if (rules.RequirePassingTests && tests?["failed"]?.GetValue<int>() > 0)
            throw new DomainException($"{tests["failed"]} teste(s) falharam. Ajuste a versão ou os testes antes de enviar.");

        var name = await h.EntityNameAsync(entityId);
        // pedido devolvido para ajuste: reabre o mesmo pedido
        var cr = await _db.ChangeRequests.Include(c => c.Items).Include(c => c.Reviews)
            .Where(c => c.Status == "CHANGES_REQUESTED" && c.Items.Any(i => i.EntityType == entityType && i.VersionId == version.Id))
            .FirstOrDefaultAsync();
        if (cr != null)
        {
            _db.ChangeRequestReviews.RemoveRange(cr.Reviews);
            cr.Status = "OPEN";
            cr.TestReport = tests?.ToJsonString();
            if (!string.IsNullOrWhiteSpace(input.Justification)) cr.Justification = input.Justification!;
        }
        else
        {
            cr = new ChangeRequest
            {
                Title = string.IsNullOrWhiteSpace(input.Title) ? $"{name} v{version.VersionNumber}" : input.Title!,
                Justification = string.IsNullOrWhiteSpace(input.Justification) ? (version.ChangeNote ?? "Sem justificativa") : input.Justification!,
                Kind = "CHANGE", RequestedBy = _user.Id, RequestedAt = DateTime.UtcNow,
                RequiredApprovals = rules.MinApprovals, TestReport = tests?.ToJsonString(),
            };
            cr.Items.Add(new ChangeRequestItem { EntityType = entityType, EntityId = entityId, VersionId = version.Id });
            _db.ChangeRequests.Add(cr);
        }

        version.Status = VersionStatus.PendingApproval;
        version.SubmittedAt = DateTime.UtcNow;
        version.UpdatedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(input.Justification) && string.IsNullOrWhiteSpace(version.ChangeNote))
            version.ChangeNote = input.Justification; // ainda em DRAFT no banco: pode mudar o conteúdo
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, entityType, entityId, "SUBMITTED", new { changeRequestId = cr.Id }, version.Id);
        await _db.SaveChangesAsync();
        return cr;
    }

    // "Voltar para esta": nova versão com o conteúdo da escolhida, por um pedido ROLLBACK
    public async Task<ChangeRequest> RollbackAsync(string entityType, int entityId, int targetVersionId, RollbackInput input)
    {
        var h = Handler(entityType);
        var target = await h.FindVersionAsync(targetVersionId) ?? throw new DomainException("Versão não encontrada.", 404);
        var current = await h.CurrentVersionIdAsync(entityId);
        if (current == targetVersionId) throw new DomainException("Esta já é a versão em produção.");
        if (target.Status is not (VersionStatus.Published or VersionStatus.Retired))
            throw new DomainException("Só dá para voltar para uma versão que já esteve em produção.");
        var inflight = await h.InFlightAsync(entityId);
        if (inflight != null)
            throw new DomainException($"Já existe a v{inflight.VersionNumber} em {StatusLabel(inflight.Status)}. Descarte o rascunho ou conclua o pedido antes de voltar uma versão.", 409);

        var justification = string.IsNullOrWhiteSpace(input.Justification) ? $"Voltar para a v{target.VersionNumber}" : input.Justification!;
        var copy = await h.CopyAsDraftAsync(entityId, targetVersionId, _user.Id, justification);
        var rules = await RulesFor(entityType);
        var name = await h.EntityNameAsync(entityId);

        var reverted = await _db.ChangeRequestItems
            .Where(i => i.EntityType == entityType && i.EntityId == entityId && i.VersionId == current)
            .Select(i => (int?)i.ChangeRequestId).FirstOrDefaultAsync();

        var cr = new ChangeRequest
        {
            Title = $"{name}: voltar para a v{target.VersionNumber} (nova v{copy.VersionNumber})",
            Justification = justification, Kind = "ROLLBACK", RevertsChangeRequestId = reverted,
            RequestedBy = _user.Id, RequestedAt = DateTime.UtcNow, RequiredApprovals = rules.RollbackMinApprovals,
            TestReport = (await h.RunTestsAsync(entityId, copy.Id))?.ToJsonString(),
        };
        cr.Items.Add(new ChangeRequestItem { EntityType = entityType, EntityId = entityId, VersionId = copy.Id });
        _db.ChangeRequests.Add(cr);
        copy.Status = VersionStatus.PendingApproval;
        copy.SubmittedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, entityType, entityId, "ROLLBACK_REQUESTED", new { changeRequestId = cr.Id, target = target.VersionNumber }, copy.Id);
        await _db.SaveChangesAsync();

        if (cr.RequiredApprovals == 0) await PublishAsync(cr); // rollback imediato, só auditado
        return cr;
    }

    public async Task<ChangeRequest> ReviewAsync(int changeRequestId, ReviewInput input)
    {
        var cr = await Load(changeRequestId);
        if (cr.Status != "OPEN") throw new DomainException($"O pedido está {CrStatusLabel(cr.Status)}.", 409);
        if (cr.RequestedBy == _user.Id) throw new DomainException("Quem enviou o pedido não pode revisá-lo.", 403);
        var entityType = cr.Items.First().EntityType;
        var rules = await RulesFor(entityType);
        var isApprover = await _db.UserRoles.AnyAsync(r => r.UserId == _user.Id && (r.RoleId == rules.ApproverRoleId || r.Role!.Code == "ADMIN"));
        if (!isApprover) throw new DomainException("Você não tem o papel de aprovador para este tipo de pedido.", 403);
        if (cr.Reviews.Any(r => r.Reviewer == _user.Id)) throw new DomainException("Você já revisou este pedido.", 409);

        var decision = input.Decision.ToUpperInvariant();
        if (decision is not ("APPROVE" or "REJECT" or "REQUEST_CHANGES")) throw new DomainException("Decisão inválida.");
        if (decision != "APPROVE" && string.IsNullOrWhiteSpace(input.Comment)) throw new DomainException("Escreva um comentário para rejeitar ou pedir ajustes.");

        cr.Reviews.Add(new ChangeRequestReview
        {
            RequestedBy = cr.RequestedBy, Reviewer = _user.Id, Decision = decision,
            Comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment, DecidedAt = DateTime.UtcNow
        });

        foreach (var item in cr.Items)
        {
            var v = await Handler(item.EntityType).FindVersionAsync(item.VersionId!.Value);
            if (v == null) continue;
            if (decision == "REJECT") { v.Status = VersionStatus.Rejected; v.UpdatedAt = DateTime.UtcNow; }
            if (decision == "REQUEST_CHANGES") { v.Status = VersionStatus.Draft; v.SubmittedAt = null; v.UpdatedAt = DateTime.UtcNow; }
        }
        if (decision == "REJECT") cr.Status = "REJECTED";
        if (decision == "REQUEST_CHANGES") cr.Status = "CHANGES_REQUESTED";
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, "CHANGE_REQUEST", cr.Id, "REVIEW_" + decision, new { input.Comment });
        await _db.SaveChangesAsync();

        if (decision == "APPROVE" && cr.Reviews.Count(r => r.Decision == "APPROVE") >= cr.RequiredApprovals)
            await PublishAsync(cr);
        return cr;
    }

    public async Task CancelAsync(int changeRequestId)
    {
        var cr = await Load(changeRequestId);
        if (cr.RequestedBy != _user.Id) throw new DomainException("Só quem enviou pode cancelar o pedido.", 403);
        if (cr.Status is not ("OPEN" or "CHANGES_REQUESTED")) throw new DomainException("Este pedido não pode mais ser cancelado.", 409);
        foreach (var item in cr.Items)
        {
            var v = await Handler(item.EntityType).FindVersionAsync(item.VersionId!.Value);
            if (v != null && v.Status == VersionStatus.PendingApproval) { v.Status = VersionStatus.Draft; v.SubmittedAt = null; }
        }
        cr.Status = "CANCELLED";
        // libera a versão para um novo pedido (UX_ChangeRequestItems_Version)
        foreach (var item in cr.Items) item.VersionId = null;
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, "CHANGE_REQUEST", cr.Id, "CANCELLED");
        await _db.SaveChangesAsync();
    }

    // Publica: a nova versão vira a atual e a anterior é aposentada. Para política,
    // isso já vale em todos os workflows que seguem a versão atual.
    private async Task PublishAsync(ChangeRequest cr)
    {
        foreach (var item in cr.Items)
        {
            var h = Handler(item.EntityType);
            var v = await h.FindVersionAsync(item.VersionId!.Value) ?? throw new DomainException("Versão do pedido não encontrada.");
            var currentId = await h.CurrentVersionIdAsync(item.EntityId);
            if (currentId.HasValue && currentId != v.Id)
            {
                var old = await h.FindVersionAsync(currentId.Value);
                if (old != null) { old.Status = VersionStatus.Retired; old.RetiredAt = DateTime.UtcNow; }
            }
            v.Status = VersionStatus.Published;
            v.PublishedAt = DateTime.UtcNow;
            v.PublishedBy = cr.Reviews.LastOrDefault(r => r.Decision == "APPROVE")?.Reviewer ?? cr.RequestedBy;
            await _db.SaveChangesAsync();
            await h.OnPublishAsync(item.EntityId, v);
            Audit.Log(_db, v.PublishedBy, item.EntityType, item.EntityId, "PUBLISHED", new { changeRequestId = cr.Id, version = v.VersionNumber }, v.Id);
        }
        cr.Status = "PUBLISHED";
        cr.PublishedAt = DateTime.UtcNow;
        cr.PublishedBy = cr.Reviews.LastOrDefault(r => r.Decision == "APPROVE")?.Reviewer ?? cr.RequestedBy;
        await _db.SaveChangesAsync();
    }

    private async Task<ChangeRequest> Load(int id) =>
        await _db.ChangeRequests.Include(c => c.Items).Include(c => c.Reviews).FirstOrDefaultAsync(c => c.Id == id)
        ?? throw new DomainException("Pedido não encontrado.", 404);

    // ------------------------------------------------------------ leitura para a tela
    public async Task<List<object>> ListAsync(string? status)
    {
        var q = _db.ChangeRequests.Include(c => c.Items).Include(c => c.Reviews).AsQueryable();
        q = status switch
        {
            "open" or null or "" => q.Where(c => c.Status == "OPEN" || c.Status == "CHANGES_REQUESTED"),
            "closed" => q.Where(c => c.Status != "OPEN" && c.Status != "CHANGES_REQUESTED"),
            _ => q
        };
        var list = await q.OrderByDescending(c => c.RequestedAt).Take(200).ToListAsync();
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var result = new List<object>();
        foreach (var c in list)
        {
            var item = c.Items.FirstOrDefault();
            var h = item == null ? null : Handler(item.EntityType);
            var v = item?.VersionId is int vid && h != null ? await h.FindVersionAsync(vid) : null;
            result.Add(new
            {
                c.Id, c.Title, c.Kind, c.Status, StatusLabel = CrStatusLabel(c.Status),
                EntityType = item?.EntityType, EntityTypeLabel = EntityLabel(item?.EntityType), EntityId = item?.EntityId,
                EntityName = item == null || h == null ? null : await h.EntityNameAsync(item.EntityId),
                VersionNumber = v?.VersionNumber,
                RequestedBy = users.GetValueOrDefault(c.RequestedBy), RequestedById = c.RequestedBy, c.RequestedAt,
                Approvals = c.Reviews.Count(r => r.Decision == "APPROVE"), c.RequiredApprovals,
                CanReview = c.Status == "OPEN" && c.RequestedBy != _user.Id && c.Reviews.All(r => r.Reviewer != _user.Id),
            });
        }
        return result;
    }

    public async Task<object> DetailAsync(int id)
    {
        var c = await Load(id);
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var items = new List<object>();
        var impact = new List<ImpactEntry>();
        foreach (var i in c.Items)
        {
            var h = Handler(i.EntityType);
            var v = i.VersionId is int vid ? await h.FindVersionAsync(vid) : null;
            var baseId = v?.BasedOnVersionId;
            // diff contra a versão em produção quando o pedido foi aberto (ou a base da cópia)
            var current = await h.CurrentVersionIdAsync(i.EntityId);
            var compareWith = c.Status == "PUBLISHED" ? baseId : (current ?? baseId);
            if (c.Kind == "ROLLBACK" && c.Status != "PUBLISHED") compareWith = current;
            var baseVersion = compareWith is int b ? await h.FindVersionAsync(b) : null;
            items.Add(new
            {
                i.EntityType, EntityTypeLabel = EntityLabel(i.EntityType), i.EntityId, EntityName = await h.EntityNameAsync(i.EntityId),
                i.VersionId, VersionNumber = v?.VersionNumber, VersionStatus = v?.Status, ChangeNote = v?.ChangeNote,
                BaseVersionNumber = baseVersion?.VersionNumber,
                Diff = v == null ? new List<DiffEntry>() : await h.DiffAsync(compareWith, v.Id),
            });
            if (v != null) impact.AddRange(await h.ImpactAsync(i.EntityId, v.Id));
        }
        var entityType = c.Items.FirstOrDefault()?.EntityType;
        var rules = entityType == null ? null : await _db.ApprovalPolicies.FindAsync(entityType);
        var isApprover = rules != null && await _db.UserRoles.AnyAsync(r => r.UserId == _user.Id && (r.RoleId == rules.ApproverRoleId || r.Role!.Code == "ADMIN"));
        string? cannot = c.Status != "OPEN" ? $"O pedido está {CrStatusLabel(c.Status)}."
            : c.RequestedBy == _user.Id ? "Você enviou este pedido: outra pessoa precisa aprovar."
            : c.Reviews.Any(r => r.Reviewer == _user.Id) ? "Você já revisou este pedido."
            : !isApprover ? "Você não tem o papel de aprovador para este tipo de pedido." : null;

        return new
        {
            c.Id, c.Title, c.Justification, c.Kind, c.Status, StatusLabel = CrStatusLabel(c.Status),
            RequestedBy = users.GetValueOrDefault(c.RequestedBy), RequestedById = c.RequestedBy, c.RequestedAt,
            c.RequiredApprovals, Approvals = c.Reviews.Count(r => r.Decision == "APPROVE"),
            ApproverRole = rules == null ? null : (await _db.Roles.FindAsync(rules.ApproverRoleId))?.Name,
            TestReport = Json.Node(c.TestReport),
            PublishedAt = c.PublishedAt, PublishedBy = c.PublishedBy.HasValue ? users.GetValueOrDefault(c.PublishedBy.Value) : null,
            Items = items, Impact = impact,
            Reviews = c.Reviews.OrderBy(r => r.DecidedAt).Select(r => new { Reviewer = users.GetValueOrDefault(r.Reviewer), r.Decision, r.Comment, r.DecidedAt }),
            CanReview = cannot == null, CannotReviewReason = cannot, CanCancel = c.RequestedBy == _user.Id && c.Status is "OPEN" or "CHANGES_REQUESTED",
            Timeline = (await Timeline(c)).Select(a => new { a.OccurredAt, Action = ActionLabel(a.Action), Actor = a.ActorId.HasValue ? users.GetValueOrDefault(a.ActorId.Value) : "sistema" }),
        };
    }

    private async Task<List<AuditLog>> Timeline(ChangeRequest c)
    {
        var item = c.Items.FirstOrDefault();
        var vid = item?.VersionId;
        var type = item?.EntityType;
        var logs = await _db.AuditLogs
            .Where(a => (a.EntityType == "CHANGE_REQUEST" && a.EntityId == c.Id) || (vid != null && a.EntityType == type && a.VersionId == vid))
            .OrderBy(a => a.OccurredAt).ToListAsync();
        return logs;
    }

    public static string StatusLabel(string s) => s switch
    {
        VersionStatus.Draft => "Rascunho", VersionStatus.PendingApproval => "Em aprovação", VersionStatus.Approved => "Aprovada",
        VersionStatus.Published => "Publicada", VersionStatus.Rejected => "Rejeitada", VersionStatus.Retired => "Aposentada", _ => s
    };

    public static string CrStatusLabel(string s) => s switch
    {
        "OPEN" => "aguardando aprovação", "CHANGES_REQUESTED" => "com ajustes pedidos", "APPROVED" => "aprovado",
        "REJECTED" => "rejeitado", "CANCELLED" => "cancelado", "PUBLISHED" => "publicado", _ => s
    };

    public static string EntityLabel(string? t) => t switch
    {
        "POLICY" => "Política", "WORKFLOW" => "Workflow", "BUREAU" => "Bureau", _ => t ?? ""
    };

    private static string ActionLabel(string a) => a switch
    {
        "SUBMITTED" => "enviado para aprovação", "ROLLBACK_REQUESTED" => "pedido de volta de versão",
        "REVIEW_APPROVE" => "aprovado", "REVIEW_REJECT" => "rejeitado", "REVIEW_REQUEST_CHANGES" => "ajustes pedidos",
        "PUBLISHED" => "publicado", "CANCELLED" => "cancelado", "DRAFT_SAVED" => "rascunho salvo", "CREATED" => "criado", _ => a.ToLowerInvariant()
    };
}
