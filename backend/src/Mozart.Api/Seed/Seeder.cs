using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;
using Mozart.Api.Services;

namespace Mozart.Api.Seed;

// Dados de teste. Tudo que é versionado passa pelos mesmos serviços da tela
// (rascunho -> envio -> aprovação -> publicação), então o seed também testa o fluxo.
// Nomes de pessoas, partners e client IDs são fictícios.
public class Seeder
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<Seeder> _log;
    public Seeder(IServiceProvider sp, ILogger<Seeder> log) { _sp = sp; _log = log; }

    private const int Ana = 1, Bruno = 2, Carla = 3, Admin = 4;

    private MozartDbContext _db = null!;
    private CurrentUser _user = null!;
    private BureauService _bureaus = null!;
    private PolicyService _policies = null!;
    private WorkflowService _workflows = null!;
    private ApprovalService _approvals = null!;

    public async Task RunAsync()
    {
        using var scope = _sp.CreateScope();
        _db = scope.ServiceProvider.GetRequiredService<MozartDbContext>();
        if (await _db.Users.AnyAsync()) return;
        _log.LogInformation("Banco vazio: carregando dados de teste");
        _user = scope.ServiceProvider.GetRequiredService<CurrentUser>();
        _bureaus = scope.ServiceProvider.GetRequiredService<BureauService>();
        _policies = scope.ServiceProvider.GetRequiredService<PolicyService>();
        _workflows = scope.ServiceProvider.GetRequiredService<WorkflowService>();
        _approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();

        await BaseAsync();
        var b = await BureausAsync();
        var p = await PoliciesAsync(b);
        await WorkflowsAsync(b, p);
        await BackdateAsync();
        _log.LogInformation("Dados de teste carregados");
    }

    private void As(int userId) => _user.Id = userId;

    // ------------------------------------------------------------------ cadastros básicos
    private async Task BaseAsync()
    {
        _db.Users.AddRange(
            new User { UserId = Ana, Name = "Ana Souza", Email = "ana.souza@exemplo.com", Status = "ACTIVE" },
            new User { UserId = Bruno, Name = "Bruno Lima", Email = "bruno.lima@exemplo.com", Status = "ACTIVE" },
            new User { UserId = Carla, Name = "Carla Mendes", Email = "carla.mendes@exemplo.com", Status = "ACTIVE" },
            new User { UserId = Admin, Name = "Administrador", Email = "admin@exemplo.com", Status = "ACTIVE" });
        _db.Roles.AddRange(
            new Role { RoleId = 1, Code = "ADMIN", Name = "Administrador", IsSystem = true },
            new Role { RoleId = 2, Code = "AUTHOR", Name = "Autor", Description = "Cria e edita políticas, workflows e bureaus", IsSystem = true },
            new Role { RoleId = 3, Code = "APPROVER", Name = "Aprovador", Description = "Aprova pedidos de mudança", IsSystem = true });
        await _db.SaveChangesAsync();
        _db.UserRoles.AddRange(
            new UserRole { UserId = Ana, RoleId = 2, GrantedBy = Admin },
            new UserRole { UserId = Bruno, RoleId = 2, GrantedBy = Admin },
            new UserRole { UserId = Bruno, RoleId = 3, GrantedBy = Admin },
            new UserRole { UserId = Carla, RoleId = 3, GrantedBy = Admin },
            new UserRole { UserId = Admin, RoleId = 1, GrantedBy = Ana });
        _db.PriorityTiers.AddRange(
            new PriorityTier { PriorityTierId = 1, Code = "REALTIME", Name = "Tempo real (síncrono)", Rank = 1, TopicSuffix = "realtime", ConsumerWeight = 4, ReservedForSync = true },
            new PriorityTier { PriorityTierId = 2, Code = "HIGH", Name = "Alta", Rank = 2, TopicSuffix = "high", ConsumerWeight = 3 },
            new PriorityTier { PriorityTierId = 3, Code = "NORMAL", Name = "Normal", Rank = 3, TopicSuffix = "normal", ConsumerWeight = 2 },
            new PriorityTier { PriorityTierId = 4, Code = "LOW", Name = "Baixa", Rank = 4, TopicSuffix = "low", ConsumerWeight = 1 });
        _db.BureauCategories.AddRange(
            new BureauCategory { Id = 1, Name = "Cadastro" }, new BureauCategory { Id = 2, Name = "Fraude" },
            new BureauCategory { Id = 3, Name = "Crédito" }, new BureauCategory { Id = 4, Name = "Listas restritivas" },
            new BureauCategory { Id = 5, Name = "Documentos" });
        _db.RuleEngines.AddRange(
            new RuleEngine { RuleEngineId = 1, Code = "RULES_ENGINE", RuntimeVersion = "5.0.3", Name = "Microsoft RulesEngine", Language = "LINQ_DYNAMIC", SupportsBuilder = true, SupportsCode = true },
            new RuleEngine { RuleEngineId = 2, Code = "ROSLYN", RuntimeVersion = "4.12.0", Name = "Roslyn (C#)", Language = "CSHARP", SupportsBuilder = true, SupportsCode = true, Enabled = false });
        await _db.SaveChangesAsync();

        // tipos de step: já publicados
        var types = new (string Code, string Name, string Desc, string Cat, string Exec, string[] Outcomes, bool Sync)[]
        {
            ("INPUT_VALIDATION", "Validação de entrada", "Confere os dados recebidos antes de gastar com bureaus", "EXECUTION", "core", new[] { "VALID", "INVALID" }, true),
            ("POLICY", "Política", "Aplica uma política de regras (chama os bureaus dela)", "EXECUTION", "core", new[] { "APPROVED", "REJECTED", "PENDING", "ERROR" }, true),
            ("BUREAU_CALL", "Bureau", "Chama um bureau e segue conforme a resposta", "EXECUTION", "send-validator", new[] { "SUCCESS", "NOT_FOUND", "ERROR", "TIMEOUT", "UNAVAILABLE" }, true),
            ("PARALLEL", "Paralelo", "Abre caminhos que rodam ao mesmo tempo", "CONTROL", "maestro", Array.Empty<string>(), true),
            ("JOIN", "Junção", "Espera os caminhos paralelos e combina os resultados", "CONTROL", "maestro", new[] { "APPROVED", "REJECTED", "PENDING" }, true),
            ("SUB_WORKFLOW", "Sub-workflow", "Roda outro workflow e usa o resultado dele", "CONTROL", "maestro", new[] { "APPROVED", "REJECTED", "PENDING" }, true),
            ("REDIRECT", "Redirecionar", "Escolhe outro workflow por regra (Redirecionamento de Workflows)", "CONTROL", "maestro", new[] { "APPROVED", "REJECTED", "PENDING" }, true),
            ("MANUAL_ANALYSIS", "Análise manual", "Envia para a fila do Condicional", "EXECUTION", "conditional", new[] { "APPROVED", "REJECTED" }, false),
            ("END", "Fim", "Encerra o workflow com um resultado", "CONTROL", "maestro", Array.Empty<string>(), true),
        };
        foreach (var t in types)
        {
            var st = new StepType { Code = t.Code, Name = t.Name, Description = t.Desc, Category = t.Cat, Executor = t.Exec, CreatedBy = Admin };
            _db.StepTypes.Add(st);
            await _db.SaveChangesAsync();
            var v = new StepTypeVersion { StepTypeId = st.StepTypeId, VersionNumber = 1, Outcomes = t.Outcomes, SupportsSync = t.Sync, CreatedBy = Admin, ConfigSchema = "{}", InputSchema = "{}", OutputSchema = "{}" };
            _db.StepTypeVersions.Add(v);
            await _db.SaveChangesAsync();
            v.Status = VersionStatus.Published; v.PublishedAt = DateTime.UtcNow; v.PublishedBy = Admin;
            st.CurrentVersionId = v.Id;
            await _db.SaveChangesAsync();
        }

        _db.ApprovalPolicies.AddRange(
            new ApprovalPolicy { EntityType = "POLICY", MinApprovals = 2, ApproverRoleId = 3, RequirePassingTests = true, RollbackMinApprovals = 1 },
            new ApprovalPolicy { EntityType = "WORKFLOW", MinApprovals = 1, ApproverRoleId = 3, RequirePassingTests = true, RollbackMinApprovals = 1 },
            new ApprovalPolicy { EntityType = "BUREAU", MinApprovals = 1, ApproverRoleId = 3, RequirePassingTests = true, RollbackMinApprovals = 0 });

        // campos de entrada que os partners mandam
        var inputs = new (string Path, string Name, int Type, string Desc)[]
        {
            ("Customer.Document", "CPF/CNPJ do cliente", FieldTypes.Text, "Documento do cliente, só números"),
            ("Customer.Name", "Nome", FieldTypes.Text, "Nome ou razão social"),
            ("Customer.Email", "E-mail", FieldTypes.Text, "E-mail informado no cadastro"),
            ("Customer.State", "UF", FieldTypes.Text, "Estado (sigla)"),
            ("Customer.City", "Cidade", FieldTypes.Text, "Cidade do endereço"),
            ("Customer.Income", "Renda mensal", FieldTypes.Number, "Renda declarada em R$"),
            ("Company.Cnpj", "CNPJ da empresa", FieldTypes.Text, "CNPJ, só números"),
            ("Company.MonthlyRevenue", "Faturamento mensal", FieldTypes.Number, "Faturamento declarado em R$"),
            ("Product", "Produto", FieldTypes.Text, "CONTA_PJ, CONTA_PF, CARTAO, PIX, CONSORCIO..."),
            ("Channel", "Canal", FieldTypes.Text, "APP, WEB, LOJA"),
            ("Amount", "Valor", FieldTypes.Number, "Valor da operação em R$"),
        };
        foreach (var i in inputs)
            _db.FieldDefinitions.Add(new FieldDefinition { FieldKey = "input." + i.Path, Name = i.Name, Type = i.Type, JsonNameField = i.Path, Description = i.Desc, Source = "INPUT", RuleParameterName = "input" });

        _db.Partners.AddRange(
            new Partner { PartnerId = 1, Code = "PME", Name = "Parceiro PME", Document = "00000000000101", DefaultPriorityTierId = 2, CreatedBy = Admin },
            new Partner { PartnerId = 2, Code = "FIDC", Name = "Parceiro FIDC", Document = "00000000000202", DefaultPriorityTierId = 3, CreatedBy = Admin },
            new Partner { PartnerId = 3, Code = "COBRAND", Name = "Parceiro Cartões", Document = "00000000000303", DefaultPriorityTierId = 3, CreatedBy = Admin },
            new Partner { PartnerId = 4, Code = "CONSORCIO", Name = "Parceiro Consórcios", Document = "00000000000404", DefaultPriorityTierId = 4, CreatedBy = Admin },
            new Partner { PartnerId = 5, Code = "ADQ", Name = "Parceiro Adquirência", Document = "00000000000505", DefaultPriorityTierId = 2, CreatedBy = Admin });
        await _db.SaveChangesAsync();
        _db.PartnerApiClients.AddRange(
            new PartnerApiClient { PartnerId = 1, CognitoClientId = "cli-pme-0001-teste", Description = "Integração PME", CreatedBy = Admin },
            new PartnerApiClient { PartnerId = 2, CognitoClientId = "cli-fidc-0002-teste", Description = "Integração FIDC", CreatedBy = Admin },
            new PartnerApiClient { PartnerId = 3, CognitoClientId = "cli-cobrand-0003-teste", Description = "Integração cartões", CreatedBy = Admin },
            new PartnerApiClient { PartnerId = 4, CognitoClientId = "cli-consorcio-0004-teste", Description = "Integração consórcios", CreatedBy = Admin },
            new PartnerApiClient { PartnerId = 5, CognitoClientId = "cli-adq-0005-teste", Description = "Integração adquirência", CreatedBy = Admin });
        await _db.SaveChangesAsync();
        // ids explícitos acima: acerta as sequências de identidade
        foreach (var (t, c) in new[] { ("Users", "UserId"), ("Roles", "RoleId"), ("PriorityTiers", "PriorityTierId"), ("BureauCategories", "Id"), ("RuleEngines", "RuleEngineId"), ("Partners", "PartnerId") })
            await _db.Database.ExecuteSqlRawAsync($"SELECT setval(pg_get_serial_sequence('\"{t}\"', '{c}'), (SELECT max(\"{c}\") FROM \"{t}\"))");
    }

    // ------------------------------------------------------------------ bureaus
    private record BureauSeed(string Name, int Category, string Status, string Desc, string Param, string CallMode, int Timeout, int? Cache, string Sample, (string Path, string Name, int Type, string Desc)[] Fields, decimal UnitCost);

    private async Task<Dictionary<string, int>> BureausAsync()
    {
        var seeds = new[]
        {
            new BureauSeed("Blacklist", 4, "Ativo", "Validação em listas restritivas internas", "blacklist", "SYNC", 2000, 3600,
                """{"Success":true,"Match":false,"ReasonsTranslate":[],"DetailsIntern":"","MatchSource":""}""",
                new[] { ("Success", "Success", FieldTypes.Boolean, "Consulta executada com sucesso"), ("Match", "Match", FieldTypes.Boolean, "Encontrou o cliente na lista"),
                        ("ReasonsTranslate", "ReasonsTranslate", FieldTypes.List, "Motivos traduzidos") }, 0.05m),
            new BureauSeed("EmailAge", 2, "Ativo", "Risco do e-mail informado", "emailage", "SYNC", 3000, 86400,
                """{"Score":350,"Country":"BR","EaReason":"","EmailExists":true,"DomainAgeDays":3650,"Reasons":[]}""",
                new[] { ("Score", "Score", FieldTypes.Number, "0 a 999: quanto maior, mais risco"), ("Country", "País", FieldTypes.Text, "País de origem do e-mail"),
                        ("EaReason", "EaReason", FieldTypes.Text, "Motivo do score"), ("EmailExists", "E-mail existe", FieldTypes.Boolean, "A caixa existe"),
                        ("DomainAgeDays", "Idade do domínio (dias)", FieldTypes.Number, "Dias desde o registro do domínio"), ("Reasons", "Motivos", FieldTypes.List, "Lista de motivos") }, 0.32m),
            new BureauSeed("Serasa Score", 3, "Ativo", "Score de crédito e restrições", "serasa", "SYNC", 3000, 86400,
                """{"Score":720,"Restrictions":0,"HasDebt":false}""",
                new[] { ("Score", "Score", FieldTypes.Number, "0 a 1000"), ("Restrictions", "Restrições", FieldTypes.Number, "Quantidade de restrições"), ("HasDebt", "Tem dívida", FieldTypes.Boolean, "Possui dívida ativa") }, 0.85m),
            new BureauSeed("Boa Vista Score", 3, "Ativo", "Score de crédito (contingência do Serasa)", "boavista", "SYNC", 3000, 86400,
                """{"Score":690,"Restrictions":0,"HasDebt":false}""",
                new[] { ("Score", "Score", FieldTypes.Number, "0 a 1000"), ("Restrictions", "Restrições", FieldTypes.Number, "Quantidade de restrições"), ("HasDebt", "Tem dívida", FieldTypes.Boolean, "Possui dívida ativa") }, 0.60m),
            new BureauSeed("Matchlist", 4, "Ativo", "Listas de correspondência (PEP, sanções)", "matchlist", "SYNC", 2000, 3600,
                """{"Match":false,"Lists":[]}""",
                new[] { ("Match", "Match", FieldTypes.Boolean, "Encontrou correspondência"), ("Lists", "Listas", FieldTypes.List, "Listas em que apareceu") }, 0.10m),
            new BureauSeed("Receita Federal", 1, "Ativo", "Situação cadastral do CNPJ", "receita", "SYNC", 4000, 604800,
                """{"Situacao":"ATIVA","DataAbertura":"2015-03-10","CompanyAgeMonths":118,"Cnae":"6201-5/01"}""",
                new[] { ("Situacao", "Situação", FieldTypes.Text, "ATIVA, BAIXADA, INAPTA, SUSPENSA"), ("CompanyAgeMonths", "Idade da empresa (meses)", FieldTypes.Number, "Meses desde a abertura"),
                        ("Cnae", "CNAE", FieldTypes.Text, "Atividade principal") }, 0.15m),
            new BureauSeed("Documentoscopia", 5, "Em teste", "Análise de documentos (responde por callback)", "docs", "ASYNC", 60000, null,
                """{"Score":0.92,"Forgery":false}""",
                new[] { ("Score", "Score", FieldTypes.Number, "0 a 1: confiança no documento"), ("Forgery", "Fraude no documento", FieldTypes.Boolean, "Indício de adulteração") }, 1.90m),
        };
        var ids = new Dictionary<string, int>();
        foreach (var s in seeds)
        {
            As(Ana);
            var id = await _bureaus.CreateAsync(new BureauIdentityInput(s.Name, s.Status, s.Category, s.Desc));
            ids[s.Name] = id;
            await _bureaus.SaveDraftAsync(id, new BureauDraftInput(s.CallMode, s.Timeout, s.Cache, "REST_JSON", $"https://[endpoint-{s.Param}]/v1/consulta",
                $"arn:aws:secretsmanager:[regiao]:[conta]:secret:mozart/{s.Param}", s.Param, 1, JsonNode.Parse(s.Sample),
                s.Fields.Select(f => new BureauFieldInput(f.Path, f.Name, f.Type, f.Desc)).ToList(), "Cadastro inicial"));
            await SubmitAndApprove("BUREAU", id, "Cadastro inicial do bureau", Bruno);

            _db.BureauCosts.Add(new BureauCost
            {
                BureauId = id, PricingModel = "TIERED", MonthlyFee = s.UnitCost > 1 ? 500 : 0, IncludedCalls = 0, ValidFrom = new DateOnly(2026, 1, 1),
                Status = VersionStatus.Published, CreatedBy = Admin,
                Tiers = { new BureauCostTier { FromCall = 1, ToCall = 100000, UnitCost = s.UnitCost }, new BureauCostTier { FromCall = 100001, UnitCost = Math.Round(s.UnitCost * 0.8m, 4) } }
            });
            await _db.SaveChangesAsync();
        }

        // Blacklist: v2 publicada com DetailsIntern; v3 em aprovação com MatchSource
        var bl = ids["Blacklist"];
        As(Ana);
        await _bureaus.SaveDraftAsync(bl, BlacklistDraft(withMatchSource: false, "Inclui DetailsIntern"));
        await SubmitAndApprove("BUREAU", bl, "Inclui DetailsIntern para o time de prevenção", Carla);
        As(Ana);
        await _bureaus.SaveDraftAsync(bl, BlacklistDraft(withMatchSource: true, "Inclui MatchSource"));
        await _approvals.SubmitAsync("BUREAU", bl, new SubmitInput(null, "Inclui MatchSource: de qual lista veio o match"));

        // preço negociado e bureaus por partner
        _db.BureauCosts.Add(new BureauCost
        {
            BureauId = ids["EmailAge"], PartnerId = 1, PricingModel = "PER_CALL", ValidFrom = new DateOnly(2026, 1, 1), Status = VersionStatus.Published, CreatedBy = Admin,
            Tiers = { new BureauCostTier { FromCall = 1, UnitCost = 0.25m } }
        });
        await _db.SaveChangesAsync();
        var partnerBureaus = new Dictionary<int, (string Bureau, string Mode, int? Limit, decimal? Budget)[]>
        {
            [1] = new[] { ("Blacklist", "PLATFORM", (int?)null, (decimal?)null), ("EmailAge", "PLATFORM", 200000, 50000m), ("Serasa Score", "PARTNER_OWN", 100000, null), ("Matchlist", "PLATFORM", null, null), ("Receita Federal", "PLATFORM", null, null) },
            [2] = new[] { ("Blacklist", "PLATFORM", (int?)null, (decimal?)null), ("EmailAge", "PLATFORM", 50000, 15000m) },
            [3] = new[] { ("EmailAge", "PLATFORM", (int?)300000, (decimal?)90000m), ("Serasa Score", "PLATFORM", null, null), ("Boa Vista Score", "PLATFORM", null, null), ("Documentoscopia", "PLATFORM", 20000, 40000m) },
            [4] = new[] { ("Receita Federal", "PLATFORM", (int?)null, (decimal?)null), ("Matchlist", "PLATFORM", null, null) },
        };
        foreach (var (partnerId, list) in partnerBureaus)
        {
            var pbv = new PartnerBureauVersion { PartnerId = partnerId, VersionNumber = 1, CreatedBy = Admin, ChangeNote = "Configuração inicial" };
            _db.PartnerBureauVersions.Add(pbv);
            await _db.SaveChangesAsync();
            foreach (var (bureau, mode, limit, budget) in list)
                _db.BureausAssociatedInPartners.Add(new BureauAssociatedInPartner
                {
                    BureauId = ids[bureau], PartnerBureauVersionId = pbv.Id, ContractMode = mode, MonthlyCallLimit = limit, MonthlyBudget = budget,
                    OnLimit = budget.HasValue ? "BLOCK" : "ALERT", CredentialRef = mode == "PARTNER_OWN" ? "arn:aws:secretsmanager:[regiao]:[conta]:secret:partner/serasa" : null,
                });
            await _db.SaveChangesAsync();
            pbv.Status = VersionStatus.Published; pbv.PublishedAt = DateTime.UtcNow; pbv.PublishedBy = Bruno;
            (await _db.Partners.FindAsync(partnerId))!.CurrentBureauVersionId = pbv.Id;
            await _db.SaveChangesAsync();
        }
        return ids;
    }

    private static BureauDraftInput BlacklistDraft(bool withMatchSource, string note)
    {
        var fields = new List<BureauFieldInput>
        {
            new("Success", "Success", FieldTypes.Boolean, "Consulta executada com sucesso"),
            new("Match", "Match", FieldTypes.Boolean, "Encontrou o cliente na lista"),
            new("ReasonsTranslate", "ReasonsTranslate", FieldTypes.List, "Motivos traduzidos"),
            new("DetailsIntern", "DetailsIntern", FieldTypes.Text, "Detalhes internos da consulta"),
        };
        if (withMatchSource) fields.Add(new("MatchSource", "MatchSource", FieldTypes.Text, "De qual lista veio o match"));
        return new BureauDraftInput("SYNC", 2000, 3600, "REST_JSON", "https://[endpoint-blacklist]/v1/consulta",
            "arn:aws:secretsmanager:[regiao]:[conta]:secret:mozart/blacklist", "blacklist", 1,
            JsonNode.Parse("""{"Success":true,"Match":false,"ReasonsTranslate":[],"DetailsIntern":"","MatchSource":""}"""), fields, note);
    }

    // ------------------------------------------------------------------ políticas
    private static JsonNode C(string field, string op, string? value = null) =>
        new JsonObject { ["type"] = "condition", ["field"] = field, ["operator"] = op, ["value"] = value };

    private static JsonNode G(string op, params JsonNode[] children) =>
        new JsonObject { ["type"] = "group", ["op"] = op, ["children"] = new JsonArray(children) };

    private static RuleInput R(string name, string desc, string result, JsonNode tree, string? key = null) =>
        new(key, name, desc, result, "BUILDER", null, tree);

    private static RuleInput Code(string name, string desc, string result, string expression, string? key = null) =>
        new(key, name, desc, result, "CODE", expression, null);

    private async Task<Dictionary<string, int>> PoliciesAsync(Dictionary<string, int> b)
    {
        var ids = new Dictionary<string, int>();
        async Task<int> Create(string name, string desc) { As(Ana); var id = await _policies.CreateAsync(new PolicyCreateInput(name, desc)); ids[name] = id; return id; }
        async Task Draft(int id, string name, string desc, string def, string? tags, int[] bureaus, string note, params RuleInput[] rules)
        {
            As(Ana);
            var r = await _policies.SaveDraftAsync(id, new PolicyDraftInput(name, desc, def, tags, bureaus.ToList(), rules.ToList(), note));
            _ = r;
        }

        // EmailAgePolicy: v1 (score >= 850) -> v2 (score >= 900, nova regra em código) -> v3 em aprovação
        var ea = await Create("EmailAgePolicy", "Política de regras para validação do e-mail");
        var eaRulesV1 = new[]
        {
            R("Reprova_EA_Mozambique", "Reprovar os clientes de Moçambique que estão tentando abrir conta.", "REJECTED", G("AND", C("bureau.emailage.Country", "eq", "MZ"))),
            R("ReprovarCidadesEspecificas", "Reprovar cidades identificadas em ataques.", "REJECTED", G("AND", C("input.Customer.City", "in", "Cidade A, Cidade B"))),
            R("EmailAge_EmailInexistente", "E-mail não existe: mandar para análise.", "PENDING", G("AND", C("bureau.emailage.EmailExists", "isFalse"))),
            R("EmailAgeScoreFraud", "Quando o score for maior ou igual a 850, retorna fraude.", "REJECTED", G("AND", C("bureau.emailage.Score", "gte", "850"))),
        };
        await Draft(ea, "EmailAgePolicy", "Política de regras para validação do e-mail", "APPROVED", "e-mail, fraude", new[] { b["EmailAge"] }, "Primeira versão", eaRulesV1);
        await AddTests(ea, b["EmailAge"]);
        await SubmitAndApprove("POLICY", ea, "Primeira versão da política de e-mail", Bruno, Carla);

        var eaRulesV2 = new[]
        {
            eaRulesV1[0], eaRulesV1[1], eaRulesV1[2],
            R("EmailAgeScoreFraud", "Quando o score for maior ou igual a 900, retorna fraude.", "REJECTED", G("AND", C("bureau.emailage.Score", "gte", "900")), "EMAILAGESCOREFRAUD"),
            Code("EmailAgeFraud", "Motivo de fraude ou domínio criado há menos de 30 dias.", "REJECTED", "emailage.EaReason.Contains(\"fraud\") || emailage.DomainAgeDays < 30"),
        };
        await Draft(ea, "EmailAgePolicy", "Política de regras para validação do e-mail", "APPROVED", "e-mail, fraude", new[] { b["EmailAge"] }, "Score de corte 900 e regra de domínio novo", eaRulesV2);
        await SubmitAndApprove("POLICY", ea, "Muitos falsos positivos com 850: sobe para 900 e cria a regra de domínio novo", Bruno, Carla);

        var eaRulesV3 = new[]
        {
            eaRulesV2[0],
            R("ReprovarCidadesEspecificas", "Reprovar cidades identificadas em ataques.", "REJECTED", G("AND", C("input.Customer.City", "in", "Cidade A, Cidade B, Cidade C")), "REPROVARCIDADESESPECIFICAS"),
            eaRulesV2[2], eaRulesV2[3], eaRulesV2[4],
            R("EmailAgeEaReasonManualAnalysis", "EaReason com descrições de risco vai para análise.", "PENDING",
                G("OR", C("bureau.emailage.EaReason", "contains", "risk"), C("bureau.emailage.Reasons", "contains", "disposable"))),
        };
        await Draft(ea, "EmailAgePolicy", "Política de regras para validação do e-mail", "APPROVED", "e-mail, fraude", new[] { b["EmailAge"] }, "Inclui cidade C e análise por EaReason", eaRulesV3);
        As(Ana);
        await _approvals.SubmitAsync("POLICY", ea, new SubmitInput(null, "Inclui a cidade C (ataque desta semana) e manda EaReason de risco para análise manual."));

        // BlacklistPolicy: v1 -> v2
        var blp = await Create("BlacklistPolicy", "Validação em listas restritivas");
        await Draft(blp, "BlacklistPolicy", "Validação em listas restritivas", "APPROVED", "listas", new[] { b["Blacklist"] }, "Primeira versão",
            R("Blacklist_Match", "Cliente encontrado na blacklist.", "REJECTED", G("AND", C("bureau.blacklist.Match", "isTrue"))));
        await SubmitAndApprove("POLICY", blp, "Primeira versão", Bruno, Carla);
        await Draft(blp, "BlacklistPolicy", "Validação em listas restritivas", "APPROVED", "listas", new[] { b["Blacklist"] }, "Consulta sem sucesso vai para análise",
            R("Blacklist_Match", "Cliente encontrado na blacklist.", "REJECTED", G("AND", C("bureau.blacklist.Match", "isTrue")), "BLACKLIST_MATCH"),
            R("Blacklist_SemSucesso", "A consulta não foi concluída: análise manual.", "PENDING", G("AND", C("bureau.blacklist.Success", "isFalse"))));
        await SubmitAndApprove("POLICY", blp, "Consulta sem sucesso não pode aprovar direto", Carla, Bruno);

        // MatchlistPolicy: v1 -> v2 (Consórcios fica fixado na v1)
        var ml = await Create("MatchlistPolicy", "Listas de correspondência (PEP e sanções)");
        await Draft(ml, "MatchlistPolicy", "Listas de correspondência (PEP e sanções)", "APPROVED", "listas, pep", new[] { b["Matchlist"] }, "Primeira versão",
            R("Matchlist_Match", "Correspondência em lista: análise.", "PENDING", G("AND", C("bureau.matchlist.Match", "isTrue"))));
        await SubmitAndApprove("POLICY", ml, "Primeira versão", Bruno, Carla);
        await Draft(ml, "MatchlistPolicy", "Listas de correspondência (PEP e sanções)", "APPROVED", "listas, pep", new[] { b["Matchlist"] }, "Sanções reprovam direto",
            R("Matchlist_Sancoes", "Em lista de sanções: reprova.", "REJECTED", G("AND", C("bureau.matchlist.Lists", "contains", "SANCOES"))),
            R("Matchlist_Match", "Correspondência em lista: análise.", "PENDING", G("AND", C("bureau.matchlist.Match", "isTrue")), "MATCHLIST_MATCH"));
        await SubmitAndApprove("POLICY", ml, "Sanções não passam por análise", Bruno, Carla);

        // EstelionatarioPJPolicy
        var est = await Create("EstelionatarioPJPolicy", "Fraude por estelionato PJ");
        await Draft(est, "EstelionatarioPJPolicy", "Fraude por estelionato PJ", "APPROVED", "pj", new[] { b["Receita Federal"] }, "Primeira versão",
            R("CNPJ_NaoAtivo", "CNPJ com situação diferente de ATIVA.", "REJECTED", G("AND", C("bureau.receita.Situacao", "neq", "ATIVA"))),
            R("EmpresaNovaFaturamentoAlto", "Empresa com menos de 6 meses declarando faturamento alto.", "PENDING",
                G("AND", C("bureau.receita.CompanyAgeMonths", "lt", "6"), C("input.Company.MonthlyRevenue", "gt", "100000"))));
        await SubmitAndApprove("POLICY", est, "Primeira versão", Bruno, Carla);

        // ScoreSerasaPolicy
        var sc = await Create("ScoreSerasaPolicy", "Score de crédito e restrições");
        await Draft(sc, "ScoreSerasaPolicy", "Score de crédito e restrições", "APPROVED", "crédito", new[] { b["Serasa Score"] }, "Primeira versão",
            R("ScoreMuitoBaixo", "Score abaixo de 300.", "REJECTED", G("AND", C("bureau.serasa.Score", "lt", "300"))),
            R("ScoreBaixo", "Score entre 300 e 499: análise.", "PENDING", G("AND", C("bureau.serasa.Score", "lt", "500"))),
            R("DividaValorAlto", "Tem dívida e o valor passa de R$ 50 mil.", "REJECTED", G("AND", C("bureau.serasa.HasDebt", "isTrue"), C("input.Amount", "gt", "50000"))));
        await SubmitAndApprove("POLICY", sc, "Primeira versão", Bruno, Carla);

        // DocumentoscopiaPolicy
        var doc = await Create("DocumentoscopiaPolicy", "Validação de documentos");
        await Draft(doc, "DocumentoscopiaPolicy", "Validação de documentos", "APPROVED", "documentos", new[] { b["Documentoscopia"] }, "Primeira versão",
            R("DocumentoAdulterado", "Indício de adulteração.", "REJECTED", G("AND", C("bureau.docs.Forgery", "isTrue"))),
            R("DocumentoBaixaConfianca", "Confiança abaixo de 0,7: análise.", "PENDING", G("AND", C("bureau.docs.Score", "lt", "0.7"))));
        await SubmitAndApprove("POLICY", doc, "Primeira versão", Bruno, Carla);

        // ConsolidacaoRiscoPolicy: usa o RESULTADO das políticas que rodaram antes (context.Policies.X)
        var consol = await Create("ConsolidacaoRiscoPolicy", "Decide o caso olhando o resultado das políticas anteriores");
        const string algumaEmAnalise = "context.Policies.EmailAgePolicy.Result == \"PENDING\" || context.Policies.BlacklistPolicy.Result == \"PENDING\" || " +
            "context.Policies.MatchlistPolicy.Result == \"PENDING\" || context.Policies.ScoreSerasaPolicy.Result == \"PENDING\" || context.Policies.DocumentoscopiaPolicy.Result == \"PENDING\"";
        await Draft(consol, "ConsolidacaoRiscoPolicy", "Decide o caso olhando o resultado das políticas anteriores", "APPROVED", "consolidação, contexto", new[] { b["Serasa Score"] }, "Primeira versão",
            R("ListasEEmailEmAnalise", "Blacklist e e-mail pediram análise ao mesmo tempo: risco alto, reprova.", "REJECTED",
                G("AND", C("context.Policies.BlacklistPolicy.Result", "eq", "PENDING"), C("context.Policies.EmailAgePolicy.Result", "eq", "PENDING"))),
            R("ScoreAltoCompensaEmail", "Só o e-mail pediu análise e o score de crédito é alto: aprova sem analista.", "APPROVED",
                G("AND", C("context.Policies.EmailAgePolicy.Result", "eq", "PENDING"), C("context.Policies.MatchlistPolicy.Result", "neq", "PENDING"), C("bureau.serasa.Score", "gte", "700"))),
            Code("AlgumaPoliticaEmAnalise", "Qualquer política anterior pediu análise: manda para o analista.", "PENDING", algumaEmAnalise),
            Code("DocumentosNaoRodaram", "Valor alto sem documentoscopia: análise.", "PENDING", "context.Policies.DocumentoscopiaPolicy.Executed == false && input.Amount > 50000"));
        As(Ana);
        await _policies.AddTestCaseAsync(consol, new TestCaseInput("Tudo aprovado", JsonNode.Parse("""{"input":{"Amount":1000},"context":{"Policies":{"EmailAgePolicy":{"Result":"APPROVED"},"BlacklistPolicy":{"Result":"APPROVED"},"MatchlistPolicy":{"Result":"APPROVED"},"ScoreSerasaPolicy":{"Result":"APPROVED"},"DocumentoscopiaPolicy":{"Result":"APPROVED"}}}}"""), "APPROVED"));
        await _policies.AddTestCaseAsync(consol, new TestCaseInput("Blacklist e e-mail em análise", JsonNode.Parse("""{"input":{"Amount":1000},"context":{"Policies":{"EmailAgePolicy":{"Result":"PENDING"},"BlacklistPolicy":{"Result":"PENDING"},"DocumentoscopiaPolicy":{"Result":"APPROVED"}}}}"""), "REJECTED"));
        await _policies.AddTestCaseAsync(consol, new TestCaseInput("Só e-mail em análise e score 720", JsonNode.Parse("""{"input":{"Amount":1000},"context":{"Policies":{"EmailAgePolicy":{"Result":"PENDING"},"BlacklistPolicy":{"Result":"APPROVED"},"DocumentoscopiaPolicy":{"Result":"APPROVED"}}}}"""), "APPROVED"));
        await _policies.AddTestCaseAsync(consol, new TestCaseInput("Matchlist em análise", JsonNode.Parse("""{"input":{"Amount":1000},"context":{"Policies":{"MatchlistPolicy":{"Result":"PENDING"},"DocumentoscopiaPolicy":{"Result":"APPROVED"}}}}"""), "PENDING"));
        await SubmitAndApprove("POLICY", consol, "Consolidação da jornada PF completa", Bruno, Carla);

        // RendaMinimaPolicy: só rascunho, nunca publicada
        var renda = await Create("RendaMinimaPolicy", "Renda mínima para cartão");
        await Draft(renda, "RendaMinimaPolicy", "Renda mínima para cartão", "APPROVED", "cartão", Array.Empty<int>(), "Rascunho inicial",
            R("RendaAbaixoDoMinimo", "Renda abaixo de R$ 1.500: análise.", "PENDING", G("AND", C("input.Customer.Income", "lt", "1500"))));
        return ids;
    }

    private async Task AddTests(int policyId, int emailAgeId)
    {
        As(Ana);
        JsonNode Case(string bureauJson, string? city = "São Paulo") =>
            JsonNode.Parse("{\"input\":{\"Customer\":{\"City\":\"" + city + "\",\"State\":\"SP\"}},\"bureaus\":{\"" + emailAgeId + "\":" + bureauJson + "}}")!;
        await _policies.AddTestCaseAsync(policyId, new TestCaseInput("Cliente comum", Case("""{"Score":350,"Country":"BR","EaReason":"","EmailExists":true,"DomainAgeDays":3650,"Reasons":[]}"""), "APPROVED"));
        await _policies.AddTestCaseAsync(policyId, new TestCaseInput("E-mail de Moçambique", Case("""{"Score":350,"Country":"MZ","EaReason":"","EmailExists":true,"DomainAgeDays":3650,"Reasons":[]}"""), "REJECTED"));
        await _policies.AddTestCaseAsync(policyId, new TestCaseInput("Score 950", Case("""{"Score":950,"Country":"BR","EaReason":"","EmailExists":true,"DomainAgeDays":3650,"Reasons":[]}"""), "REJECTED"));
        await _policies.AddTestCaseAsync(policyId, new TestCaseInput("E-mail inexistente", Case("""{"Score":100,"Country":"BR","EaReason":"","EmailExists":false,"DomainAgeDays":3650,"Reasons":[]}"""), "PENDING"));
    }

    // ------------------------------------------------------------------ workflows
    private static StepInput Step(string key, string name, string type, double x, double y, bool start = false, int? policyId = null, string mode = "FOLLOW_CURRENT",
        int? pinned = null, JsonNode? config = null, BureauStepConfig? bureau = null, List<InputValidationInput>? validations = null, int? subWorkflowId = null) =>
        new(key, name, type, start, policyId, type is "POLICY" or "SUB_WORKFLOW" ? mode : null, pinned, subWorkflowId, null, config, bureau, validations, x, y);

    private static TransitionInput T(string from, string result, string to) => new(from, result, to);

    private static JsonNode End(string result) => new JsonObject { ["result"] = result };

    private static JsonNode BureauCfg(params (int BureauId, int TimeoutMs, bool Cache, int? Fallback)[] items)
    {
        var o = new JsonObject();
        foreach (var i in items)
            o[i.BureauId.ToString()] = new JsonObject { ["timeoutMs"] = i.TimeoutMs, ["timeUnit"] = "Milissegundos", ["cache"] = i.Cache, ["fallbackBureauId"] = i.Fallback };
        return new JsonObject { ["bureaus"] = o };
    }

    private async Task WorkflowsAsync(Dictionary<string, int> b, Dictionary<string, int> p)
    {
        var cnpj = new List<InputValidationInput>
        {
            new("CNPJ informado", "input.Company.Cnpj != null && input.Company.Cnpj.Length == 14"),
            new("Faturamento informado", "input.Company.MonthlyRevenue >= 0"),
        };
        var cpf = new List<InputValidationInput> { new("Documento informado", "input.Customer.Document != null && input.Customer.Document.Length >= 11") };

        async Task<int> Create(string name, string desc, string identity, string kind = "FLOW") { As(Bruno); return await _workflows.CreateAsync(new WorkflowCreateInput(name, desc, identity, kind)); }
        async Task Save(int id, string name, string desc, string tags, string note, List<StepInput> steps, List<TransitionInput> transitions)
        {
            As(Bruno);
            await _workflows.SaveDraftAsync(id, new WorkflowDraftInput(name, desc, tags, false, steps, transitions, note));
        }

        // PME Completo: v1 em série; v2 com Blacklist e Score em paralelo
        var pme = await Create("PME Completo", "Fluxo completo de abertura de conta PME", "pme_completo");
        await Save(pme, "PME Completo", "Fluxo completo de abertura de conta PME", "PME, abertura de conta", "Primeira versão",
            new()
            {
                Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 280, 20, true, validations: cnpj),
                Step("estelionato", "EstelionatarioPJPolicy", "POLICY", 280, 120, policyId: p["EstelionatarioPJPolicy"], config: BureauCfg((b["Receita Federal"], 4000, true, null))),
                Step("blacklist", "BlacklistPolicy", "POLICY", 280, 220, policyId: p["BlacklistPolicy"], config: BureauCfg((b["Blacklist"], 2000, true, null))),
                Step("matchlist", "MatchlistPolicy", "POLICY", 280, 320, policyId: p["MatchlistPolicy"], config: BureauCfg((b["Matchlist"], 2000, true, null))),
                Step("fim_aprovado", "Aprovado", "END", 280, 420, config: End("APPROVED")),
                Step("fim_reprovado", "Reprovado", "END", 560, 220, config: End("REJECTED")),
                Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 20, 320),
            },
            new()
            {
                T("valida_entrada", "VALID", "estelionato"), T("valida_entrada", "INVALID", "fim_reprovado"),
                T("estelionato", "APPROVED", "blacklist"), T("estelionato", "REJECTED", "fim_reprovado"), T("estelionato", "PENDING", "analise_manual"),
                T("blacklist", "APPROVED", "matchlist"), T("blacklist", "REJECTED", "fim_reprovado"), T("blacklist", "PENDING", "analise_manual"),
                T("matchlist", "APPROVED", "fim_aprovado"), T("matchlist", "REJECTED", "fim_reprovado"), T("matchlist", "PENDING", "analise_manual"),
            });
        await SubmitAndApprove("WORKFLOW", pme, "Primeira versão do PME", Carla);
        await Save(pme, "PME Completo", "Fluxo completo de abertura de conta PME", "PME, abertura de conta", "Blacklist e score em paralelo",
            new()
            {
                Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 300, 20, true, validations: cnpj),
                Step("estelionato", "EstelionatarioPJPolicy", "POLICY", 300, 120, policyId: p["EstelionatarioPJPolicy"], config: BureauCfg((b["Receita Federal"], 4000, true, null))),
                Step("paralelo", "Listas e crédito", "PARALLEL", 300, 220),
                Step("blacklist", "BlacklistPolicy", "POLICY", 160, 320, policyId: p["BlacklistPolicy"], config: BureauCfg((b["Blacklist"], 2000, true, null))),
                Step("score", "ScoreSerasaPolicy", "POLICY", 440, 320, policyId: p["ScoreSerasaPolicy"], config: BureauCfg((b["Serasa Score"], 3000, true, b["Boa Vista Score"]))),
                Step("juncao", "Junção", "JOIN", 300, 420, config: new JsonObject { ["mode"] = "ALL" }),
                Step("matchlist", "MatchlistPolicy", "POLICY", 300, 520, policyId: p["MatchlistPolicy"], config: BureauCfg((b["Matchlist"], 2000, true, null))),
                Step("fim_aprovado", "Aprovado", "END", 300, 620, config: End("APPROVED")),
                Step("fim_reprovado", "Reprovado", "END", 620, 420, config: End("REJECTED")),
                Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 20, 520),
            },
            new()
            {
                T("valida_entrada", "VALID", "estelionato"), T("valida_entrada", "INVALID", "fim_reprovado"),
                T("estelionato", "APPROVED", "paralelo"), T("estelionato", "REJECTED", "fim_reprovado"), T("estelionato", "PENDING", "analise_manual"),
                T("paralelo", "*", "blacklist"), T("paralelo", "*", "score"),
                T("blacklist", "*", "juncao"), T("score", "*", "juncao"),
                T("juncao", "APPROVED", "matchlist"), T("juncao", "REJECTED", "fim_reprovado"), T("juncao", "PENDING", "analise_manual"),
                T("matchlist", "APPROVED", "fim_aprovado"), T("matchlist", "REJECTED", "fim_reprovado"), T("matchlist", "PENDING", "analise_manual"),
            });
        await SubmitAndApprove("WORKFLOW", pme, "Blacklist e score rodam juntos: ganha ~2s", Carla);

        // FIDC - Medium Risk: v1 publicada; v2 em aprovação (inclui Documentoscopia)
        var fidc = await Create("FIDC - Medium Risk", "Análise de cedentes de risco médio", "fidc_medium_risk");
        var fidcSteps = new List<StepInput>
        {
            Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 280, 20, true, validations: cpf),
            Step("emailage", "EmailAgePolicy", "POLICY", 280, 120, policyId: p["EmailAgePolicy"], config: BureauCfg((b["EmailAge"], 3000, true, null))),
            Step("blacklist", "BlacklistPolicy", "POLICY", 280, 220, policyId: p["BlacklistPolicy"], config: BureauCfg((b["Blacklist"], 2000, true, null))),
            Step("fim_aprovado", "Aprovado", "END", 280, 320, config: End("APPROVED")),
            Step("fim_reprovado", "Reprovado", "END", 560, 170, config: End("REJECTED")),
            Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 20, 220),
        };
        var fidcT = new List<TransitionInput>
        {
            T("valida_entrada", "VALID", "emailage"), T("valida_entrada", "INVALID", "fim_reprovado"),
            T("emailage", "APPROVED", "blacklist"), T("emailage", "REJECTED", "fim_reprovado"), T("emailage", "PENDING", "analise_manual"),
            T("blacklist", "APPROVED", "fim_aprovado"), T("blacklist", "REJECTED", "fim_reprovado"), T("blacklist", "PENDING", "analise_manual"),
        };
        await Save(fidc, "FIDC - Medium Risk", "Análise de cedentes de risco médio", "FIDC", "Primeira versão", fidcSteps, fidcT);
        await SubmitAndApprove("WORKFLOW", fidc, "Primeira versão", Carla);
        var fidcSteps2 = fidcSteps.Select(s => s.Key == "fim_aprovado" ? s with { Y = 420 } : s).ToList();
        fidcSteps2.Insert(3, Step("documentos", "DocumentoscopiaPolicy", "POLICY", 280, 320, policyId: p["DocumentoscopiaPolicy"], config: BureauCfg((b["Documentoscopia"], 60000, false, null))));
        var fidcT2 = fidcT.Where(t => !(t.From == "blacklist" && t.Result == "APPROVED")).ToList();
        fidcT2.AddRange(new[] { T("blacklist", "APPROVED", "documentos"), T("documentos", "APPROVED", "fim_aprovado"), T("documentos", "REJECTED", "fim_reprovado"), T("documentos", "PENDING", "analise_manual") });
        await Save(fidc, "FIDC - Medium Risk", "Análise de cedentes de risco médio", "FIDC", "Inclui documentoscopia", fidcSteps2, fidcT2);
        As(Bruno);
        await _approvals.SubmitAsync("WORKFLOW", fidc, new SubmitInput(null, "Inclui documentoscopia depois da blacklist (pedido do comitê de crédito)."));

        // Cartões Co-Branded: score com contingência no Boa Vista
        var card = await Create("Cartões Co-Branded", "Emissão de cartões em parceria", "cartoes_cobranded");
        await Save(card, "Cartões Co-Branded", "Emissão de cartões em parceria", "Cartões", "Primeira versão",
            new()
            {
                Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 280, 20, true, validations: cpf),
                Step("emailage", "EmailAgePolicy", "POLICY", 280, 120, policyId: p["EmailAgePolicy"], config: BureauCfg((b["EmailAge"], 3000, true, null))),
                Step("score", "ScoreSerasaPolicy", "POLICY", 280, 220, policyId: p["ScoreSerasaPolicy"], config: BureauCfg((b["Serasa Score"], 3000, true, b["Boa Vista Score"]))),
                Step("fim_aprovado", "Aprovado", "END", 280, 320, config: End("APPROVED")),
                Step("fim_reprovado", "Reprovado", "END", 560, 170, config: End("REJECTED")),
                Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 20, 220),
            },
            new()
            {
                T("valida_entrada", "VALID", "emailage"), T("valida_entrada", "INVALID", "fim_reprovado"),
                T("emailage", "APPROVED", "score"), T("emailage", "REJECTED", "fim_reprovado"), T("emailage", "PENDING", "analise_manual"),
                T("score", "APPROVED", "fim_aprovado"), T("score", "REJECTED", "fim_reprovado"), T("score", "PENDING", "analise_manual"), T("score", "ERROR", "analise_manual"),
            });
        await SubmitAndApprove("WORKFLOW", card, "Primeira versão", Carla);

        // Consórcios: bureau chamado direto (com caminho para falha) e Matchlist fixada na v1
        var cons = await Create("Consórcios", "Adesão a grupos de consórcio", "consorcios");
        var mlV1 = await _db.PolicyVersions.Where(v => v.PolicyId == p["MatchlistPolicy"] && v.VersionNumber == 1).Select(v => v.Id).FirstAsync();
        await Save(cons, "Consórcios", "Adesão a grupos de consórcio", "Consórcio", "Primeira versão",
            new()
            {
                Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 280, 20, true, validations: cnpj),
                Step("receita", "Receita Federal", "BUREAU_CALL", 280, 120, bureau: new BureauStepConfig(b["Receita Federal"], true, 604800, true, 4000, "Milissegundos")),
                Step("estelionato", "EstelionatarioPJPolicy", "POLICY", 280, 220, policyId: p["EstelionatarioPJPolicy"], config: BureauCfg((b["Receita Federal"], 4000, true, null))),
                Step("matchlist", "MatchlistPolicy", "POLICY", 280, 320, policyId: p["MatchlistPolicy"], mode: "PINNED", pinned: mlV1, config: BureauCfg((b["Matchlist"], 2000, true, null))),
                Step("fim_aprovado", "Aprovado", "END", 280, 420, config: End("APPROVED")),
                Step("fim_reprovado", "Reprovado", "END", 560, 270, config: End("REJECTED")),
                Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 20, 220),
            },
            new()
            {
                T("valida_entrada", "VALID", "receita"), T("valida_entrada", "INVALID", "fim_reprovado"),
                T("receita", "SUCCESS", "estelionato"), T("receita", "NOT_FOUND", "fim_reprovado"), T("receita", "TIMEOUT", "analise_manual"),
                T("receita", "ERROR", "analise_manual"), T("receita", "UNAVAILABLE", "analise_manual"),
                T("estelionato", "APPROVED", "matchlist"), T("estelionato", "REJECTED", "fim_reprovado"), T("estelionato", "PENDING", "analise_manual"),
                T("matchlist", "APPROVED", "fim_aprovado"), T("matchlist", "REJECTED", "fim_reprovado"), T("matchlist", "PENDING", "analise_manual"),
            });
        await SubmitAndApprove("WORKFLOW", cons, "Primeira versão", Carla);

        // Conta PF - Jornada Completa: políticas 01..06 em sequência, condição de parada e
        // uma política final que decide olhando o resultado das anteriores (context.Policies)
        var pf = await Create("Conta PF - Jornada Completa", "Exemplo completo: validação, 5 políticas em série com condição de parada e consolidação", "conta_pf_completa");
        var pfValid = new List<InputValidationInput>(cpf) { new("Valor informado", "input.Amount >= 0") };
        var pfSteps = new List<StepInput>
        {
            Step("valida_entrada", "Validação de entrada", "INPUT_VALIDATION", 300, 20, true, validations: pfValid),
            Step("p01_emailage", "01 · EmailAgePolicy", "POLICY", 300, 120, policyId: p["EmailAgePolicy"], config: BureauCfg((b["EmailAge"], 3000, true, null))),
            Step("p02_blacklist", "02 · BlacklistPolicy", "POLICY", 300, 220, policyId: p["BlacklistPolicy"], config: BureauCfg((b["Blacklist"], 2000, true, null))),
            Step("p03_matchlist", "03 · MatchlistPolicy", "POLICY", 300, 320, policyId: p["MatchlistPolicy"], config: BureauCfg((b["Matchlist"], 2000, true, null))),
            Step("p04_score", "04 · ScoreSerasaPolicy", "POLICY", 300, 420, policyId: p["ScoreSerasaPolicy"], config: BureauCfg((b["Serasa Score"], 3000, true, b["Boa Vista Score"]))),
            Step("p05_documentos", "05 · DocumentoscopiaPolicy", "POLICY", 300, 520, policyId: p["DocumentoscopiaPolicy"], config: BureauCfg((b["Documentoscopia"], 60000, false, null))),
            Step("p06_consolidacao", "06 · ConsolidacaoRiscoPolicy", "POLICY", 300, 620, policyId: p["ConsolidacaoRiscoPolicy"], config: BureauCfg((b["Serasa Score"], 3000, true, b["Boa Vista Score"]))),
            Step("fim_aprovado", "Aprovado", "END", 300, 740, config: End("APPROVED")),
            Step("fim_reprovado", "Reprovado", "END", 620, 620, config: End("REJECTED")),
            Step("analise_manual", "Análise manual", "MANUAL_ANALYSIS", 0, 740),
        };
        var pfT = new List<TransitionInput>
        {
            T("valida_entrada", "VALID", "p01_emailage"), T("valida_entrada", "INVALID", "fim_reprovado"),
            // "qualquer resultado" segue para a próxima: quem decide se para é a condição de parada
            T("p01_emailage", "*", "p02_blacklist"), T("p02_blacklist", "*", "p03_matchlist"), T("p03_matchlist", "*", "p04_score"),
            T("p04_score", "*", "p05_documentos"), T("p05_documentos", "*", "p06_consolidacao"),
            T("p06_consolidacao", "APPROVED", "fim_aprovado"), T("p06_consolidacao", "REJECTED", "fim_reprovado"),
            T("p06_consolidacao", "PENDING", "analise_manual"), T("p06_consolidacao", "ERROR", "analise_manual"),
        };
        As(Bruno);
        await _workflows.SaveDraftAsync(pf, new WorkflowDraftInput("Conta PF - Jornada Completa", "Exemplo completo: validação, 5 políticas em série com condição de parada e consolidação",
            "PF, exemplo, condição de parada", false, pfSteps, pfT, "Primeira versão: para na primeira reprovação",
            new JsonObject { ["mode"] = "FIRST_REJECT" }));
        await SubmitAndApprove("WORKFLOW", pf, "Primeira versão da jornada PF", Carla);
        As(Bruno);
        await _workflows.SaveDraftAsync(pf, new WorkflowDraftInput("Conta PF - Jornada Completa", "Exemplo completo: validação, 5 políticas em série com condição de parada e consolidação",
            "PF, exemplo, condição de parada", false, pfSteps, pfT, "Também para quando 3 políticas pedem análise",
            new JsonObject
            {
                ["mode"] = "CUSTOM", ["expression"] = "run.Rejected >= 1 || run.Pending >= 3", ["result"] = "CONSOLIDATED",
                ["description"] = "Para na primeira reprovação ou quando 3 políticas já pediram análise (não gasta com os bureaus seguintes)",
            }));
        await SubmitAndApprove("WORKFLOW", pf, "Três análises já mandam para o analista: economiza Documentoscopia", Carla);

        // Adquirência: Redirecionamento de Workflows (workflow de workflows). A primeira rota
        // verdadeira escolhe a jornada; nenhuma verdadeira = jornada padrão.
        var adq = await Create("Adquirência", "Escolhe a jornada pelo produto e valor", "adquirencia", "ROUTER");
        JsonObject Route(string name, string journey, int workflowId, JsonNode? tree = null, string? code = null) => new()
        {
            ["name"] = name, ["journey"] = journey, ["workflowId"] = workflowId,
            ["authoringMode"] = tree != null ? "BUILDER" : "CODE", ["conditionTree"] = tree, ["expression"] = code,
        };
        async Task SaveRouter(string note, params JsonObject[] routes)
        {
            As(Bruno);
            await _workflows.SaveDraftAsync(adq, new WorkflowDraftInput("Adquirência", "Escolhe a jornada pelo produto e valor", "Adquirência, redirecionamento", false,
                new() { Step("redirecionar", "Redirecionamento", "REDIRECT", 280, 40, true, config: new JsonObject { ["rules"] = new JsonArray(routes), ["defaultWorkflowId"] = card }) },
                new(), note));
        }
        await SaveRouter("Primeira versão",
            Route("PIX vai para FIDC", "Antecipação PIX", fidc, tree: G("AND", C("input.Product", "eq", "PIX"))),
            Route("Valor alto vai para PME", "Crédito PME", pme, tree: G("AND", C("input.Amount", "gt", "100000"))));
        await SubmitAndApprove("WORKFLOW", adq, "Primeira versão", Carla);
        await SaveRouter("Novas jornadas: conta PF e consórcio",
            Route("PIX vai para FIDC", "Antecipação PIX", fidc, tree: G("AND", C("input.Product", "eq", "PIX"))),
            Route("Valor alto vai para PME", "Crédito PME", pme, tree: G("AND", C("input.Amount", "gt", "100000"))),
            Route("Conta PF vai para a jornada completa", "Abertura de conta PF", pf, tree: G("AND", C("input.Product", "eq", "CONTA_PF"))),
            Route("Consórcio de empresa", "Consórcio PJ", cons, code: "input.Product == \"CONSORCIO\" && input.Company.Cnpj != null && input.Company.Cnpj.Length == 14"));
        await SubmitAndApprove("WORKFLOW", adq, "Inclui as jornadas de conta PF e consórcio PJ", Carla);

        // quem usa cada workflow
        var bindings = new (int Partner, int Workflow, string Mode, int? Timeout)[] { (1, pme, "BOTH", 8000), (2, fidc, "ASYNC", null), (3, card, "SYNC", 5000), (4, cons, "ASYNC", null), (5, adq, "BOTH", 6000) };
        foreach (var x in bindings)
            _db.WorkflowBindings.Add(new WorkflowBinding { PartnerId = x.Partner, WorkflowId = x.Workflow, ExecutionMode = x.Mode, SyncTimeoutMs = x.Timeout, Status = VersionStatus.Published, CreatedBy = Admin, ValidFrom = DateTime.UtcNow.AddDays(-90) });
        // o parceiro PME manda os pedidos de PIX para o FIDC (vínculo mais específico vence)
        _db.WorkflowBindings.Add(new WorkflowBinding { PartnerId = 1, Product = "PIX", WorkflowId = fidc, Precedence = 10, ExecutionMode = "ASYNC", Status = VersionStatus.Published, CreatedBy = Admin, ValidFrom = DateTime.UtcNow.AddDays(-30) });

        // webhooks de resposta (o segredo fica no Secrets Manager; aqui só a referência)
        _db.PartnerWebhooks.AddRange(
            new PartnerWebhook { PartnerId = 1, Url = "https://pme.exemplo.com/fraudsys/retorno", EventTypes = new[] { "DECISION", "MANUAL_ANALYSIS" }, AuthType = "HMAC", SecretRef = "arn:aws:secretsmanager:sa-east-1:000000000000:secret:mozart/pme-hmac" },
            new PartnerWebhook { PartnerId = 2, Url = "https://fidc.exemplo.com/webhooks/decisao", EventTypes = new[] { "DECISION" }, AuthType = "OAUTH2", SecretRef = "arn:aws:secretsmanager:sa-east-1:000000000000:secret:mozart/fidc-oauth", TimeoutMs = 8000 },
            new PartnerWebhook { PartnerId = 4, Url = "https://consorcio.exemplo.com/retorno", EventTypes = new[] { "DECISION", "REVERSAL" }, AuthType = "API_KEY", SecretRef = "arn:aws:secretsmanager:sa-east-1:000000000000:secret:mozart/consorcio-key", MaxRetries = 3 });
        // um client antigo revogado (troca de credencial)
        _db.PartnerApiClients.Add(new PartnerApiClient { PartnerId = 1, CognitoClientId = "cli-pme-antigo-teste", Description = "Credencial anterior (rotacionada)", Enabled = false, RevokedAt = DateTime.UtcNow.AddDays(-20), CreatedBy = Admin });
        // usuário convidado que ainda não entrou
        _db.Users.Add(new User { Name = "Diego Rocha", Email = "diego.rocha@exemplo.com", Status = "INVITED", CreatedBy = Admin });
        await _db.SaveChangesAsync();
        var diego = await _db.Users.Where(u => u.Email == "diego.rocha@exemplo.com").Select(u => u.UserId).FirstAsync();
        _db.UserRoles.Add(new UserRole { UserId = diego, RoleId = 2, GrantedBy = Admin });
        Audit.Log(_db, Admin, "USER", diego, "INVITED", new { Email = "diego.rocha@exemplo.com" });
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ helpers
    private async Task SubmitAndApprove(string type, int id, string justification, params int[] approvers)
    {
        As(type == "WORKFLOW" ? Bruno : Ana);
        var cr = await _approvals.SubmitAsync(type, id, new SubmitInput(null, justification));
        foreach (var a in approvers)
        {
            As(a);
            await _approvals.ReviewAsync(cr.Id, new ReviewInput("APPROVE", null));
        }
    }

    // Espalha as datas para o histórico não ficar todo no mesmo minuto (só no seed)
    private async Task BackdateAsync()
    {
        var tables = new[] { "BureauVersions", "PolicyVersions", "WorkflowVersions" };
        foreach (var t in tables) await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{t}\" DISABLE TRIGGER USER");
        foreach (var (t, fk) in new[] { ("BureauVersions", "BureauId"), ("PolicyVersions", "PolicyId"), ("WorkflowVersions", "WorkflowId") })
            await _db.Database.ExecuteSqlRawAsync($"""
                UPDATE "{t}" v SET
                  "CreatedAt"   = now() - make_interval(days => (m.maxv - v."VersionNumber") * 21 + 3, hours => v."Id" % 7),
                  "SubmittedAt" = CASE WHEN v."SubmittedAt" IS NULL THEN NULL ELSE now() - make_interval(days => (m.maxv - v."VersionNumber") * 21 + 2) END,
                  "PublishedAt" = CASE WHEN v."PublishedAt" IS NULL THEN NULL ELSE now() - make_interval(days => (m.maxv - v."VersionNumber") * 21 + 1) END,
                  "RetiredAt"   = CASE WHEN v."RetiredAt" IS NULL THEN NULL ELSE now() - make_interval(days => (m.maxv - v."VersionNumber") * 21 - 20) END
                FROM (SELECT "{fk}" AS k, max("VersionNumber") AS maxv FROM "{t}" GROUP BY "{fk}") m
                WHERE m.k = v."{fk}" AND v."Status" IN ('PUBLISHED','RETIRED')
                """);
        foreach (var t in tables) await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{t}\" ENABLE TRIGGER USER");
        await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "ChangeRequests" SET "RequestedAt" = now() - interval '5 hours' WHERE "Status" = 'OPEN';
            UPDATE "ChangeRequests" c SET "RequestedAt" = v."SubmittedAt", "PublishedAt" = v."PublishedAt"
              FROM "ChangeRequestItems" i JOIN "PolicyVersions" v ON v."Id" = i."VersionId"
              WHERE i."ChangeRequestId" = c."Id" AND i."EntityType" = 'POLICY' AND c."Status" = 'PUBLISHED';
            UPDATE "ChangeRequests" c SET "RequestedAt" = v."SubmittedAt", "PublishedAt" = v."PublishedAt"
              FROM "ChangeRequestItems" i JOIN "WorkflowVersions" v ON v."Id" = i."VersionId"
              WHERE i."ChangeRequestId" = c."Id" AND i."EntityType" = 'WORKFLOW' AND c."Status" = 'PUBLISHED';
            UPDATE "ChangeRequests" c SET "RequestedAt" = v."SubmittedAt", "PublishedAt" = v."PublishedAt"
              FROM "ChangeRequestItems" i JOIN "BureauVersions" v ON v."Id" = i."VersionId"
              WHERE i."ChangeRequestId" = c."Id" AND i."EntityType" = 'BUREAU' AND c."Status" = 'PUBLISHED';
            """);
    }
}
