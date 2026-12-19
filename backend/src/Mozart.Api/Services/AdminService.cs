using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;

namespace Mozart.Api.Services;

public record PartnerInput(string Code, string Name, string? Document, string Status, int DefaultPriorityTierId);
public record ApiClientInput(string? CognitoClientId, string? Description);
public record BindingInput(string? Product, string? Channel, int WorkflowId, int Precedence, string ExecutionMode, int? SyncTimeoutMs, string OnSyncTimeout, bool NotifyWebhookOnSync);
public record WebhookInput(string Url, string[] EventTypes, string AuthType, string? SecretRef, int TimeoutMs, int MaxRetries, bool Enabled);
public record UserInput(string Name, string Email, string Status, int[] RoleIds);

// Gestão de parceiros (quem integra, com quais credenciais, em qual workflow) e de usuários.
// Não passa pela aprovação de 4 olhos: muda na hora e fica na auditoria.
// Só o Administrador altera; os outros papéis veem.
public class AdminService
{
    private readonly MozartDbContext _db;
    private readonly CurrentUser _user;
    public AdminService(MozartDbContext db, CurrentUser user) { _db = db; _user = user; }

    public static readonly string[] PartnerStatuses = { "ACTIVE", "SUSPENDED", "INACTIVE" };
    public static readonly string[] UserStatuses = { "INVITED", "ACTIVE", "DISABLED" };
    public static readonly string[] WebhookEvents = { "DECISION", "MANUAL_ANALYSIS", "REVERSAL", "ERROR" };
    public static readonly string[] WebhookAuth = { "NONE", "HMAC", "API_KEY", "OAUTH2" };

    public static string PartnerStatusLabel(string s) => s switch { "ACTIVE" => "Ativo", "SUSPENDED" => "Suspenso", "INACTIVE" => "Inativo", _ => s };
    public static string UserStatusLabel(string s) => s switch { "INVITED" => "Convidado", "ACTIVE" => "Ativo", "DISABLED" => "Desativado", _ => s };

    private bool IsAdmin => _user.Roles.Contains("ADMIN");
    private void RequireAdmin()
    {
        if (!IsAdmin) throw new DomainException("Só o Administrador pode alterar parceiros e usuários.", 403);
    }

    // ------------------------------------------------------------------ parceiros
    public async Task<object> ListPartnersAsync()
    {
        var partners = await _db.Partners.OrderBy(p => p.Name).ToListAsync();
        var tiers = await _db.PriorityTiers.ToDictionaryAsync(t => t.PriorityTierId, t => t.Name);
        var clients = await _db.PartnerApiClients.Where(c => c.Enabled && c.RevokedAt == null).ToListAsync();
        var bindings = await (from b in _db.WorkflowBindings join w in _db.Workflows on b.WorkflowId equals w.WorkflowId
                              where b.Status == VersionStatus.Published select new { b.PartnerId, w.WorkflowName, b.ExecutionMode }).ToListAsync();
        var hooks = await _db.PartnerWebhooks.Where(h => h.Enabled).Select(h => h.PartnerId).ToListAsync();
        return new
        {
            CanEdit = IsAdmin,
            Items = partners.Select(p => new
            {
                Id = p.PartnerId, p.Code, p.Name, p.Document, p.Status, StatusLabel = PartnerStatusLabel(p.Status),
                PriorityTier = tiers.GetValueOrDefault(p.DefaultPriorityTierId),
                ClientIds = clients.Where(c => c.PartnerId == p.PartnerId).Select(c => c.CognitoClientId),
                Workflows = bindings.Where(b => b.PartnerId == p.PartnerId).Select(b => b.WorkflowName).Distinct(),
                Sync = bindings.Any(b => b.PartnerId == p.PartnerId && b.ExecutionMode != "ASYNC"),
                Webhooks = hooks.Count(h => h == p.PartnerId),
            }),
        };
    }

