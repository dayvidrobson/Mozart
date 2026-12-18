# Mozart v2: proposta de esquema

- [`esquema.html`](esquema.html): diagrama ER e explicação completa de cada domínio e tabela (abra no navegador).
- [`schema.sql`](schema.sql): DDL das 35 tabelas novas, validado no PostgreSQL 16.

## Decisões

| Tema | Decisão |
|---|---|
| Versionamento | Toda entidade configurável é dividida em identidade (`policy`, `workflow`, `step_type`…) e versões imutáveis (`*_version`), com o ciclo DRAFT → PENDING_APPROVAL → APPROVED → PUBLISHED → RETIRED. Um trigger bloqueia a edição fora de DRAFT. |
| Referências | Workflow aponta para `policy_version`. A transação grava `workflowVersionId` no primeiro evento. |
| Regras | **Embutidas na política**: linhas de `policy_version_rule` (com `rule_key` estável para o diff), sem tabela de regra própria e com um nível de versão só. Mudar uma regra cria uma nova versão da política. Regras de desvio e de validação de entrada ficam no nó do workflow; as de prioridade, em `priority_rule`. O construtor (árvore sobre `field_definition`, compilada no RulesEngine) é o mesmo para todas. `policy_version_field` dá a análise de impacto e `policy_test_case` testa a política inteira. |
| Workflow | Grafo em `workflow_version.definition` (JSONB), com nós INPUT_VALIDATION, VALIDATOR, POLICY, DECISION, PARALLEL/JOIN, SUB_WORKFLOW, MANUAL_REVIEW e END. A integridade referencial fica em `workflow_version_dependency`. |
| Customização | Template com `parameters_schema` e, por partner, `workflow_customization` + versões com `parameter_values`. O roteamento é feito por `workflow_binding` (partner, produto, canal). |
| Prioridade | Kafka com um tópico por faixa (`priority_tier`) em todas as etapas, decidida pelo Receiver via `priority_rule`. A faixa é fixa durante toda a requisição, a chave da mensagem é o `requestId`, os consumidores têm pesos 6/3/1 e o KEDA escala pelo lag. |
| 4 olhos | `change_request` agrupa itens publicados juntos. `change_request_review` tem `CHECK reviewer <> requested_by`. `approval_policy` define, por tipo, quantas aprovações e qual role. |
| Tipos de step | Cadastro `step_type` + `step_type_version` (schemas de configuração, entrada e saída, e resultados possíveis). O Maestro só segue o contrato `<executor>.commands.<faixa>` → `maestro.step-results`. Tipo novo = cadastro + executor, sem mudar o Maestro nem o front. |
| Resposta de step anterior | Contexto da execução (`$.input`, `$.steps.<nó>.output`) projetado dos eventos. Cada nó declara `inputs` com caminhos nesse contexto, validados no save contra o `output_schema` e a ordem do grafo. Respostas grandes vão para o S3. |
| Bureau por partner | `partner_bureau`: bureaus liberados, contrato (`PLATFORM` ou `PARTNER_OWN` com credencial própria), limites mensais (alerta ou bloqueio), overrides de cache e timeout. |
| Custo por bureau | `bureau_cost_table` + `bureau_cost_tier` (por chamada ou por faixa de volume, com mensalidade, franquia e vigência sem sobreposição), `bureau_usage_daily` alimentada pelos eventos, e `bureau_cost_month` para conciliar com a fatura. |
| Acesso | O Cognito autentica. A autorização fica em `app_user` / `role` / `permission` / `user_role`, gerida pela Crud API (`AdminCreateUser` / `AdminDisableUser`). Partners usam client credentials (`partner_api_client`). |
| Auditoria | `audit_log` para toda ação de configuração e de acesso. |

## Ordem sugerida

1. Base: usuários e Cognito, partners, versionamento, 4 olhos e auditoria.
2. Políticas com regras embutidas e construtor de regras.
3. Workflow em grafo (Maestro + editor).
4. Customização e roteamento.
5. Prioridade no Kafka (pode andar em paralelo desde a etapa 1).

## Perguntas em aberto

1. O que exatamente faz a reversão de workflow (`EnabledReversion`)?
2. Existem os conceitos de produto e canal, ou o roteamento é só por partner?
3. Três faixas de prioridade bastam? A prioridade é por partner, pelo conteúdo da requisição ou pelos dois?
4. Onde fica hoje a configuração de URL e autenticação do webhook?
5. Pessoas dos partners também vão entrar no front?
6. O custo do bureau é repassado ao partner (com margem)? O bureau cobra por tipo de consulta ou por chamada?
