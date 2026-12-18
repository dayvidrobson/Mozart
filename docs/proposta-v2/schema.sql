-- =============================================================================
-- Mozart v2: proposta de esquema de configuração (PostgreSQL)
--
-- Cobre: partners, usuários e permissões (Cognito), construção de regras,
--        versionamento, aprovação em 4 olhos, prioridade de processamento
--        no Kafka, construção e customização de workflow.
--
-- Convenções:
--   * snake_case aqui para facilitar a leitura. Se vocês usam o padrão do EF Core
--     ("PascalCase" entre aspas), mapeiem com HasColumnName/ToTable ou com
--     UseSnakeCaseNamingConvention (EFCore.NamingConventions).
--   * Status em text + CHECK em vez de ENUM do Postgres: é mais fácil de evoluir
--     e de mapear no EF Core.
--   * Tabela já existente referenciada aqui: "Bureaus". Ajuste se o nome for outro.
-- =============================================================================

-- -----------------------------------------------------------------------------
-- 0. Infra: imutabilidade de versões
--    Uma versão só pode ter o conteúdo alterado enquanto está em DRAFT.
--    Depois disso, só os campos de ciclo de vida mudam.
--
--    Ciclo de vida, comum a todas as versões:
--      DRAFT -> PENDING_APPROVAL -> APPROVED -> PUBLISHED -> RETIRED
--                    |  (pedir ajustes) -> DRAFT
--                    '-> REJECTED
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

-- -----------------------------------------------------------------------------
-- 1. Usuários e permissões
--    O Cognito autentica (login, MFA, senha). A autorização (quem pode o quê)
--    fica aqui e é gerida pelas telas de administração da Crud API.
-- -----------------------------------------------------------------------------
CREATE TABLE app_user (
    id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    cognito_sub   text        UNIQUE,                    -- preenchido no primeiro login / AdminCreateUser
    email         text        NOT NULL UNIQUE,
    name          text        NOT NULL,
    status        text        NOT NULL DEFAULT 'INVITED' CHECK (status IN ('INVITED','ACTIVE','DISABLED')),
    last_login_at timestamptz,
    created_by    bigint      REFERENCES app_user(id),   -- null só no usuário inicial (bootstrap)
    created_at    timestamptz NOT NULL DEFAULT now(),
    updated_at    timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE role (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        text   NOT NULL UNIQUE,                  -- ex.: ADMIN, RULE_AUTHOR, RULE_APPROVER, VIEWER
    name        text   NOT NULL,
    description text,
    is_system   boolean NOT NULL DEFAULT false           -- roles de sistema não podem ser apagadas
);

CREATE TABLE permission (
    code        text PRIMARY KEY,                        -- ex.: rule.edit, rule.approve, workflow.publish, user.manage
    description text NOT NULL
);

CREATE TABLE role_permission (
    role_id         bigint NOT NULL REFERENCES role(id) ON DELETE CASCADE,
    permission_code text   NOT NULL REFERENCES permission(code),
    PRIMARY KEY (role_id, permission_code)
);

CREATE TABLE user_role (
    user_id    bigint      NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    role_id    bigint      NOT NULL REFERENCES role(id),
    granted_by bigint      NOT NULL REFERENCES app_user(id),
    granted_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, role_id),
    CHECK (user_id <> granted_by)                        -- ninguém dá permissão para si mesmo
);

-- -----------------------------------------------------------------------------
-- 2. Partners (clientes que integram via Receiver e recebem pelo Webhook)
-- -----------------------------------------------------------------------------
CREATE TABLE priority_tier (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code            text   NOT NULL UNIQUE,              -- HIGH, NORMAL, LOW
    name            text   NOT NULL,
    rank            int    NOT NULL UNIQUE,              -- 1 = mais urgente
    topic_suffix    text   NOT NULL UNIQUE,              -- 'high' -> mozart.maestro.commands.high
    consumer_weight int    NOT NULL CHECK (consumer_weight > 0)  -- fatia de workers por pod (ex.: 6 / 3 / 1)
);