    public async Task<object> GetPartnerAsync(int id)
    {
        var p = await _db.Partners.FindAsync(id) ?? throw new DomainException("Parceiro não encontrado.", 404);
        var users = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var wfNames = await _db.Workflows.ToDictionaryAsync(w => w.WorkflowId, w => w.WorkflowName);
        var bureauNames = await _db.Bureaus.ToDictionaryAsync(b => b.Id, b => b.Name);
        var pbv = p.CurrentBureauVersionId is int cv ? await _db.PartnerBureauVersions.FindAsync(cv) : null;
        var contracts = pbv == null ? new() : await _db.BureausAssociatedInPartners.Where(a => a.PartnerBureauVersionId == pbv.Id).ToListAsync();
        var audit = await _db.AuditLogs.Where(a => a.EntityType == "PARTNER" && a.EntityId == id).OrderByDescending(a => a.OccurredAt).Take(30).ToListAsync();
        return new
        {
            CanEdit = IsAdmin,
            Id = p.PartnerId, p.Code, p.Name, p.Document, p.Status, StatusLabel = PartnerStatusLabel(p.Status), p.DefaultPriorityTierId,
            p.CreatedAt, CreatedBy = users.GetValueOrDefault(p.CreatedBy),
            ApiClients = (await _db.PartnerApiClients.Where(c => c.PartnerId == id).OrderByDescending(c => c.Enabled).ThenBy(c => c.CreatedAt).ToListAsync())
                .Select(c => new { c.Id, c.CognitoClientId, c.Description, Active = c.Enabled && c.RevokedAt == null, c.CreatedAt, CreatedBy = users.GetValueOrDefault(c.CreatedBy), c.RevokedAt }),
            Bindings = (await _db.WorkflowBindings.Where(b => b.PartnerId == id && b.Status != VersionStatus.Retired).OrderBy(b => b.Precedence).ToListAsync())
                .Select(b => new
                {
                    b.Id, b.Product, b.Channel, b.WorkflowId, WorkflowName = wfNames.GetValueOrDefault(b.WorkflowId), b.Precedence, b.ExecutionMode,
                    b.SyncTimeoutMs, b.OnSyncTimeout, b.NotifyWebhookOnSync, b.ValidFrom,
                }),
            Webhooks = await _db.PartnerWebhooks.Where(h => h.PartnerId == id).OrderBy(h => h.Id).ToListAsync(),
            BureauContract = new
            {
                VersionNumber = pbv?.VersionNumber, PublishedAt = pbv?.PublishedAt,
                Items = contracts.Select(c => new
                {
                    c.BureauId, Bureau = bureauNames.GetValueOrDefault(c.BureauId), c.Enabled, c.ContractMode,
                    ContractModeLabel = c.ContractMode == "PLATFORM" ? "Contrato da plataforma" : "Contrato próprio do parceiro",
                    c.CredentialRef, c.MonthlyCallLimit, c.MonthlyBudget, c.OnLimit, c.TimeStampTimeout, c.TimeStampCache,
                }),
            },
            Audit = audit.Select(a => new { a.OccurredAt, Actor = a.ActorId.HasValue ? users.GetValueOrDefault(a.ActorId.Value) : "sistema", Action = AuditLabel(a.Action), a.Data }),
        };
    }

    private static string AuditLabel(string a) => a switch
    {
        "CREATED" => "criou o parceiro", "UPDATED" => "alterou os dados", "CLIENT_ADDED" => "criou um client ID", "CLIENT_REVOKED" => "revogou um client ID",
        "BINDING_ADDED" => "vinculou um workflow", "BINDING_UPDATED" => "alterou um vínculo de workflow", "BINDING_REMOVED" => "removeu um vínculo de workflow",
        "WEBHOOK_ADDED" => "cadastrou um webhook", "WEBHOOK_UPDATED" => "alterou um webhook", "WEBHOOK_REMOVED" => "removeu um webhook",
        "ROLES_CHANGED" => "alterou os papéis", "STATUS_CHANGED" => "alterou a situação", "INVITED" => "convidou", _ => a.ToLowerInvariant(),
    };

