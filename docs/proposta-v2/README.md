# Mozart v2: proposta de esquema

- [`esquema.html`](esquema.html): diagrama ER e explicação completa de cada domínio e tabela (abra no navegador).
- [`schema.sql`](schema.sql): DDL do modelo-alvo, validado no PostgreSQL 16. São 46 tabelas: 11 alteradas, 1 mantida e 34 novas. Saem 3 tabelas.

## Nomes

Os nomes seguem o modelo atual (EF Core, PascalCase, as mesmas colunas). Sempre que deu, a tabela existente foi **alterada** em vez de substituída:

| Situação | Tabelas |
|---|---|
| Mantida | `BureauCategories` |
| Alteradas | `Bureaus`, `Policy`, `PolicyVersions`, `Rules`, `BureausAssociatedInPolicys`, `Workflow`, `Steps`, `ConfigurationBureaus`, `InputValidation`, `WorkflowRedirect`, `RulesWorkflowRedirect` |
| Removidas | `RulesAssociatedInPolicys` e `RulesAssociatedInWorkflowRedirect` (a regra passa a pertencer à versão), `BureauInputs` (vira `FieldDefinitions`) |

No `schema.sql`, a marca `[nova]` aponta as colunas novas de uma tabela que já existe.

## Decisões

| Tema | Decisão |
|---|---|
| Versionamento | Identidade (`Policy`, `Workflow`, `StepTypes`, `WorkflowCustomizations`) + versões imutáveis (`PolicyVersions`, `WorkflowVersions`…), com o ciclo DRAFT → PENDING_APPROVAL → APPROVED → PUBLISHED → RETIRED. Triggers bloqueiam a edição da versão e das tabelas-filhas (`Rules`, `Steps`, `ConfigurationBureaus`…) fora de DRAFT. A identidade guarda `CurrentVersionId`. |
| Rollback | Voltar = publicar uma nova versão com o conteúdo de uma antiga, por um `ChangeRequests` com `Kind = 'ROLLBACK'` (`ApprovalPolicies.RollbackMinApprovals`, que pode ser 0). Vale também para bureaus: `BureauVersions` (endpoint, credencial, contrato da resposta; sempre a versão corrente, então o rollback vale na hora para todos os fluxos) e `PartnerBureauVersions` (os `BureausAssociatedInPartners` de cada partner). `Bureaus.Enabled` é a chave de emergência, sem aprovação. O preço (`BureauCosts`) não volta no lugar: ganha uma nova vigência. O que não tem versão usa `ChangeRequestItems.Before`/`After`. |
| Fluxo síncrono | Mesmo pipeline Kafka, com o Receiver segurando a conexão (`Prefer: wait=N`). A faixa `REALTIME` (`PriorityTiers.ReservedForSync`) tem consumidores dedicados, e a resposta volta por `receiver.replies`, na partição do pod. Responde no `END`, ou com `PENDING` num step que não roda síncrono (`StepTypeVersions.SupportsSync`, `BureauVersions.CallMode`), ou ao estourar `WorkflowBindings.SyncTimeoutMs` (202 + webhook). `WorkflowVersions.SyncSupport` e `MaxSyncLatencyMs` são calculados no envio. |
| Snapshots | Ao submeter, a versão gera o que os serviços leem: `PolicyVersions.Rules`/`Bureaus` (Core) e `WorkflowVersions.Definition` (Maestro). Como não mudam mais, ficam em cache por `Id`. A transação grava `workflowVersionId` no primeiro evento. |
| Regras | **Embutidas na política**: `Rules.PolicyVersionId` + `RuleKey` estável para o diff. `ConditionTree` é o que o construtor edita, e `Expression` é gerada e compilada no RulesEngine. O mesmo construtor serve `InputValidation`, `RulesWorkflowRedirect` e `PriorityRules`. `PolicyVersionFields` dá a análise de impacto e `PolicyTestCases` testa a política inteira. |
| Política em vários workflows | `Steps.PolicyId` continua e ganha `VersionMode`. Com `FOLLOW_CURRENT` (padrão), o step usa `Policy.CurrentVersionId`: publicar ou voltar a política vale para todos esses workflows de uma vez. Com `PINNED`, fixa `Steps.PolicyVersionId` (FK composta garante que é da mesma política). O pedido lista os workflows afetados, roda os testes de cada um e confere a compatibilidade. A transação resolve as versões no início e grava no primeiro evento. `SUB_WORKFLOW` segue o mesmo padrão. |
| Motores de regra | `RuleEngines` (uma linha por motor e versão da biblioteca: RulesEngine, Roslyn…), escolhido por `PolicyVersions.RuleEngineId`. No Roslyn, a política é compilada no envio (`CompiledArtifactRef`), carregada num `AssemblyLoadContext` descartável, com APIs restritas e tempo máximo. `ContentHash` deixa o rollback reaproveitar o compilado. |
| Visão em código | Regras: `Rules.AuthoringMode` = `BUILDER` (a árvore manda, o código é gerado) ou `CODE` (escrita no Monaco, com autocomplete e diagnósticos do compilador). Workflow: editor visual e o mesmo DRAFT em JSON/YAML no formato de `Definition`, com ida e volta para as tabelas; `Layout` fica separado. |
| Bureaus em cascata | `BUREAU_CALL` com `Outcomes` SUCCESS, NOT_FOUND, ERROR, TIMEOUT e UNAVAILABLE, e uma seta por resultado: contingência, cascata por custo (via `REDIRECT`), complemento e corrida (`PARALLEL` + `JOIN` ANY). |
| Workflow | Grafo com as tabelas atuais: `Steps` por `WorkflowVersionId` (com `StepKey`, `StepTypeVersionId`, `IsStart`, `Config`, `Inputs`) e `StepTransitions` (`FromStepId`, `ActionResult`, `ToStepId`) no lugar de `ActionResultSuccess`. `ConfigurationBureaus`, `InputValidation` e `WorkflowRedirect` passam a pendurar no step. Há passos em paralelo (PARALLEL/JOIN), sub-workflows e passos em série. |
| Tipos de step | `StepTypes` + `StepTypeVersions` (`ConfigSchema`, `InputSchema`, `OutputSchema`, `Outcomes`). O Maestro só segue o contrato `<Executor>.commands.<faixa>` → `maestro.step-results`. Um tipo novo é cadastro + executor, sem mudar o Maestro nem o front. |
| Resposta de step anterior | Contexto `$.Input` e `$.Steps.<StepKey>.Output`, declarado em `Steps.Inputs` e validado no save contra o `OutputSchema` e a ordem do grafo. Respostas grandes vão para o S3. |
| Customização | `Workflow.IsTemplate` + `WorkflowVersions.ParametersSchema`. Por partner: `WorkflowCustomizations` + versões com `ParameterValues`. O roteamento é feito por `WorkflowBindings` (partner, produto, canal). |
| Bureau por partner | `BureausAssociatedInPartners`: bureaus liberados, contrato `PLATFORM` ou `PARTNER_OWN` (credencial própria), limites mensais com alerta ou bloqueio, e overrides de cache e timeout. |
| Custo por bureau | `BureauCosts` + `BureauCostTiers` (por chamada ou por faixa, com mensalidade, franquia e vigência sem sobreposição), `BureauUsageDaily` alimentada pelos eventos, e `BureauCostMonthly` para conciliar com a fatura. |
| Prioridade | Kafka com um tópico por faixa (`PriorityTiers`) em todas as etapas, decidida pelo Receiver via `PriorityRules`. A faixa é fixa durante toda a requisição, os consumidores têm pesos 6/3/1 e o KEDA escala pelo lag. |
| 4 olhos | `ChangeRequests` agrupa os itens publicados juntos (`ChangeRequestItems`). `ChangeRequestReviews` tem `CHECK "Reviewer" <> "RequestedBy"`. `ApprovalPolicies` define, por tipo, quantas aprovações são necessárias e qual role aprova. |
| Acesso | O Cognito autentica. A autorização fica em `Users`, `Roles`, `Permissions`, `RolePermissions` e `UserRoles`, geridas pela Crud API. Partners usam client credentials (`PartnerApiClients`). |
| Auditoria | `AuditLogs` para toda ação de configuração e de acesso. |