CREATE TABLE partner (
    id                       bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                     text        NOT NULL UNIQUE,
    name                     text        NOT NULL,
    document                 text        UNIQUE,         -- CNPJ
    status                   text        NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','SUSPENDED','INACTIVE')),
    default_priority_tier_id bigint      NOT NULL REFERENCES priority_tier(id),
    created_by               bigint      NOT NULL REFERENCES app_user(id),
    created_at               timestamptz NOT NULL DEFAULT now(),
    updated_at               timestamptz NOT NULL DEFAULT now()
);

-- Cada partner autentica no Receiver com um app client do Cognito (client credentials / M2M)
CREATE TABLE partner_api_client (
    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    partner_id        bigint      NOT NULL REFERENCES partner(id),
    cognito_client_id text        NOT NULL UNIQUE,       -- o Receiver mapeia o client_id do JWT para o partner
    description       text,
    enabled           boolean     NOT NULL DEFAULT true,
    created_by        bigint      NOT NULL REFERENCES app_user(id),
    created_at        timestamptz NOT NULL DEFAULT now(),
    revoked_at        timestamptz
);

-- Para onde o Webhook devolve a resposta de cada partner
CREATE TABLE partner_webhook (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    partner_id  bigint      NOT NULL REFERENCES partner(id),
    url         text        NOT NULL,
    event_types text[]      NOT NULL DEFAULT '{}',       -- vazio = todos
    auth_type   text        NOT NULL CHECK (auth_type IN ('NONE','HMAC','API_KEY','OAUTH2')),
    secret_ref  text,                                    -- ARN no Secrets Manager; o segredo nunca fica no banco
    timeout_ms  int         NOT NULL DEFAULT 5000,
    max_retries int         NOT NULL DEFAULT 5,
    enabled     boolean     NOT NULL DEFAULT true,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now(),
    CHECK ((auth_type = 'NONE') = (secret_ref IS NULL))
);

-- -----------------------------------------------------------------------------
-- 3. Catálogo de campos (base do construtor de regras)
--    Tudo que uma regra pode ler: payload de entrada, retorno de bureau,
--    contexto da execução ou campo calculado. Evolui o "BureauInputs".
-- -----------------------------------------------------------------------------
CREATE TABLE field_definition (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    key             text        NOT NULL UNIQUE,         -- ex.: 'bureau.serasa.score', 'input.customer.income'
    name            text        NOT NULL,
    description     text,
    data_type       text        NOT NULL CHECK (data_type IN ('STRING','NUMBER','INTEGER','BOOLEAN','DATE','DATETIME','LIST','OBJECT')),
    source          text        NOT NULL CHECK (source IN ('INPUT','BUREAU','CONTEXT','COMPUTED')),
    bureau_id       bigint      REFERENCES "Bureaus"("Id"),
    json_path       text        NOT NULL,                -- onde o valor está no fato que vai para o RulesEngine
    rule_param_name text        NOT NULL,                -- nome do RuleParameter no RulesEngine (ex.: 'input', 'serasa')
    allowed_values  jsonb,                               -- domínio para combos no front (opcional)
    enabled         boolean     NOT NULL DEFAULT true,
    created_at      timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    CHECK ((source = 'BUREAU') = (bureau_id IS NOT NULL))
);

-- -----------------------------------------------------------------------------
-- 4. Regras (identidade + versões imutáveis)
--    Unifica Rules, RulesWorkflowRedirect e InputValidation.
-- -----------------------------------------------------------------------------
CREATE TABLE rule (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,      -- identificador estável, ex.: 'RENDA_MINIMA'
    name               text        NOT NULL,
    description        text,
    kind               text        NOT NULL CHECK (kind IN ('POLICY','REDIRECT','INPUT_VALIDATION','PRIORITY')),
    tags               text[]      NOT NULL DEFAULT '{}',
    current_version_id bigint,                           -- versão PUBLISHED vigente (FK abaixo)
    created_by         bigint      NOT NULL REFERENCES app_user(id),
    created_at         timestamptz NOT NULL DEFAULT now(),
    archived_at        timestamptz
);

