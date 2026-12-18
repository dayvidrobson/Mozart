# Mozart v2: proposta de esquema

Escopo: construção de regras, versionamento de regras, aprovação em 4 olhos, fila de prioridade, customização de workflow e construção de workflow.

DDL completo e validado no PostgreSQL 16: [`schema.sql`](schema.sql).

---

## 1. O que o modelo atual mostra (pelas fotos)

| Ponto | Hoje | Problema para as evoluções |
|---|---|---|
| Versão de regra | `Rules.Version` é uma coluna na própria regra | Editar sobrescreve. Não dá para saber o que rodou numa transação antiga nem voltar atrás. |
| Regras duplicadas | `Rules`, `RulesWorkflowRedirect` e `InputValidation` têm praticamente as mesmas colunas | Três construtores, três versionamentos, três fluxos de aprovação. |
| Política → regra | `RulesAssociatedInPolicys` aponta para a **regra**, não para uma versão dela | Mudar uma regra muda todas as políticas publicadas que a usam, sem aprovação. |
| Versão de política | `PolicyVersions` guarda `Rules`/`Bureaus` como texto | É um bom começo (snapshot), mas sem integridade referencial. |
| Workflow | `Steps` é uma lista linear (`Position` + `ActionResultSuccess`) | Não tem desvio, paralelismo nem caminho de erro. Redirect, análise manual (`ManualAnalysis` booleano) e validação de entrada ficam em tabelas à parte. |
| Bureau no workflow | `ConfigurationBureaus` (cache/timeout por workflow) | É configuração de um passo do fluxo, mas fica fora do fluxo. |
| Aprovação/auditoria | Só `PublishedBy`/`CreatedBy` em `PolicyVersions` | Não existe quem aprovou, nem trilha de auditoria. |

## 2. Princípios do desenho

1. **Identidade × versão.** Toda entidade configurável vira dois registros: a identidade (`rule`, `policy`, `workflow`), com código estável, e as versões (`*_version`), com o conteúdo.
2. **Versão publicada é imutável.** Isso é garantido por trigger no banco, não só pela aplicação. Para mudar algo, cria-se uma nova versão.
3. **Referências fixam versões.** Política aponta para `rule_version`, e workflow aponta para `policy_version`. O que foi publicado e aprovado é exatamente o que roda.
4. **Toda publicação passa por um pedido de mudança** (`change_request`) com aprovação de outra pessoa.
5. **A transação registra as versões que usou.** O evento no DynamoDB/Kafka grava `workflowVersionId`, o que permite reproduzir e auditar qualquer decisão. Isso combina diretamente com o event sourcing que vocês já têm.

Ciclo de vida, comum a todas as versões:

```
DRAFT ──enviar──► PENDING_APPROVAL ──aprovar──► APPROVED ──publicar (agora ou agendado)──► PUBLISHED ──► RETIRED
  ▲                    │
  └─pedir ajustes──────┤
                       └─rejeitar──► REJECTED
```

Cada entidade tem no máximo **uma** versão em andamento (`DRAFT`, `PENDING_APPROVAL` ou `APPROVED`), garantido por índice único parcial.

## 3. Visão geral

```
                    field_definition (catálogo de campos: input, bureau, contexto)
                           │ usado por
                           ▼
rule ──1:N── rule_version ──N:N── rule_version_field         rule_test_case
                  ▲
                  │ (posição)
policy ──1:N── policy_version ──► policy_version_rule
                  ▲          └──► policy_version_bureau ──► "Bureaus"
                  │
workflow ──1:N── workflow_version (definition = grafo JSON) ──► workflow_version_dependency
   │                  ▲                                             (policy/rule/bureau/fila)
   │                  │
   └── workflow_customization ──1:N── workflow_customization_version (parameter_values)
   │
   └── workflow_binding (cliente + produto + canal ──► workflow/customização)

review_queue ──► review_queue_priority_rule ──► rule_version (kind = PRIORITY)
             └─► review_queue_member

change_request ──► change_request_item (qualquer versão)    approval_policy (por tipo de entidade)
               └─► change_request_review (reviewer ≠ requester)
audit_log
```

## 4. Como cada evolução é atendida

### 4.1 Construção de regras

- **Catálogo de campos (`field_definition`)**: lista tudo que uma regra pode ler, com tipo, origem (`INPUT`, `BUREAU`, `CONTEXT`, `COMPUTED`), caminho no JSON e nome do `RuleParameter` no RulesEngine. O front monta os combos a partir dele. Ele evolui o `BureauInputs`.
- **A fonte da verdade é uma árvore de condições (`condition_tree`)**, não a string. O front edita a árvore, e o backend gera a `expression` (lambda do RulesEngine) e **compila com o próprio RulesEngine** antes de salvar. Assim, uma regra salva nunca está quebrada.
- Quem preferir pode usar um modo "avançado", que edita a expressão direto. Nesse caso `condition_tree` guarda `{"raw": true}`.
- **`rule_version_field`** registra quais campos cada versão usa. Isso dá a análise de impacto: "se o bureau X mudar o score, quais regras quebram?".
- **`rule_test_case`**: casos de teste com entrada e resultado esperado. Eles rodam ao salvar e ao enviar para aprovação, e o resultado vai junto do pedido (`change_request.test_report`).

