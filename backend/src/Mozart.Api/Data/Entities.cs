// Entidades mapeadas 1:1 para as tabelas de db/schema.sql (nomes em PascalCase,
// iguais aos de hoje). Colunas jsonb ficam como string: quem lê decide o formato.
namespace Mozart.Api.Data;

public static class VersionStatus
{
    public const string Draft = "DRAFT";
    public const string PendingApproval = "PENDING_APPROVAL";
    public const string Approved = "APPROVED";
    public const string Published = "PUBLISHED";
    public const string Rejected = "REJECTED";
    public const string Retired = "RETIRED";
}

// ---------------------------------------------------------------- usuários
public class User
{
    public int UserId { get; set; }
    public string? CognitoSub { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTime? LastLoginAt { get; set; }
    public int? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<UserRole> Roles { get; set; } = new();
}

public class Role
{
    public int RoleId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSystem { get; set; }
}

public class UserRole
{
    public int UserId { get; set; }
    public int RoleId { get; set; }
    public int GrantedBy { get; set; }
    public DateTime GrantedAt { get; set; }
    public Role? Role { get; set; }
}

// ---------------------------------------------------------------- partners
public class PriorityTier
{
    public int PriorityTierId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int Rank { get; set; }
    public string TopicSuffix { get; set; } = "";
    public int ConsumerWeight { get; set; }
    public bool ReservedForSync { get; set; }
}

public class Partner
{
    public int PartnerId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Document { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public int DefaultPriorityTierId { get; set; }
    public int? CurrentBureauVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class PartnerApiClient
{
    public int Id { get; set; }
    public int PartnerId { get; set; }
    public string CognitoClientId { get; set; } = "";
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public class PartnerWebhook
{
    public int Id { get; set; }
    public int PartnerId { get; set; }
    public string Url { get; set; } = "";
    public string[] EventTypes { get; set; } = Array.Empty<string>();
    public string AuthType { get; set; } = "NONE";
    public string? SecretRef { get; set; }
    public int TimeoutMs { get; set; } = 5000;
    public int MaxRetries { get; set; } = 5;
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class PartnerBureauVersion : IVersionRow
{
    public int Id { get; set; }
    public int PartnerId { get; set; }
    public int VersionNumber { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public string? ChangeNote { get; set; }
    public int? BasedOnVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? RetiredAt { get; set; }
}

public class BureauAssociatedInPartner
{
    public int Id { get; set; }
    public int BureauId { get; set; }
    public int PartnerBureauVersionId { get; set; }
    public bool Enabled { get; set; } = true;
    public string ContractMode { get; set; } = "PLATFORM";
    public string? CredentialRef { get; set; }
    public int? MonthlyCallLimit { get; set; }
    public decimal? MonthlyBudget { get; set; }
    public string OnLimit { get; set; } = "ALERT";
    public int? TimeStampCache { get; set; }
    public int? TimeStampTimeout { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class WorkflowBinding
{
    public int Id { get; set; }
    public int PartnerId { get; set; }
    public string? Product { get; set; }
    public string? Channel { get; set; }
    public int WorkflowId { get; set; }
    public int? WorkflowCustomizationId { get; set; }
    public int Precedence { get; set; } = 100;
    public string ExecutionMode { get; set; } = "ASYNC";
    public int? SyncTimeoutMs { get; set; }
    public string OnSyncTimeout { get; set; } = "RETURN_PENDING";
    public bool NotifyWebhookOnSync { get; set; }
    public DateTime ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

// ---------------------------------------------------------------- bureaus
public class BureauCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class Bureau
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Status { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Description { get; set; }
    public int? BureauCategoryId { get; set; }
    public int? CurrentVersionId { get; set; }
    public string? DisabledReason { get; set; }
}

public interface IVersionRow
{
    int Id { get; set; }
    int VersionNumber { get; set; }
    string Status { get; set; }
    string? ChangeNote { get; set; }
    int? BasedOnVersionId { get; set; }
    int CreatedBy { get; set; }
    DateTime CreatedAt { get; set; }
    DateTime UpdatedAt { get; set; }
    DateTime? SubmittedAt { get; set; }
    DateTime? PublishedAt { get; set; }
    int? PublishedBy { get; set; }
    DateTime? RetiredAt { get; set; }
}

public class BureauVersion : IVersionRow
{
    public int Id { get; set; }
    public int BureauId { get; set; }
    public int VersionNumber { get; set; }
    public string CallMode { get; set; } = "SYNC";
    public string Config { get; set; } = "{}";        // jsonb
    public string OutputSchema { get; set; } = "{}";  // jsonb
    public int? DefaultTimeoutMs { get; set; }
    public int? DefaultCacheSeconds { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public string? ChangeNote { get; set; }
    public int? BasedOnVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? RetiredAt { get; set; }
}

public class FieldDefinition
{
    public int Id { get; set; }
    public string FieldKey { get; set; } = "";
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public string JsonNameField { get; set; } = "";
    public string? Description { get; set; }
    public int? BureauId { get; set; }
    public string Source { get; set; } = "INPUT";
    public string RuleParameterName { get; set; } = "input";
    public string? AllowedValues { get; set; }        // jsonb
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class BureauCost
{
    public int Id { get; set; }
    public int BureauId { get; set; }
    public int? PartnerId { get; set; }
    public string Currency { get; set; } = "BRL";
    public string PricingModel { get; set; } = "PER_CALL";
    public decimal MonthlyFee { get; set; }
    public int IncludedCalls { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<BureauCostTier> Tiers { get; set; } = new();
}

public class BureauCostTier
{
    public int BureauCostId { get; set; }
    public int FromCall { get; set; }
    public int? ToCall { get; set; }
    public decimal UnitCost { get; set; }
}

// ---------------------------------------------------------------- políticas
public class Policy
{
    public int PolicyId { get; set; }
    public string PolicyName { get; set; } = "";
    public string? PolicyDescription { get; set; }
    public string? Tags { get; set; }
    public bool Enabled { get; set; } = true;
    public int? CurrentVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class RuleEngine
{
    public int RuleEngineId { get; set; }
    public string Code { get; set; } = "";
    public string RuntimeVersion { get; set; } = "";
    public string Name { get; set; } = "";
    public string Language { get; set; } = "";
    public bool SupportsBuilder { get; set; }
    public bool SupportsCode { get; set; }
    public bool SupportsLogicAnalysis { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}

public class PolicyVersion : IVersionRow
{
    public int Id { get; set; }
    public int PolicyId { get; set; }
    public int VersionNumber { get; set; }
    public string PolicyName { get; set; } = "";
    public string? PolicyDescription { get; set; }
    public string DefaultResult { get; set; } = "APPROVED";
    public string? ConditionStopRulesResult { get; set; }
    public string? Tags { get; set; }
    public bool Enabled { get; set; } = true;
    public int RuleEngineId { get; set; }
    public string? Rules { get; set; }                // jsonb snapshot
    public string? ContentHash { get; set; }
    public string? CompiledArtifactRef { get; set; }
    public string? Bureaus { get; set; }              // jsonb snapshot
    public string Status { get; set; } = VersionStatus.Draft;
    public string? ChangeNote { get; set; }
    public int? BasedOnVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? RetiredAt { get; set; }
    public List<Rule> RuleRows { get; set; } = new();
    public List<BureauAssociatedInPolicy> BureauRows { get; set; } = new();
}

public class Rule
{
    public int RuleId { get; set; }
    public int PolicyVersionId { get; set; }
    public string RuleKey { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string? Description { get; set; }
    public string? SuccessEvent { get; set; }
    public string? ErrorType { get; set; }
    public string? ErrorMessage { get; set; }
    public string AuthoringMode { get; set; } = "BUILDER";
    public string Expression { get; set; } = "";
    public string? ConditionTree { get; set; }        // jsonb
    public string? Actions { get; set; }              // jsonb
    public string? Tags { get; set; }
    public bool Enabled { get; set; } = true;
    public int PositionExecute { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class BureauAssociatedInPolicy
{
    public int Id { get; set; }
    public int BureauId { get; set; }
    public int PolicyVersionId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class PolicyVersionField
{
    public int PolicyVersionId { get; set; }
    public int FieldId { get; set; }
}

public class PolicyTestCase
{
    public int Id { get; set; }
    public int PolicyId { get; set; }
    public string Name { get; set; } = "";
    public string Input { get; set; } = "{}";         // jsonb: { input: {...}, bureaus: { Nome: {...} } }
    public string ExpectedResult { get; set; } = "";
    public string? ExpectedRuleResults { get; set; }  // jsonb
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

// ---------------------------------------------------------------- tipos de step
public class StepType
{
    public int StepTypeId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Category { get; set; } = "EXECUTION";
    public string Executor { get; set; } = "";
    public int? CurrentVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class StepTypeVersion : IVersionRow
{
    public int Id { get; set; }
    public int StepTypeId { get; set; }
    public int VersionNumber { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public string ConfigSchema { get; set; } = "{}";
    public string InputSchema { get; set; } = "{}";
    public string OutputSchema { get; set; } = "{}";
    public string[] Outcomes { get; set; } = Array.Empty<string>();
    public int? DefaultTimeoutMs { get; set; }
    public bool Retryable { get; set; } = true;
    public bool SupportsSync { get; set; } = true;
    public string? ChangeNote { get; set; }
    public int? BasedOnVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? RetiredAt { get; set; }
}

// ---------------------------------------------------------------- workflow
public class Workflow
{
    public int WorkflowId { get; set; }
    public string WorkflowName { get; set; } = "";
    public string? WorkflowDescription { get; set; }
    public string WorkflowIdentity { get; set; } = "";
    public string? Tags { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsTemplate { get; set; }
    public string Kind { get; set; } = "FLOW";        // FLOW | ROUTER (redirecionamento de workflows)
    public int? CurrentVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class WorkflowVersion : IVersionRow
{
    public int Id { get; set; }
    public int WorkflowId { get; set; }
    public int VersionNumber { get; set; }
    public string WorkflowName { get; set; } = "";
    public string? WorkflowDescription { get; set; }
    public string? Tags { get; set; }
    public bool EnabledReversion { get; set; }
    public string? Definition { get; set; }           // jsonb
    public string? ParametersSchema { get; set; }     // jsonb
    public string? Layout { get; set; }               // jsonb
    public string StopCondition { get; set; } = "{\"mode\":\"NONE\"}";  // jsonb
    public string? SyncSupport { get; set; }
    public int? MaxSyncLatencyMs { get; set; }
    public string Status { get; set; } = VersionStatus.Draft;
    public string? ChangeNote { get; set; }
    public int? BasedOnVersionId { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? RetiredAt { get; set; }
    public List<Step> Steps { get; set; } = new();
    public List<StepTransition> Transitions { get; set; } = new();
}

public class Step
{
    public int StepId { get; set; }
    public int WorkflowVersionId { get; set; }
    public string StepKey { get; set; } = "";
    public string? Name { get; set; }
    public int StepTypeVersionId { get; set; }
    public int Position { get; set; }
    public bool IsStart { get; set; }
    public int? PolicyId { get; set; }
    public int? PolicyVersionId { get; set; }
    public int? SubWorkflowId { get; set; }
    public int? SubWorkflowVersionId { get; set; }
    public string? VersionMode { get; set; }
    public string Config { get; set; } = "{}";        // jsonb
    public string Inputs { get; set; } = "{}";        // jsonb
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class StepTransition
{
    public int Id { get; set; }
    public int WorkflowVersionId { get; set; }
    public int FromStepId { get; set; }
    public string ActionResult { get; set; } = "";
    public int ToStepId { get; set; }
}

public class ConfigurationBureau
{
    public int ConfigurationBureauId { get; set; }
    public int StepId { get; set; }
    public int WorkflowVersionId { get; set; }
    public int BureauId { get; set; }
    public bool EnabledCache { get; set; }
    public int? TimeStampCache { get; set; }
    public bool EnabledTimeout { get; set; }
    public int? TimeStampTimeout { get; set; }
    public string? TimeUnit { get; set; }
    public string? TimeMeasurement { get; set; }
    public string? UseCacheTimeout { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class InputValidation
{
    public int InputValidationId { get; set; }
    public int StepId { get; set; }
    public int WorkflowVersionId { get; set; }
    public string InputValidationName { get; set; } = "";
    public string Expression { get; set; } = "";
    public string ConditionTree { get; set; } = "{}"; // jsonb
    public string? SuccessEvent { get; set; }
    public string? ErrorType { get; set; }
    public int PositionExecute { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// ---------------------------------------------------------------- aprovação
public class ApprovalPolicy
{
    public string EntityType { get; set; } = "";
    public int MinApprovals { get; set; } = 1;
    public int ApproverRoleId { get; set; }
    public bool RequirePassingTests { get; set; } = true;
    public int RollbackMinApprovals { get; set; } = 1;
}

public class ChangeRequest
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Justification { get; set; } = "";
    public string Kind { get; set; } = "CHANGE";
    public int? RevertsChangeRequestId { get; set; }
    public string Status { get; set; } = "OPEN";
    public int RequestedBy { get; set; }
    public DateTime RequestedAt { get; set; }
    public int RequiredApprovals { get; set; }
    public string? TestReport { get; set; }           // jsonb
    public DateTime? ScheduledPublishAt { get; set; }
    public int? PublishedBy { get; set; }
    public DateTime? PublishedAt { get; set; }
    public List<ChangeRequestItem> Items { get; set; } = new();
    public List<ChangeRequestReview> Reviews { get; set; } = new();
}

public class ChangeRequestItem
{
    public int Id { get; set; }
    public int ChangeRequestId { get; set; }
    public string EntityType { get; set; } = "";
    public int EntityId { get; set; }
    public int? VersionId { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}

public class ChangeRequestReview
{
    public int Id { get; set; }
    public int ChangeRequestId { get; set; }
    public int RequestedBy { get; set; }
    public int Reviewer { get; set; }
    public string Decision { get; set; } = "";
    public string? Comment { get; set; }
    public DateTime DecidedAt { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTime OccurredAt { get; set; }
    public int? ActorId { get; set; }
    public string EntityType { get; set; } = "";
    public int EntityId { get; set; }
    public int? VersionId { get; set; }
    public string Action { get; set; } = "";
    public string? Data { get; set; }
    public string? CorrelationId { get; set; }
}