CREATE TABLE rule_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    rule_id             bigint      NOT NULL REFERENCES rule(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    condition_tree      jsonb       NOT NULL,            -- editada no front (fonte da verdade)
    expression          text        NOT NULL,            -- gerada da árvore e compilada no RulesEngine ao salvar
    success_event       text,
    error_type          text,
    error_message       text,
    actions             jsonb,                           -- OnSuccess/OnFailure do RulesEngine, se usarem
    change_note         text,
    based_on_version_id bigint      REFERENCES rule_version(id),
    created_by          bigint      NOT NULL REFERENCES app_user(id),
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        bigint      REFERENCES app_user(id),
    published_at        timestamptz,
    retired_at          timestamptz,
    UNIQUE (rule_id, version_number)
);
CREATE UNIQUE INDEX ux_rule_version_in_flight ON rule_version(rule_id)
    WHERE status IN ('DRAFT','PENDING_APPROVAL','APPROVED');
CREATE TRIGGER trg_rule_version_immutable BEFORE UPDATE OR DELETE ON rule_version
    FOR EACH ROW EXECUTE FUNCTION forbid_content_change_after_draft();
ALTER TABLE rule ADD CONSTRAINT fk_rule_current_version
    FOREIGN KEY (current_version_id) REFERENCES rule_version(id);

CREATE TABLE rule_version_field (                        -- análise de impacto
    rule_version_id bigint NOT NULL REFERENCES rule_version(id) ON DELETE CASCADE,
    field_id        bigint NOT NULL REFERENCES field_definition(id),
    PRIMARY KEY (rule_version_id, field_id)
);

CREATE TABLE rule_test_case (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    rule_id          bigint      NOT NULL REFERENCES rule(id),
    name             text        NOT NULL,
    input            jsonb       NOT NULL,
    expected_success boolean     NOT NULL,
    created_by       bigint      NOT NULL REFERENCES app_user(id),
    created_at       timestamptz NOT NULL DEFAULT now()
);