Exemplo de `condition_tree`:

```json
{
  "op": "AND",
  "children": [
    { "field": "input.customer.income", "operator": "GTE", "value": 2500 },
    { "op": "OR", "children": [
      { "field": "bureau.serasa.score", "operator": "GTE", "value": 600 },
      { "field": "input.customer.isClient", "operator": "EQ", "value": true }
    ]}
  ]
}
```

Isso gera: `input.customer.income >= 2500 AND (serasa.score >= 600 OR input.customer.isClient == true)`.

`rule.kind` unifica os tipos: `POLICY` (Core), `REDIRECT` (desvio de workflow), `INPUT_VALIDATION` e `PRIORITY` (fila). É um construtor só para todos.

### 4.2 Versionamento de regras

- `rule_version`, `policy_version`, `workflow_version` e `workflow_customization_version` seguem o mesmo padrão: `version_number`, `status`, `based_on_version_id`, `change_note`, criado/enviado/publicado por e quando.
- Um trigger (`forbid_content_change_after_draft`) bloqueia UPDATE e DELETE de conteúdo quando a versão não está em `DRAFT`.
- `current_version_id` na identidade aponta para a versão publicada vigente. **Rollback** é publicar de novo uma versão anterior, criando uma nova versão com `based_on_version_id` apontando para ela, e isso também passa por aprovação.
- O diff entre versões é calculado no envio e guardado em `change_request_item.diff`, para o aprovador ver exatamente o que mudou.
- `policy_version.compiled_definition` guarda o JSON do RulesEngine montado na publicação. O Core carrega esse JSON pronto, sem fazer joins em tempo de execução.

### 4.3 Aprovação em 4 olhos

- **`change_request`** agrupa um ou mais itens (`change_request_item`). Por exemplo: uma regra nova, a política que a usa e o workflow que usa a política, aprovados e **publicados juntos, numa transação só**.
- **`change_request_review`** registra uma decisão por pessoa. Duas travas ficam no banco:
  - `CHECK (reviewer <> requested_by)`: quem pede não aprova;
  - trigger que impede forjar o `requested_by`.
- Também é preciso verificar **na aplicação** que o aprovador não é autor de nenhuma versão do pedido (`created_by`), porque uma pessoa pode ter editado e outra enviado.
- **`approval_policy`** define, por tipo de entidade, quantas aprovações são exigidas, qual role aprova e se os testes precisam passar. Por exemplo: regra com 1 aprovação, workflow em produção com 2.
- Publicação agendada: `scheduled_publish_at`. Um job publica quando chega a hora.
- Ao publicar, a Crud API emite o evento `ConfigurationPublished` no Kafka, e Maestro, Core e Send Validator invalidam o cache.
- `audit_log` registra todas as ações.

### 4.4 Fila de prioridade (análise manual / Condicional)

> Estou assumindo que é a fila de **análise manual**. Se for prioridade de **processamento** no Kafka, veja a nota no fim desta seção.

**Configuração (PostgreSQL)**:
- `review_queue` define SLA, *aging* (quanto a prioridade sobe por hora de espera) e lease (por quanto tempo o analista "segura" o caso).
- `review_queue_priority_rule` é uma lista ordenada de regras `kind = PRIORITY`, avaliadas com o **mesmo RulesEngine**. A primeira que bate define a prioridade (de 0 a 999). Exemplo: "valor > 50 mil → 900"; "cliente VIP → 800"; padrão 100.
- `review_queue_member` define quem atende cada fila (analista ou supervisor).

**Casos (DynamoDB, que é transacional)**: tabela `ManualReviewCase`.

| Atributo | Exemplo |
|---|---|
| `PK` | `CASE#<caseId>` |
| `SK` | `META` |
| `status` | `PENDING` / `IN_REVIEW` / `DECIDED` |
| `GSI1PK` | `QUEUE#<queueId>#PENDING` (só existe enquanto o caso está pendente, ou seja, um índice esparso) |
| `GSI1SK` | `<999-prioridade, 3 dígitos>#<slaDueAt ISO>#<caseId>` |
| `assignee`, `leaseUntil`, `version` | controle de concorrência |

