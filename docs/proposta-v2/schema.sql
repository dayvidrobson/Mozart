-- =============================================================================
-- Mozart v2: proposta de esquema de configuração (PostgreSQL)
--
-- Cobre: construção de regras, versionamento, aprovação em 4 olhos,
--        fila de prioridade (configuração), construção e customização de workflow.
--
-- Convenções:
--   * snake_case aqui para facilitar a leitura. Se vocês usam o padrão do EF Core
--     ("PascalCase" entre aspas), basta mapear com HasColumnName/ToTable ou usar
--     UseSnakeCaseNamingConvention (EFCore.NamingConventions).
--   * Status em text + CHECK em vez de ENUM do Postgres: é mais fácil de evoluir
--     e de mapear no EF Core.
--   * Tabelas já existentes referenciadas aqui: "Bureaus" e uma tabela de clientes
--     (client). Ajuste os nomes se forem diferentes.
-- =============================================================================

-- -----------------------------------------------------------------------------
-- 0. Infra: imutabilidade de versões
--    Uma versão só pode ter o conteúdo alterado enquanto está em DRAFT.
--    Depois disso só os campos de ciclo de vida mudam.
-- -----------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION forbid_content_change_after_draft() RETURNS trigger AS $$
DECLARE
    lifecycle_cols text[] := ARRAY['status','submitted_at','published_by','published_at','retired_at','updated_at'];
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status <> 'DRAFT' THEN
            RAISE EXCEPTION 'Versão %.% está em % e não pode ser apagada', TG_TABLE_NAME, OLD.id, OLD.status;
        END IF;
        RETURN OLD;
    END IF;

    IF OLD.status <> 'DRAFT'
       AND (to_jsonb(OLD) - lifecycle_cols) IS DISTINCT FROM (to_jsonb(NEW) - lifecycle_cols) THEN
        RAISE EXCEPTION 'Versão %.% está em %: o conteúdo é imutável. Crie uma nova versão.',
            TG_TABLE_NAME, OLD.id, OLD.status;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

-- Ciclo de vida comum a todas as versões:
--   DRAFT -> PENDING_APPROVAL -> APPROVED -> PUBLISHED -> RETIRED
--                 |  (REQUEST_CHANGES) -> DRAFT
--                 '-> REJECTED
-- "APPROVED" existe para permitir publicação agendada (scheduled_publish_at).

-- -----------------------------------------------------------------------------
-- 1. Catálogo de campos (base do construtor de regras)
--    Tudo que uma regra pode ler: payload de entrada, retorno de bureau,
--    contexto da execução ou campo calculado. Evolui o "BureauInputs".
-- -----------------------------------------------------------------------------
CREATE TABLE field_definition (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    key             text        NOT NULL UNIQUE,          -- ex.: 'bureau.serasa.score', 'input.customer.income'
    name            text        NOT NULL,
    description     text,
    data_type       text        NOT NULL CHECK (data_type IN ('STRING','NUMBER','INTEGER','BOOLEAN','DATE','DATETIME','LIST','OBJECT')),
    source          text        NOT NULL CHECK (source IN ('INPUT','BUREAU','CONTEXT','COMPUTED')),
    bureau_id       bigint      REFERENCES "Bureaus"("Id"),
    json_path       text        NOT NULL,                 -- onde o valor está no fato que vai para o RulesEngine
    rule_param_name text        NOT NULL,                 -- nome do RuleParameter no RulesEngine (ex.: 'input', 'serasa')
    allowed_values  jsonb,                                -- domínio p/ combos no front (opcional)
    enabled         boolean     NOT NULL DEFAULT true,
    created_at      timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    CHECK ((source = 'BUREAU') = (bureau_id IS NOT NULL))
);

-- -----------------------------------------------------------------------------
-- 2. Regras (identidade + versões imutáveis)
--    Unifica Rules, RulesWorkflowRedirect e InputValidation, que hoje têm as
--    mesmas colunas em tabelas separadas.
-- -----------------------------------------------------------------------------
CREATE TABLE rule (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,       -- identificador estável, ex.: 'RENDA_MINIMA'
    name               text        NOT NULL,
    description        text,
    kind               text        NOT NULL CHECK (kind IN ('POLICY','REDIRECT','INPUT_VALIDATION','PRIORITY')),
    tags               text[]      NOT NULL DEFAULT '{}',
    current_version_id bigint,                            -- última versão PUBLISHED (FK adicionada abaixo)
    created_by         text        NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    archived_at        timestamptz
);