## Ordem sugerida

1. Base: `Users` e Cognito, `Partners`, versionamento, 4 olhos e auditoria.
2. Políticas com regras embutidas e o construtor de regras.
3. Workflow em grafo (Maestro + editor).
4. Customização e roteamento.
5. Bureaus versionados, bureaus por partner e custo.
6. Prioridade no Kafka (pode andar em paralelo desde a etapa 1).
7. Fluxo síncrono (as colunas já nascem na etapa 1).

## Perguntas em aberto

1. Hoje o Core lê `PolicyVersions.Rules` ou monta as regras a partir de `RulesAssociatedInPolicys`?
2. O que `CreatedBy` e `PublishedBy` guardam hoje (e-mail, sub do Cognito)?
3. Quais valores o enum `BureauInputs.Type` tem?
4. O que significam `TimeUnit`, `TimeMeasurement` e `UseCacheTimeout` em `ConfigurationBureaus`?
5. O que exatamente faz a reversão de workflow (`EnabledReversion`)?
6. Com que frequência a mesma regra é usada em várias políticas?
7. Existem os conceitos de produto e canal, ou o roteamento é só por partner?
8. O custo do bureau é repassado ao partner (com margem)?
9. Pessoas dos partners também vão entrar no front?
10. "Rollback de bureau" é voltar a configuração ou desfazer algo na transação (estornar ou ignorar uma consulta já feita)?
11. Onde está hoje a configuração da integração com cada bureau (endpoint, credencial, mapeamento)?
12. Quem vai poder escrever regras em C# (Roslyn)?
13. Quais bureaus em cascata vocês querem hoje, e por qual critério?
14. Síncrono: quanto tempo os partners aceitam esperar? Tem API Gateway na frente do Receiver?