- **Pegar o próximo caso**: `Query` no GSI1, ordenado de forma crescente (como a prioridade está invertida, o mais urgente vem primeiro e, entre iguais, o SLA mais próximo), com `Limit 5`. Em seguida, `UpdateItem` com `ConditionExpression status = PENDING AND version = :v`, que muda para `IN_REVIEW`, remove `GSI1PK` e grava `assignee` e `leaseUntil`. Se outro analista pegou o caso antes, tenta o próximo.
- **Lease vencido** (o analista fechou a tela): um job devolve o caso para `PENDING`.
- **Aging e escalonamento de SLA**: um job periódico recalcula o `GSI1SK` dos casos pendentes.
- Cada transição gera evento no Kafka (`ManualReviewCaseCreated`, `Assigned`, `Released`, `Decided`). O Condicional devolve a decisão ao Maestro por evento, como já acontece hoje.

**Se for prioridade no Kafka**: o Kafka não tem fila de prioridade nativa. O padrão é ter tópicos por faixa (`requests.high`, `requests.normal`, `requests.low`), com o Receiver classificando a requisição pela mesma regra `PRIORITY` e o consumidor drenando com peso (por exemplo, 6:3:1) ou com pausa/retomada das partições de baixa prioridade quando a fila alta tem lag.

### 4.5 Construção de workflow

O workflow deixa de ser uma lista (`Steps`) e passa a ser um **grafo** armazenado em `workflow_version.definition` (JSONB). Tudo que hoje fica espalhado vira nó:

| Tipo de nó | Substitui | Executado por |
|---|---|---|
| `INPUT_VALIDATION` | `InputValidation` | Maestro/Receiver |
| `VALIDATOR` (sync/async, cache, timeout) | `ConfigurationBureaus` + bureaus | Send Validator |
| `POLICY` | `Steps.PolicyId` | Core |
| `DECISION` (regras `REDIRECT`) | `WorkflowRedirect` + `RulesAssociatedInWorkflowRedirect` | Maestro |
| `MANUAL_REVIEW` (fila) | `Workflow.ManualAnalysis` | Condicional |
| `PARALLEL` / `JOIN` | (não existe hoje) | Maestro |
| `SUB_WORKFLOW` | (não existe hoje) | Maestro |
| `END` (resultado final) | `ActionResultSuccess` | Webhook |

As arestas ligam o resultado de um nó (`APPROVED`, `REJECTED`, `PENDING`, `ERROR`, `TIMEOUT` ou um evento de regra) ao próximo nó.

```json
{
  "schemaVersion": 1,
  "start": "valida_entrada",
  "nodes": [
    { "key": "valida_entrada", "type": "INPUT_VALIDATION", "ruleVersionIds": [101, 102] },
    { "key": "bureaus", "type": "PARALLEL", "branches": ["serasa", "boavista"], "join": "junta" },
    { "key": "serasa", "type": "VALIDATOR", "bureauId": 1, "mode": "SYNC",
      "timeout": { "enabled": true, "ms": 3000 }, "cache": { "enabled": true, "ttlMinutes": 1440 } },
    { "key": "boavista", "type": "VALIDATOR", "bureauId": 2, "mode": "ASYNC",
      "timeout": { "enabled": true, "ms": 60000 } },
    { "key": "junta", "type": "JOIN", "policy": "ALL" },
    { "key": "politica_credito", "type": "POLICY", "policyVersionId": 55 },
    { "key": "analise", "type": "MANUAL_REVIEW", "queueId": 3 },
    { "key": "aprovado", "type": "END", "result": "APPROVED" },
    { "key": "reprovado", "type": "END", "result": "REJECTED" }
  ],
  "edges": [
    { "from": "valida_entrada", "on": "APPROVED", "to": "bureaus" },
    { "from": "valida_entrada", "on": "REJECTED", "to": "reprovado" },
    { "from": "junta", "on": "*", "to": "politica_credito" },
    { "from": "politica_credito", "on": "APPROVED", "to": "aprovado" },
    { "from": "politica_credito", "on": "REJECTED", "to": "reprovado" },
    { "from": "politica_credito", "on": "PENDING", "to": "analise" },
    { "from": "analise", "on": "APPROVED", "to": "aprovado" },
    { "from": "analise", "on": "REJECTED", "to": "reprovado" }
  ]
}
```

- **Por que JSONB em vez de tabelas de nós e arestas?** A versão é imutável e lida inteira, tanto pelo editor quanto pelo Maestro. Um documento só é mais simples de salvar, comparar (diff), validar e carregar. A integridade referencial que o JSON não dá fica com **`workflow_version_dependency`**, preenchida a cada save a partir dos nós.
- Validação no save, com JSON Schema mais regras de grafo: um único `start`, todo nó alcançável, todo nó não-`END` com saída para cada resultado possível, nenhum ciclo (a não ser que vocês queiram retry explícito), e referências apenas a versões `PUBLISHED` ou incluídas no mesmo pedido de mudança.
- `layout` guarda a posição visual dos nós no editor, separada da lógica. Mover uma caixa no editor não gera diff de lógica.
- Para o editor visual em Angular: **Foblex Flow** ou **ngx-vflow** (os dois são editores de nós e arestas, nativos de Angular).