    private async Task ValidatePartner(PartnerInput i, int? id)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) throw new DomainException("Informe o nome do parceiro.");
        if (!Regex.IsMatch(i.Code ?? "", "^[A-Z][A-Z0-9_]{1,29}$")) throw new DomainException("Código inválido: use letras maiúsculas, números e _ (ex.: PME).");
        if (!PartnerStatuses.Contains(i.Status)) throw new DomainException("Situação inválida.");
        var doc = Regex.Replace(i.Document ?? "", @"\D", "");
        if (doc.Length > 0 && doc.Length != 14) throw new DomainException("CNPJ deve ter 14 dígitos.");
        if (!await _db.PriorityTiers.AnyAsync(t => t.PriorityTierId == i.DefaultPriorityTierId)) throw new DomainException("Escolha a faixa de prioridade.");
        if (await _db.Partners.AnyAsync(p => p.Code == i.Code && p.PartnerId != id)) throw new DomainException("Já existe um parceiro com esse código.", 409);
        if (doc.Length > 0 && await _db.Partners.AnyAsync(p => p.Document == doc && p.PartnerId != id)) throw new DomainException("Já existe um parceiro com esse CNPJ.", 409);
    }

    public async Task<int> CreatePartnerAsync(PartnerInput i)
    {
        RequireAdmin();
        await ValidatePartner(i, null);
        var p = new Partner
        {
            Code = i.Code, Name = i.Name.Trim(), Document = NullIfEmpty(Regex.Replace(i.Document ?? "", @"\D", "")), Status = i.Status,
            DefaultPriorityTierId = i.DefaultPriorityTierId, CreatedBy = _user.Id,
        };
        _db.Partners.Add(p);
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, "PARTNER", p.PartnerId, "CREATED", i);
        await _db.SaveChangesAsync();
        return p.PartnerId;
    }

    public async Task UpdatePartnerAsync(int id, PartnerInput i)
    {
        RequireAdmin();
        var p = await _db.Partners.FindAsync(id) ?? throw new DomainException("Parceiro não encontrado.", 404);
        await ValidatePartner(i, id);
        var before = new { p.Code, p.Name, p.Document, p.Status, p.DefaultPriorityTierId };
        p.Code = i.Code; p.Name = i.Name.Trim(); p.Document = NullIfEmpty(Regex.Replace(i.Document ?? "", @"\D", ""));
        p.Status = i.Status; p.DefaultPriorityTierId = i.DefaultPriorityTierId; p.UpdatedAt = DateTime.UtcNow;
        Audit.Log(_db, _user.Id, "PARTNER", id, before.Status != i.Status ? "STATUS_CHANGED" : "UPDATED", new { before, after = i });
        await _db.SaveChangesAsync();
    }

    public async Task<object> AddApiClientAsync(int partnerId, ApiClientInput i)
    {
        RequireAdmin();
        var p = await _db.Partners.FindAsync(partnerId) ?? throw new DomainException("Parceiro não encontrado.", 404);
        // em produção o client é criado no Cognito (app client M2M) e o id volta de lá
        var clientId = string.IsNullOrWhiteSpace(i.CognitoClientId)
            ? $"cli-{p.Code.ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..8]}"
            : i.CognitoClientId.Trim();
        if (await _db.PartnerApiClients.AnyAsync(c => c.CognitoClientId == clientId)) throw new DomainException("Esse client ID já existe.", 409);
        var c = new PartnerApiClient { PartnerId = partnerId, CognitoClientId = clientId, Description = i.Description, CreatedBy = _user.Id };
        _db.PartnerApiClients.Add(c);
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "CLIENT_ADDED", new { clientId, i.Description });
        await _db.SaveChangesAsync();
        return new { c.Id, c.CognitoClientId };
    }

    public async Task RevokeApiClientAsync(int partnerId, int clientId)
    {
        RequireAdmin();
        var c = await _db.PartnerApiClients.FirstOrDefaultAsync(x => x.Id == clientId && x.PartnerId == partnerId) ?? throw new DomainException("Client ID não encontrado.", 404);
        c.Enabled = false; c.RevokedAt = DateTime.UtcNow;
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "CLIENT_REVOKED", new { c.CognitoClientId });
        await _db.SaveChangesAsync();
    }

    private async Task ValidateBinding(int partnerId, BindingInput i, int? id)
    {
        if (!await _db.Workflows.AnyAsync(w => w.WorkflowId == i.WorkflowId)) throw new DomainException("Escolha o workflow.");
        if (i.ExecutionMode is not ("SYNC" or "ASYNC" or "BOTH")) throw new DomainException("Modo de execução inválido.");
        if (i.ExecutionMode != "ASYNC")
        {
            if (i.SyncTimeoutMs is null or < 100 or > 60000) throw new DomainException("Informe o tempo máximo de espera do síncrono (100 a 60000 ms).");
            var wf = await _db.Workflows.FindAsync(i.WorkflowId);
            var cur = wf?.CurrentVersionId is int v ? await _db.WorkflowVersions.FindAsync(v) : null;
            if (cur?.SyncSupport == "NONE") throw new DomainException($"O workflow {wf!.WorkflowName} não pode rodar síncrono (tem passos assíncronos).");
        }
        if (i.OnSyncTimeout is not ("RETURN_PENDING" or "FAIL")) throw new DomainException("Escolha o que fazer quando o síncrono passar do tempo.");
        var product = NullIfEmpty(i.Product?.Trim()); var channel = NullIfEmpty(i.Channel?.Trim());
        var clash = await _db.WorkflowBindings.AnyAsync(b => b.PartnerId == partnerId && b.Id != id && b.Status == VersionStatus.Published
            && b.Product == product && b.Channel == channel && b.Precedence == i.Precedence);
        if (clash) throw new DomainException("Já existe um vínculo para esse produto/canal com a mesma precedência.", 409);
    }

    public async Task<int> AddBindingAsync(int partnerId, BindingInput i)
    {
        RequireAdmin();
        if (!await _db.Partners.AnyAsync(p => p.PartnerId == partnerId)) throw new DomainException("Parceiro não encontrado.", 404);
        await ValidateBinding(partnerId, i, null);
        var b = new WorkflowBinding
        {
            PartnerId = partnerId, Product = NullIfEmpty(i.Product?.Trim()), Channel = NullIfEmpty(i.Channel?.Trim()), WorkflowId = i.WorkflowId,
            Precedence = i.Precedence, ExecutionMode = i.ExecutionMode, SyncTimeoutMs = i.ExecutionMode == "ASYNC" ? null : i.SyncTimeoutMs,
            OnSyncTimeout = i.OnSyncTimeout, NotifyWebhookOnSync = i.NotifyWebhookOnSync, ValidFrom = DateTime.UtcNow,
            Status = VersionStatus.Published, CreatedBy = _user.Id,
        };
        _db.WorkflowBindings.Add(b);
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "BINDING_ADDED", i);
        await _db.SaveChangesAsync();
        return b.Id;
    }

    public async Task UpdateBindingAsync(int partnerId, int bindingId, BindingInput i)
    {
        RequireAdmin();
        var b = await _db.WorkflowBindings.FirstOrDefaultAsync(x => x.Id == bindingId && x.PartnerId == partnerId) ?? throw new DomainException("Vínculo não encontrado.", 404);
        await ValidateBinding(partnerId, i, bindingId);
        b.Product = NullIfEmpty(i.Product?.Trim()); b.Channel = NullIfEmpty(i.Channel?.Trim()); b.WorkflowId = i.WorkflowId; b.Precedence = i.Precedence;
        b.ExecutionMode = i.ExecutionMode; b.SyncTimeoutMs = i.ExecutionMode == "ASYNC" ? null : i.SyncTimeoutMs; b.OnSyncTimeout = i.OnSyncTimeout;
        b.NotifyWebhookOnSync = i.NotifyWebhookOnSync;
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "BINDING_UPDATED", i);
        await _db.SaveChangesAsync();
    }

    public async Task RemoveBindingAsync(int partnerId, int bindingId)
    {
        RequireAdmin();
        var b = await _db.WorkflowBindings.FirstOrDefaultAsync(x => x.Id == bindingId && x.PartnerId == partnerId) ?? throw new DomainException("Vínculo não encontrado.", 404);
        // não apaga: encerra a vigência (as transações antigas apontam para ele)
        b.Status = VersionStatus.Retired; b.ValidTo = DateTime.UtcNow;
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "BINDING_REMOVED", new { b.Product, b.Channel, b.WorkflowId });
        await _db.SaveChangesAsync();
    }

    private static void ValidateWebhook(WebhookInput i)
    {
        if (!Uri.TryCreate(i.Url, UriKind.Absolute, out var u) || u.Scheme != "https") throw new DomainException("A URL do webhook precisa começar com https://.");
        if (!WebhookAuth.Contains(i.AuthType)) throw new DomainException("Tipo de autenticação inválido.");
        if (i.AuthType != "NONE" && string.IsNullOrWhiteSpace(i.SecretRef)) throw new DomainException("Informe a referência do segredo (ARN no Secrets Manager), não o segredo em si.");
        if (i.EventTypes.Length == 0 || i.EventTypes.Any(e => !WebhookEvents.Contains(e))) throw new DomainException("Escolha ao menos um evento.");
        if (i.TimeoutMs is < 500 or > 30000) throw new DomainException("Timeout entre 500 e 30000 ms.");
        if (i.MaxRetries is < 0 or > 20) throw new DomainException("Tentativas entre 0 e 20.");
    }

    public async Task<int> AddWebhookAsync(int partnerId, WebhookInput i)
    {
        RequireAdmin();
        if (!await _db.Partners.AnyAsync(p => p.PartnerId == partnerId)) throw new DomainException("Parceiro não encontrado.", 404);
        ValidateWebhook(i);
        var h = new PartnerWebhook
        {
            PartnerId = partnerId, Url = i.Url.Trim(), EventTypes = i.EventTypes, AuthType = i.AuthType,
            SecretRef = i.AuthType == "NONE" ? null : i.SecretRef!.Trim(), TimeoutMs = i.TimeoutMs, MaxRetries = i.MaxRetries, Enabled = i.Enabled,
        };
        _db.PartnerWebhooks.Add(h);
        await _db.SaveChangesAsync();
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "WEBHOOK_ADDED", new { i.Url, i.EventTypes, i.AuthType });
        await _db.SaveChangesAsync();
        return h.Id;
    }

    public async Task UpdateWebhookAsync(int partnerId, int hookId, WebhookInput i)
    {
        RequireAdmin();
        var h = await _db.PartnerWebhooks.FirstOrDefaultAsync(x => x.Id == hookId && x.PartnerId == partnerId) ?? throw new DomainException("Webhook não encontrado.", 404);
        ValidateWebhook(i);
        h.Url = i.Url.Trim(); h.EventTypes = i.EventTypes; h.AuthType = i.AuthType; h.SecretRef = i.AuthType == "NONE" ? null : i.SecretRef!.Trim();
        h.TimeoutMs = i.TimeoutMs; h.MaxRetries = i.MaxRetries; h.Enabled = i.Enabled; h.UpdatedAt = DateTime.UtcNow;
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "WEBHOOK_UPDATED", new { i.Url, i.EventTypes, i.AuthType, i.Enabled });
        await _db.SaveChangesAsync();
    }

    public async Task RemoveWebhookAsync(int partnerId, int hookId)
    {
        RequireAdmin();
        var h = await _db.PartnerWebhooks.FirstOrDefaultAsync(x => x.Id == hookId && x.PartnerId == partnerId) ?? throw new DomainException("Webhook não encontrado.", 404);
        _db.PartnerWebhooks.Remove(h);
        Audit.Log(_db, _user.Id, "PARTNER", partnerId, "WEBHOOK_REMOVED", new { h.Url });
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ usuários
    public async Task<object> ListUsersAsync()
    {
        var users = await _db.Users.Include(u => u.Roles).ThenInclude(r => r.Role).OrderBy(u => u.Name).ToListAsync();
        var names = users.ToDictionary(u => u.UserId, u => u.Name);
        var roles = await _db.Roles.OrderBy(r => r.RoleId).ToListAsync();
        var rules = await _db.ApprovalPolicies.ToListAsync();
        var lastActivity = await _db.AuditLogs.Where(a => a.ActorId != null).GroupBy(a => a.ActorId!.Value)
            .Select(g => new { Id = g.Key, Last = g.Max(a => a.OccurredAt) }).ToDictionaryAsync(x => x.Id, x => x.Last);
        return new
        {
            CanEdit = IsAdmin, MeId = _user.Id,
            Users = users.Select(u => new
            {
                Id = u.UserId, u.Name, u.Email, u.Status, StatusLabel = UserStatusLabel(u.Status),
                RoleIds = u.Roles.Select(r => r.RoleId), Roles = u.Roles.Select(r => r.Role!.Name),
                LastActivity = lastActivity.TryGetValue(u.UserId, out var l) ? l : u.LastLoginAt,
                u.CreatedAt, CreatedBy = u.CreatedBy.HasValue ? names.GetValueOrDefault(u.CreatedBy.Value) : null,
            }),
            Roles = roles.Select(r => new
            {
                r.RoleId, r.Code, r.Name, r.Description, r.IsSystem,
                Members = users.Count(u => u.Roles.Any(x => x.RoleId == r.RoleId)),
                Approves = rules.Where(x => x.ApproverRoleId == r.RoleId).Select(x => new
                {
                    Entity = ApprovalService.EntityLabel(x.EntityType), x.MinApprovals, x.RollbackMinApprovals,
                }),
            }),
        };
    }

    private async Task ValidateUser(UserInput i, int? id)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) throw new DomainException("Informe o nome.");
        if (!Regex.IsMatch(i.Email ?? "", @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) throw new DomainException("E-mail inválido.");
        if (!UserStatuses.Contains(i.Status)) throw new DomainException("Situação inválida.");
        if (await _db.Users.AnyAsync(u => u.Email == i.Email.Trim().ToLower() && u.UserId != id)) throw new DomainException("Já existe um usuário com esse e-mail.", 409);
        var valid = await _db.Roles.Select(r => r.RoleId).ToListAsync();
        if (i.RoleIds.Any(r => !valid.Contains(r))) throw new DomainException("Papel inválido.");
    }

    public async Task<int> CreateUserAsync(UserInput i)
    {
        RequireAdmin();
        await ValidateUser(i, null);
        // em produção: cria o usuário no Cognito (convite por e-mail) e grava o sub no primeiro login
        var u = new User { Name = i.Name.Trim(), Email = i.Email.Trim().ToLower(), Status = i.Status == "DISABLED" ? "DISABLED" : "INVITED", CreatedBy = _user.Id };
        _db.Users.Add(u);
        await _db.SaveChangesAsync();
        foreach (var r in i.RoleIds.Distinct()) _db.UserRoles.Add(new UserRole { UserId = u.UserId, RoleId = r, GrantedBy = _user.Id });
        Audit.Log(_db, _user.Id, "USER", u.UserId, "INVITED", new { u.Email, i.RoleIds });
        await _db.SaveChangesAsync();
        return u.UserId;
    }

    public async Task UpdateUserAsync(int id, UserInput i)
    {
        RequireAdmin();
        var u = await _db.Users.Include(x => x.Roles).FirstOrDefaultAsync(x => x.UserId == id) ?? throw new DomainException("Usuário não encontrado.", 404);
        await ValidateUser(i, id);
        var current = u.Roles.Select(r => r.RoleId).ToHashSet();
        var wanted = i.RoleIds.ToHashSet();
        if (id == _user.Id && !current.SetEquals(wanted)) throw new DomainException("Você não pode alterar os próprios papéis: peça a outro administrador.", 403);
        if (id == _user.Id && i.Status == "DISABLED") throw new DomainException("Você não pode desativar a si mesmo.", 403);
        var adminRole = await _db.Roles.Where(r => r.Code == "ADMIN").Select(r => r.RoleId).FirstAsync();
        var losesAdmin = current.Contains(adminRole) && (!wanted.Contains(adminRole) || i.Status == "DISABLED");
        if (losesAdmin && !await _db.Users.AnyAsync(x => x.UserId != id && x.Status != "DISABLED" && x.Roles.Any(r => r.RoleId == adminRole)))
            throw new DomainException("Precisa sobrar pelo menos um administrador ativo.");

        var before = new { u.Name, u.Email, u.Status, Roles = current };
        u.Name = i.Name.Trim(); u.Email = i.Email.Trim().ToLower(); u.Status = i.Status; u.UpdatedAt = DateTime.UtcNow;
        _db.UserRoles.RemoveRange(u.Roles.Where(r => !wanted.Contains(r.RoleId)));
        foreach (var r in wanted.Where(r => !current.Contains(r))) _db.UserRoles.Add(new UserRole { UserId = id, RoleId = r, GrantedBy = _user.Id });
        var action = !current.SetEquals(wanted) ? "ROLES_CHANGED" : before.Status != i.Status ? "STATUS_CHANGED" : "UPDATED";
        Audit.Log(_db, _user.Id, "USER", id, action, new { before, after = i });
        await _db.SaveChangesAsync();
    }

    public async Task<object> UserAuditAsync(int id)
    {
        var names = await _db.Users.ToDictionaryAsync(u => u.UserId, u => u.Name);
        var logs = await _db.AuditLogs.Where(a => (a.EntityType == "USER" && a.EntityId == id) || a.ActorId == id)
            .OrderByDescending(a => a.OccurredAt).Take(40).ToListAsync();
        return logs.Select(a => new
        {
            a.OccurredAt, Actor = a.ActorId.HasValue ? names.GetValueOrDefault(a.ActorId.Value) : "sistema", a.EntityType,
            EntityLabel = a.EntityType switch { "USER" => "Usuário", "PARTNER" => "Parceiro", "CHANGE_REQUEST" => "Pedido", "FIELD" => "Campo", _ => ApprovalService.EntityLabel(a.EntityType) },
            a.EntityId, Action = a.EntityType is "USER" or "PARTNER" ? AuditLabel(a.Action) : GenericLabel(a.Action),
        });
    }

    private static string GenericLabel(string a) => a switch
    {
        "CREATED" => "criou", "ENABLED" => "ligou", "DISABLED" => "desligou", "UPDATED" => "alterou", "DRAFT_DISCARDED" => "descartou o rascunho",
        _ => ApprovalService.ActionLabel(a),
    };

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