CREATE TABLE rule_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    rule_id             bigint      NOT NULL REFERENCES rule(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    -- Construtor: árvore de condições editada no front (fonte da verdade)
    condition_tree      jsonb       NOT NULL,
    -- Gerada a partir da árvore no backend e validada compilando no RulesEngine
    expression          text        NOT NULL,
    success_event       text,
    error_type          text,
    error_message       text,
    actions             jsonb,                            -- OnSuccess/OnFailure do RulesEngine, se usarem
    change_note         text,                             -- "o que mudou e por quê"
    based_on_version_id bigint      REFERENCES rule_version(id),
    created_by          text        NOT NULL,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        text,
    published_at        timestamptz,
    retired_at          timestamptz,
    UNIQUE (rule_id, version_number)
);
-- No máximo uma versão "em andamento" por regra
CREATE UNIQUE INDEX ux_rule_version_in_flight ON rule_version(rule_id)
    WHERE status IN ('DRAFT','PENDING_APPROVAL','APPROVED');
CREATE TRIGGER trg_rule_version_immutable BEFORE UPDATE OR DELETE ON rule_version
    FOR EACH ROW EXECUTE FUNCTION forbid_content_change_after_draft();

ALTER TABLE rule ADD CONSTRAINT fk_rule_current_version
    FOREIGN KEY (current_version_id) REFERENCES rule_version(id);

-- Campos que cada versão usa: análise de impacto ("quem usa o score do Serasa?")
CREATE TABLE rule_version_field (
    rule_version_id bigint NOT NULL REFERENCES rule_version(id) ON DELETE CASCADE,
    field_id        bigint NOT NULL REFERENCES field_definition(id),
    PRIMARY KEY (rule_version_id, field_id)
);

-- Casos de teste da regra: rodam no save e são anexados ao pedido de aprovação
CREATE TABLE rule_test_case (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    rule_id          bigint      NOT NULL REFERENCES rule(id),
    name             text        NOT NULL,
    input            jsonb       NOT NULL,                -- fatos de entrada
    expected_success boolean     NOT NULL,
    created_by       text        NOT NULL,
    created_at       timestamptz NOT NULL DEFAULT now()
);

-- -----------------------------------------------------------------------------
-- 3. Políticas (evolução de Policy + PolicyVersions)
--    A versão da política aponta para VERSÕES de regra, não para a regra.
--    Assim, mudar uma regra nunca altera uma política publicada sem querer.
-- -----------------------------------------------------------------------------
CREATE TABLE policy (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,
    name               text        NOT NULL,
    description        text,
    tags               text[]      NOT NULL DEFAULT '{}',
    current_version_id bigint,
    created_by         text        NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    archived_at        timestamptz
);

CREATE TABLE policy_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    policy_id           bigint      NOT NULL REFERENCES policy(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    default_result      text        NOT NULL,
    stop_condition      text,                             -- antigo ConditionStopRulesResult
    -- Workflow JSON do RulesEngine gerado na publicação: o Core carrega isso direto
    compiled_definition jsonb,
    change_note         text,
    based_on_version_id bigint      REFERENCES policy_version(id),
    created_by          text        NOT NULL,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        text,
    published_at        timestamptz,
    retired_at          timestamptz,
    UNIQUE (policy_id, version_number)
);
CREATE UNIQUE INDEX ux_policy_version_in_flight ON policy_version(policy_id)
    WHERE status IN ('DRAFT','PENDING_APPROVAL','APPROVED');
CREATE TRIGGER trg_policy_version_immutable BEFORE UPDATE OR DELETE ON policy_version
    FOR EACH ROW EXECUTE FUNCTION forbid_content_change_after_draft();
ALTER TABLE policy ADD CONSTRAINT fk_policy_current_version
    FOREIGN KEY (current_version_id) REFERENCES policy_version(id);