-- -----------------------------------------------------------------------------
-- 5. Políticas: a versão aponta para VERSÕES de regra
-- -----------------------------------------------------------------------------
CREATE TABLE policy (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,
    name               text        NOT NULL,
    description        text,
    tags               text[]      NOT NULL DEFAULT '{}',
    current_version_id bigint,
    created_by         bigint      NOT NULL REFERENCES app_user(id),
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
    stop_condition      text,                            -- antigo ConditionStopRulesResult
    compiled_definition jsonb,                           -- workflow JSON do RulesEngine, gerado na publicação
    change_note         text,
    based_on_version_id bigint      REFERENCES policy_version(id),
    created_by          bigint      NOT NULL REFERENCES app_user(id),
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        bigint      REFERENCES app_user(id),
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
-- 6. Workflows como grafo versionado
--    Substitui Steps, ConfigurationBureaus, WorkflowRedirect,
--    RulesAssociatedInWorkflowRedirect, InputValidation e ManualAnalysis.
-- -----------------------------------------------------------------------------
CREATE TABLE workflow (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code               text        NOT NULL UNIQUE,      -- antigo WorkflowIdentity
    name               text        NOT NULL,
    description        text,
    tags               text[]      NOT NULL DEFAULT '{}',
    is_template        boolean     NOT NULL DEFAULT false,
    current_version_id bigint,
    created_by         bigint      NOT NULL REFERENCES app_user(id),
    created_at         timestamptz NOT NULL DEFAULT now(),
    archived_at        timestamptz
);

CREATE TABLE workflow_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_id         bigint      NOT NULL REFERENCES workflow(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    definition          jsonb       NOT NULL,            -- grafo: nodes + edges
    parameters_schema   jsonb,                           -- JSON Schema dos pontos customizáveis (templates)
    settings            jsonb       NOT NULL DEFAULT '{}', -- ex.: enabledReversion, timeout global
    layout              jsonb,                           -- posição visual dos nós no editor
    change_note         text,
    based_on_version_id bigint      REFERENCES workflow_version(id),
    created_by          bigint      NOT NULL REFERENCES app_user(id),
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        bigint      REFERENCES app_user(id),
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

-- Extraída do grafo a cada save: integridade referencial e análise de impacto
CREATE TABLE workflow_version_dependency (
    id                        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_version_id       bigint NOT NULL REFERENCES workflow_version(id) ON DELETE CASCADE,
    node_key                  text   NOT NULL,
    policy_version_id         bigint REFERENCES policy_version(id),
    rule_version_id           bigint REFERENCES rule_version(id),
    bureau_id                 bigint REFERENCES "Bureaus"("Id"),
    sub_workflow_version_id   bigint REFERENCES workflow_version(id),
    CHECK (num_nonnulls(policy_version_id, rule_version_id, bureau_id, sub_workflow_version_id) = 1),
    CHECK (sub_workflow_version_id IS DISTINCT FROM workflow_version_id)
);
CREATE INDEX ix_wvd_workflow_version ON workflow_version_dependency(workflow_version_id);
CREATE INDEX ix_wvd_policy_version   ON workflow_version_dependency(policy_version_id) WHERE policy_version_id IS NOT NULL;
CREATE INDEX ix_wvd_rule_version     ON workflow_version_dependency(rule_version_id)   WHERE rule_version_id   IS NOT NULL;

-- -----------------------------------------------------------------------------
-- 7. Customização por partner + roteamento
-- -----------------------------------------------------------------------------
CREATE TABLE workflow_customization (
    id                 bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_id        bigint      NOT NULL REFERENCES workflow(id),   -- o template
    partner_id         bigint      NOT NULL REFERENCES partner(id),
    name               text        NOT NULL,
    current_version_id bigint,
    created_by         bigint      NOT NULL REFERENCES app_user(id),
    created_at         timestamptz NOT NULL DEFAULT now(),
    UNIQUE (workflow_id, partner_id)
);

CREATE TABLE workflow_customization_version (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    customization_id    bigint      NOT NULL REFERENCES workflow_customization(id),
    version_number      int         NOT NULL,
    status              text        NOT NULL DEFAULT 'DRAFT'
                        CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    workflow_version_id bigint      NOT NULL REFERENCES workflow_version(id), -- versão do template customizada
    parameter_values    jsonb       NOT NULL,            -- validado contra parameters_schema do template
    change_note         text,
    based_on_version_id bigint      REFERENCES workflow_customization_version(id),
    created_by          bigint      NOT NULL REFERENCES app_user(id),
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    submitted_at        timestamptz,
    published_by        bigint      REFERENCES app_user(id),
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

-- Qual workflow roda para cada requisição (resolvido pelo Receiver)
CREATE TABLE workflow_binding (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    partner_id       bigint      NOT NULL REFERENCES partner(id),
    product          text,                               -- null = qualquer
    channel          text,                               -- null = qualquer
    workflow_id      bigint      NOT NULL REFERENCES workflow(id),
    customization_id bigint      REFERENCES workflow_customization(id),
    precedence       int         NOT NULL DEFAULT 100,   -- maior ganha quando mais de um casa
    valid_from       timestamptz NOT NULL DEFAULT now(),
    valid_to         timestamptz,
    status           text        NOT NULL DEFAULT 'DRAFT'
                     CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    created_by       bigint      NOT NULL REFERENCES app_user(id),
    created_at       timestamptz NOT NULL DEFAULT now(),
    CHECK (valid_to IS NULL OR valid_to > valid_from)
);
CREATE INDEX ix_binding_lookup ON workflow_binding(partner_id, product, channel) WHERE status = 'PUBLISHED';

-- -----------------------------------------------------------------------------
-- 8. Prioridade de processamento no Kafka
--    O Receiver avalia estas regras (rule.kind = 'PRIORITY') na entrada e define
--    a faixa (priority_tier). A requisição fica nessa faixa até o fim.
--    Ordem: regras do partner -> regras globais (partner_id null) -> faixa padrão do partner.
-- -----------------------------------------------------------------------------
CREATE TABLE priority_rule (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    partner_id       bigint      REFERENCES partner(id), -- null = global
    position         int         NOT NULL,
    rule_version_id  bigint      NOT NULL REFERENCES rule_version(id),
    priority_tier_id bigint      NOT NULL REFERENCES priority_tier(id),
    status           text        NOT NULL DEFAULT 'DRAFT'
                     CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PUBLISHED','REJECTED','RETIRED')),
    created_by       bigint      NOT NULL REFERENCES app_user(id),
    created_at       timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_priority_rule_position ON priority_rule(COALESCE(partner_id, 0), position)
    WHERE status = 'PUBLISHED';

-- -----------------------------------------------------------------------------
-- 9. Aprovação em 4 olhos
-- -----------------------------------------------------------------------------
CREATE TABLE approval_policy (
    entity_type           text    PRIMARY KEY
                          CHECK (entity_type IN ('RULE','POLICY','WORKFLOW','CUSTOMIZATION','BINDING','PRIORITY_RULE','FIELD','PARTNER','ACCESS')),
    min_approvals         int     NOT NULL DEFAULT 1 CHECK (min_approvals >= 1),
    approver_role_id      bigint  NOT NULL REFERENCES role(id),
    require_passing_tests boolean NOT NULL DEFAULT true
);

CREATE TABLE change_request (
    id                   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title                text        NOT NULL,
    justification        text        NOT NULL,
    status               text        NOT NULL DEFAULT 'OPEN'
                         CHECK (status IN ('OPEN','CHANGES_REQUESTED','APPROVED','REJECTED','CANCELLED','PUBLISHED')),
    requested_by         bigint      NOT NULL REFERENCES app_user(id),
    requested_at         timestamptz NOT NULL DEFAULT now(),
    required_approvals   int         NOT NULL CHECK (required_approvals >= 1),
    test_report          jsonb,
    scheduled_publish_at timestamptz,
    published_by         bigint      REFERENCES app_user(id),
    published_at         timestamptz
);
CREATE INDEX ix_change_request_open ON change_request(status) WHERE status IN ('OPEN','CHANGES_REQUESTED','APPROVED');

CREATE TABLE change_request_item (
    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    change_request_id bigint NOT NULL REFERENCES change_request(id),
    entity_type       text   NOT NULL
                      CHECK (entity_type IN ('RULE','POLICY','WORKFLOW','CUSTOMIZATION','BINDING','PRIORITY_RULE','FIELD','PARTNER','ACCESS')),
    entity_id         bigint NOT NULL,
    version_id        bigint,
    diff              jsonb,
    UNIQUE (entity_type, entity_id, change_request_id)
);
CREATE UNIQUE INDEX ux_cri_version ON change_request_item(entity_type, version_id) WHERE version_id IS NOT NULL;

CREATE TABLE change_request_review (
    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    change_request_id bigint      NOT NULL REFERENCES change_request(id),
    requested_by      bigint      NOT NULL REFERENCES app_user(id), -- copiado do pedido para o CHECK
    reviewer          bigint      NOT NULL REFERENCES app_user(id),
    decision          text        NOT NULL CHECK (decision IN ('APPROVE','REJECT','REQUEST_CHANGES')),
    comment           text,
    decided_at        timestamptz NOT NULL DEFAULT now(),
    UNIQUE (change_request_id, reviewer),
    CHECK (reviewer <> requested_by),                    -- quem pede não aprova
    CHECK (decision = 'APPROVE' OR comment IS NOT NULL)  -- rejeição exige motivo
);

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
-- 10. Auditoria
-- -----------------------------------------------------------------------------
CREATE TABLE audit_log (
    id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at    timestamptz NOT NULL DEFAULT now(),
    actor_id       bigint      REFERENCES app_user(id),  -- null = sistema
    entity_type    text        NOT NULL,
    entity_id      bigint      NOT NULL,
    version_id     bigint,
    action         text        NOT NULL,                 -- CREATED, SUBMITTED, APPROVED, PUBLISHED, ROLE_GRANTED, ...
    data           jsonb,
    correlation_id text
);
CREATE INDEX ix_audit_entity ON audit_log(entity_type, entity_id, occurred_at DESC);
