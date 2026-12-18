# Mozart v2: proposta de esquema

- [`esquema.html`](esquema.html): diagrama ER e explicação completa de cada domínio e tabela (abra no navegador).
- [`schema.sql`](schema.sql): DDL das 30 tabelas novas, validado no PostgreSQL 16.

## Decisões

| Tema | Decisão |
|---|---|
| Versionamento | Toda entidade configurável é dividida em identidade (`rule`, `policy`, `workflow`) e versões imutáveis (`*_version`), com o ciclo DRAFT → PENDING_APPROVAL → APPROVED → PUBLISHED → RETIRED. Um trigger bloqueia a edição fora de DRAFT. |
| Referências | Política aponta para `rule_version` e workflow aponta para `policy_version`. A transação grava `workflowVersionId` no primeiro evento. |
| Construção de regras | Árvore de condições (`condition_tree`) sobre o catálogo `field_definition`. O backend gera a `expression` e compila no RulesEngine antes de salvar. `rule.kind` unifica as regras POLICY, REDIRECT, INPUT_VALIDATION e PRIORITY. |
| Workflow | Grafo em `workflow_version.definition` (JSONB), com nós INPUT_VALIDATION, VALIDATOR, POLICY, DECISION, PARALLEL/JOIN, SUB_WORKFLOW, MANUAL_REVIEW e END. A integridade referencial fica em `workflow_version_dependency`. |
| Customização | Template com `parameters_schema` e, por partner, `workflow_customization` + versões com `parameter_values`. O roteamento é feito por `workflow_binding` (partner, produto, canal). |
| Prioridade | Kafka com um tópico por faixa (`priority_tier`) em todas as etapas, decidida pelo Receiver via `priority_rule`. A faixa é fixa durante toda a requisição, a chave da mensagem é o `requestId`, os consumidores têm pesos 6/3/1 e o KEDA escala pelo lag. |
| 4 olhos | `change_request` agrupa itens publicados juntos. `change_request_review` tem `CHECK reviewer <> requested_by`. `approval_policy` define, por tipo, quantas aprovações e qual role. |
| Acesso | O Cognito autentica. A autorização fica em `app_user` / `role` / `permission` / `user_role`, gerida pela Crud API (`AdminCreateUser` / `AdminDisableUser`). Partners usam client credentials (`partner_api_client`). |
| Auditoria | `audit_log` para toda ação de configuração e de acesso. |

## Ordem sugerida

1. Base: usuários e Cognito, partners, versionamento, 4 olhos e auditoria.
2. Construtor de regras.
3. Workflow em grafo (Maestro + editor).
4. Customização e roteamento.
5. Prioridade no Kafka (pode andar em paralelo desde a etapa 1).

## Perguntas em aberto

1. O que exatamente faz a reversão de workflow (`EnabledReversion`)?
2. Existem os conceitos de produto e canal, ou o roteamento é só por partner?
3. Três faixas de prioridade bastam? A prioridade é por partner, pelo conteúdo da requisição ou pelos dois?
4. Onde fica hoje a configuração de URL e autenticação do webhook?
5. Pessoas dos partners também vão entrar no front?