CREATE TABLE policy_version_rule (
    policy_version_id bigint NOT NULL REFERENCES policy_version(id) ON DELETE CASCADE,
    position          int    NOT NULL,
    rule_version_id   bigint NOT NULL REFERENCES rule_version(id),
    PRIMARY KEY (policy_version_id, position),
    UNIQUE (policy_version_id, rule_version_id)
);

CREATE TABLE policy_version_bureau (
    policy_version_id bigint NOT NULL REFERENCES policy_version(id) ON DELETE CASCADE,
    bureau_id         bigint NOT NULL REFERENCES "Bureaus"("Id"),
    PRIMARY KEY (policy_version_id, bureau_id)
);

-- -----------------------------------------------------------------------------
-- 4. Fila de análise manual: configuração
--    (os casos em si ficam no DynamoDB, ver README)
-- -----------------------------------------------------------------------------
CREATE TABLE review_queue (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        text        NOT NULL UNIQUE,
    name        text        NOT NULL,
    description text,
    sla_minutes int         NOT NULL CHECK (sla_minutes > 0),
    -- Quanto a prioridade sobe por hora de espera (evita que caso de baixa prioridade fique parado para sempre)
    aging_points_per_hour int NOT NULL DEFAULT 0 CHECK (aging_points_per_hour >= 0),
    lease_minutes int       NOT NULL DEFAULT 30,           -- tempo que um analista "segura" um caso
    enabled     boolean     NOT NULL DEFAULT true,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

-- Regras de prioridade (rule.kind = 'PRIORITY'), avaliadas em ordem: a primeira que bate define a prioridade
CREATE TABLE review_queue_priority_rule (
    queue_id        bigint NOT NULL REFERENCES review_queue(id) ON DELETE CASCADE,
    position        int    NOT NULL,
    rule_version_id bigint NOT NULL REFERENCES rule_version(id),
    priority        int    NOT NULL CHECK (priority BETWEEN 0 AND 999),  -- 999 = mais urgente
    PRIMARY KEY (queue_id, position)
);

CREATE TABLE review_queue_member (
    queue_id  bigint NOT NULL REFERENCES review_queue(id) ON DELETE CASCADE,
    principal text   NOT NULL,                             -- usuário ou grupo do IdP
    role      text   NOT NULL CHECK (role IN ('ANALYST','SUPERVISOR')),
    PRIMARY KEY (queue_id, principal)
);

-- -----------------------------------------------------------------------------
-- 5. Workflows como grafo versionado
--    Substitui Steps (lista linear), ConfigurationBureaus, WorkflowRedirect,
--    RulesAssociatedInWorkflowRedirect, InputValidation e o booleano ManualAnalysis:
--    tudo vira nó do grafo dentro de workflow_version.definition.
-- -----------------------------------------------------------------------------
CREATE TABLE workflow (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,        -- antigo WorkflowIdentity
    name               text        NOT NULL,
    description        text,
    tags               text[]      NOT NULL DEFAULT '{}',
    is_template        boolean     NOT NULL DEFAULT false,  -- template base, customizável por cliente
    current_version_id bigint,
    created_by         text        NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    archived_at        timestamptz
);

CREATE TABLE workflow_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_id         bigint      NOT NULL REFERENCES workflow(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    definition          jsonb       NOT NULL,              -- grafo: nodes + edges (formato no README)
    parameters_schema   jsonb,                             -- JSON Schema dos pontos customizáveis (só em template)
    settings            jsonb       NOT NULL DEFAULT '{}', -- ex.: enabledReversion, timeout global
    layout              jsonb,                             -- posição dos nós no editor (só visual)
    change_note         text,
    based_on_version_id bigint      REFERENCES workflow_version(id),
    created_by          text        NOT NULL,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        text,
    published_at        timestamptz,
    retired_at          timestamptz,
    UNIQUE (workflow_id, version_number)
);
CREATE UNIQUE INDEX ux_workflow_version_in_flight ON workflow_version(workflow_id)
    WHERE status IN ('DRAFT','PENDING_APPROVAL','APPROVED');
CREATE TRIGGER trg_workflow_version_immutable BEFORE UPDATE OR DELETE ON workflow_version
    FOR EACH ROW EXECUTE FUNCTION forbid_content_change_after_draft();
ALTER TABLE workflow ADD CONSTRAINT fk_workflow_current_version
    FOREIGN KEY (current_version_id) REFERENCES workflow_version(id);

-- Dependências extraídas do grafo a cada save: integridade referencial + análise de impacto
CREATE TABLE workflow_version_dependency (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_version_id bigint NOT NULL REFERENCES workflow_version(id) ON DELETE CASCADE,
    node_key            text   NOT NULL,
    policy_version_id   bigint REFERENCES policy_version(id),
    rule_version_id     bigint REFERENCES rule_version(id),
    bureau_id           bigint REFERENCES "Bureaus"("Id"),
    review_queue_id     bigint REFERENCES review_queue(id),
    CHECK (num_nonnulls(policy_version_id, rule_version_id, bureau_id, review_queue_id) = 1)
);
CREATE INDEX ix_wvd_workflow_version ON workflow_version_dependency(workflow_version_id);
CREATE INDEX ix_wvd_policy_version   ON workflow_version_dependency(policy_version_id) WHERE policy_version_id IS NOT NULL;
CREATE INDEX ix_wvd_rule_version     ON workflow_version_dependency(rule_version_id)   WHERE rule_version_id   IS NOT NULL;

-- -----------------------------------------------------------------------------
-- 6. Customização por cliente + roteamento (qual workflow roda para qual requisição)
-- -----------------------------------------------------------------------------
CREATE TABLE workflow_customization (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_id        bigint      NOT NULL REFERENCES workflow(id),   -- o template
    client_id          bigint      NOT NULL,                           -- FK para a tabela de clientes de vocês
    name               text        NOT NULL,
    current_version_id bigint,
    created_by         text        NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    UNIQUE (workflow_id, client_id)
);

CREATE TABLE workflow_customization_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    customization_id    bigint      NOT NULL REFERENCES workflow_customization(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    workflow_version_id bigint      NOT NULL REFERENCES workflow_version(id), -- versão do template que está sendo customizada
    parameter_values    jsonb       NOT NULL,              -- validado contra parameters_schema do template
    change_note         text,
    based_on_version_id bigint      REFERENCES workflow_customization_version(id),
    created_by          text        NOT NULL,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        text,
    published_at        timestamptz,
    retired_at          timestamptz,
    UNIQUE (customization_id, version_number)
);
CREATE UNIQUE INDEX ux_wcv_in_flight ON workflow_customization_version(customization_id)
    WHERE status IN ('DRAFT','PENDING_APPROVAL','APPROVED');
CREATE TRIGGER trg_wcv_immutable BEFORE UPDATE OR DELETE ON workflow_customization_version
    FOR EACH ROW EXECUTE FUNCTION forbid_content_change_after_draft();
ALTER TABLE workflow_customization ADD CONSTRAINT fk_wc_current_version
    FOREIGN KEY (current_version_id) REFERENCES workflow_customization_version(id);

-- Roteamento usado pelo Receiver/Maestro: cliente (+ produto/canal) -> workflow
CREATE TABLE workflow_binding (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    client_id        bigint      NOT NULL,
    product          text,                                  -- null = qualquer
    channel          text,                                  -- null = qualquer
    workflow_id      bigint      NOT NULL REFERENCES workflow(id),
    customization_id bigint      REFERENCES workflow_customization(id),
    precedence       int         NOT NULL DEFAULT 100,      -- maior ganha quando mais de um binding casa
    valid_from       timestamptz NOT NULL DEFAULT now(),
    valid_to         timestamptz,
    status           text        NOT NULL DEFAULT 'DRAFT'
                     CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    created_by       text        NOT NULL,
    created_at       timestamptz NOT NULL DEFAULT now(),
    CHECK (valid_to IS NULL OR valid_to > valid_from)
);
CREATE INDEX ix_binding_lookup ON workflow_binding(client_id, product, channel) WHERE status = 'PUBLISHED';

-- -----------------------------------------------------------------------------
-- 7. Aprovação em 4 olhos (genérica para qualquer entidade versionada)
--    Um pedido de mudança pode agrupar vários itens (ex.: regra nova + política
--    nova + workflow novo) e é publicado de forma atômica.
-- -----------------------------------------------------------------------------
CREATE TABLE approval_policy (
    entity_type         text    PRIMARY KEY
                        CHECK (entity_type IN ('RULE','POLICY','WORKFLOW','CUSTOMIZATION','BINDING','REVIEW_QUEUE','FIELD')),
    min_approvals       int     NOT NULL DEFAULT 1 CHECK (min_approvals >= 1),
    approver_role       text    NOT NULL,                   -- role/grupo no IdP que pode aprovar
    require_passing_tests boolean NOT NULL DEFAULT true
);

CREATE TABLE change_request (
    id                   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title                text        NOT NULL,
    justification        text        NOT NULL,
    status               text        NOT NULL DEFAULT 'OPEN'
                         CHECK (status IN ('OPEN','CHANGES_REQUESTED','APPROVED','REJECTED','CANCELLED','PUBLISHED')),
    requested_by         text        NOT NULL,
    requested_at         timestamptz NOT NULL DEFAULT now(),
    required_approvals   int         NOT NULL CHECK (required_approvals >= 1), -- maior min_approvals entre os itens
    test_report          jsonb,                             -- resultado dos testes no momento do envio
    scheduled_publish_at timestamptz,                       -- null = publica assim que aprovado
    published_by         text,
    published_at         timestamptz
);
CREATE INDEX ix_change_request_open ON change_request(status) WHERE status IN ('OPEN','CHANGES_REQUESTED','APPROVED');

CREATE TABLE change_request_item (
    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    change_request_id bigint NOT NULL REFERENCES change_request(id),
    entity_type       text   NOT NULL
                      CHECK (entity_type IN ('RULE','POLICY','WORKFLOW','CUSTOMIZATION','BINDING','REVIEW_QUEUE','FIELD')),
    entity_id         bigint NOT NULL,                      -- rule.id, policy.id, ...
    version_id        bigint,                               -- rule_version.id, ... (null p/ entidades sem versão)
    diff              jsonb,                                -- diff contra a versão publicada, gerado no envio
    UNIQUE (entity_type, entity_id, change_request_id)
);
-- Uma versão só pode estar em um pedido
CREATE UNIQUE INDEX ux_cri_version ON change_request_item(entity_type, version_id) WHERE version_id IS NOT NULL;

CREATE TABLE change_request_review (
    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    change_request_id bigint      NOT NULL REFERENCES change_request(id),
    requested_by      text        NOT NULL,                 -- copiado do pedido para o CHECK abaixo
    reviewer          text        NOT NULL,
    decision          text        NOT NULL CHECK (decision IN ('APPROVE','REJECT','REQUEST_CHANGES')),
    comment           text,
    decided_at        timestamptz NOT NULL DEFAULT now(),
    UNIQUE (change_request_id, reviewer),                   -- cada pessoa decide uma vez
    CHECK (reviewer <> requested_by),                       -- os 4 olhos: quem pede não aprova
    CHECK (decision = 'APPROVE' OR comment IS NOT NULL)     -- rejeição exige motivo
);

-- Garante que requested_by da revisão bate com o do pedido (o CHECK acima não lê outra tabela)
CREATE OR REPLACE FUNCTION check_review_requester() RETURNS trigger AS $$
BEGIN
    IF NEW.requested_by IS DISTINCT FROM (SELECT requested_by FROM change_request WHERE id = NEW.change_request_id) THEN
        RAISE EXCEPTION 'requested_by da revisão difere do pedido %', NEW.change_request_id;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;
CREATE TRIGGER trg_review_requester BEFORE INSERT OR UPDATE ON change_request_review
    FOR EACH ROW EXECUTE FUNCTION check_review_requester();

-- -----------------------------------------------------------------------------
-- 8. Auditoria de tudo que muda na configuração
-- -----------------------------------------------------------------------------
CREATE TABLE audit_log (
    id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at    timestamptz NOT NULL DEFAULT now(),
    actor          text        NOT NULL,
    entity_type    text        NOT NULL,
    entity_id      bigint      NOT NULL,
    version_id     bigint,
    action         text        NOT NULL,                    -- CREATED, UPDATED, SUBMITTED, APPROVED, PUBLISHED, ...
    data           jsonb,
    correlation_id text
);
CREATE INDEX ix_audit_entity ON audit_log(entity_type, entity_id, occurred_at DESC);