### 4.6 Customização de workflow

Proposta em dois níveis:

1. **Template + parâmetros.** Um workflow com `is_template = true` expõe pontos customizáveis em `parameters_schema` (JSON Schema): por exemplo, liga ou desliga a análise manual, qual política usar no slot "crédito", um limite de valor, quais bureaus. Cada cliente tem uma `workflow_customization` com versões (`parameter_values`) que também passam por aprovação. Na definição, os nós referenciam parâmetros, por exemplo `"policyVersionId": "{{params.politicaCredito}}"`.
   O template evolui e as customizações herdam: a customização fixa a versão do template (`workflow_version_id`), e para migrar para um template novo basta criar uma nova versão de customização.
2. **Roteamento (`workflow_binding`).** Define qual workflow (e qual customização) roda para cada cliente, produto e canal, com vigência (`valid_from`/`valid_to`) e `precedence`. O Receiver/Maestro resolve uma vez e grava `workflowVersionId` e `customizationVersionId` no primeiro evento da transação.

Se um cliente precisa de um fluxo realmente diferente, ele ganha um workflow próprio, sem template. Não vale a pena tentar parametrizar tudo.

## 5. Impacto nos serviços

| Serviço | Mudança |
|---|---|
| **Crud API** | Endpoints de versão (criar rascunho, enviar, aprovar, rejeitar, publicar, diff, testar regra), catálogo de campos, filas, roteamento. Gera `expression` e `compiled_definition`. Emite `ConfigurationPublished`. |
| **Receiver** | Resolve `workflow_binding` (com cache) e grava as versões no evento inicial. |
| **Maestro** | Passa a interpretar o grafo em vez da lista de steps. Estado do token de execução por nó, PARALLEL/JOIN, timeouts. Carrega a versão fixada na transação, não a "atual". |
| **Core** | Carrega `policy_version.compiled_definition` por id (cache imutável: a versão nunca muda). |
| **Send Validator** | Recebe a configuração de cache/timeout do nó, em vez de `ConfigurationBureaus`. |
| **Condicional** | Fila no DynamoDB com prioridade, lease e SLA. Calcula a prioridade com as regras `PRIORITY`. |
| **Front Angular** | Construtor de regras (árvore), editor de grafo, tela de diff e aprovação, tela da fila do analista. |

Como versões publicadas nunca mudam, o cache por `versionId` **não precisa de invalidação**. Só o ponteiro "versão atual" e o roteamento precisam ser invalidados pelo evento.

## 6. Migração do modelo atual

1. `Rules`, `RulesWorkflowRedirect` e `InputValidation` viram `rule` (com o `kind` correspondente) mais `rule_version` v1 `PUBLISHED`. A `condition_tree` fica como `{"raw": true}` até alguém abrir a regra no construtor novo.
2. `Policy` + `PolicyVersions` + `RulesAssociatedInPolicys` viram `policy` + `policy_version`, com `policy_version_rule` apontando para as v1 das regras.
3. `Workflow` + `Steps` + `ConfigurationBureaus` + `WorkflowRedirect` + `ManualAnalysis` viram `workflow` + `workflow_version` v1, com o grafo gerado de forma linear (equivalente ao comportamento atual).
4. Os bindings são gerados a partir do vínculo atual entre cliente e workflow.
5. O Maestro roda os dois modelos em paralelo por um período (flag por workflow), comparando os resultados (*shadow mode*) antes de virar a chave.

## 7. Ordem sugerida

1. **Versionamento + 4 olhos + auditoria.** É a base: todo o resto publica por esse caminho.
2. **Construção de regras** (catálogo, árvore, testes).
3. **Construção de workflow** (grafo no Maestro + editor). É a maior mudança.
4. **Customização + roteamento.**
5. **Fila de prioridade.** É bem independente e pode andar em paralelo desde o passo 1.

## 8. Perguntas em aberto

1. A fila de prioridade é a da **análise manual**, de **processamento no Kafka**, ou as duas?
2. Customização é **por cliente**? Existe também produto ou canal? Já existe uma tabela de clientes?
3. 4 olhos: quem aprova (roles)? Qual o IdP (Keycloak, Azure AD, Cognito)? A regra vale para tudo ou só para produção?
4. Workflow: vocês precisam de **paralelismo** (bureaus ao mesmo tempo) e de **sub-workflow**? Pode haver ciclo (retry)?
5. O `EnabledReversion` do workflow é o quê, exatamente? Desfazer uma decisão já enviada?
6. Existem ambientes (homologação → produção) com promoção de configuração entre eles? Isso muda o desenho do `change_request`.
