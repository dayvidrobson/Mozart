using Microsoft.EntityFrameworkCore;

namespace Mozart.Api.Data;

// O banco é criado por db/schema.sql (database-first): o contexto só mapeia.
public class MozartDbContext : DbContext
{
    public MozartDbContext(DbContextOptions<MozartDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<PriorityTier> PriorityTiers => Set<PriorityTier>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<PartnerApiClient> PartnerApiClients => Set<PartnerApiClient>();
    public DbSet<PartnerWebhook> PartnerWebhooks => Set<PartnerWebhook>();
    public DbSet<PartnerBureauVersion> PartnerBureauVersions => Set<PartnerBureauVersion>();
    public DbSet<BureauAssociatedInPartner> BureausAssociatedInPartners => Set<BureauAssociatedInPartner>();
    public DbSet<WorkflowBinding> WorkflowBindings => Set<WorkflowBinding>();
    public DbSet<BureauCategory> BureauCategories => Set<BureauCategory>();
    public DbSet<Bureau> Bureaus => Set<Bureau>();
    public DbSet<BureauVersion> BureauVersions => Set<BureauVersion>();
    public DbSet<FieldDefinition> FieldDefinitions => Set<FieldDefinition>();
    public DbSet<BureauCost> BureauCosts => Set<BureauCost>();
    public DbSet<BureauCostTier> BureauCostTiers => Set<BureauCostTier>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<RuleEngine> RuleEngines => Set<RuleEngine>();
    public DbSet<PolicyVersion> PolicyVersions => Set<PolicyVersion>();
    public DbSet<Rule> Rules => Set<Rule>();
    public DbSet<BureauAssociatedInPolicy> BureausAssociatedInPolicys => Set<BureauAssociatedInPolicy>();
    public DbSet<PolicyVersionField> PolicyVersionFields => Set<PolicyVersionField>();
    public DbSet<PolicyTestCase> PolicyTestCases => Set<PolicyTestCase>();
    public DbSet<StepType> StepTypes => Set<StepType>();
    public DbSet<StepTypeVersion> StepTypeVersions => Set<StepTypeVersion>();
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<WorkflowVersion> WorkflowVersions => Set<WorkflowVersion>();
    public DbSet<Step> Steps => Set<Step>();
    public DbSet<StepTransition> StepTransitions => Set<StepTransition>();
    public DbSet<ConfigurationBureau> ConfigurationBureaus => Set<ConfigurationBureau>();
    public DbSet<InputValidation> InputValidations => Set<InputValidation>();
    public DbSet<ApprovalPolicy> ApprovalPolicies => Set<ApprovalPolicy>();
    public DbSet<ChangeRequest> ChangeRequests => Set<ChangeRequest>();
    public DbSet<ChangeRequestItem> ChangeRequestItems => Set<ChangeRequestItem>();
    public DbSet<ChangeRequestReview> ChangeRequestReviews => Set<ChangeRequestReview>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e => { e.ToTable("Users"); e.HasKey(x => x.UserId); e.HasMany(x => x.Roles).WithOne().HasForeignKey(x => x.UserId); });
        b.Entity<Role>(e => { e.ToTable("Roles"); e.HasKey(x => x.RoleId); });
        b.Entity<UserRole>(e => { e.ToTable("UserRoles"); e.HasKey(x => new { x.UserId, x.RoleId }); e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId); });
        b.Entity<PriorityTier>(e => { e.ToTable("PriorityTiers"); e.HasKey(x => x.PriorityTierId); });
        b.Entity<Partner>(e => { e.ToTable("Partners"); e.HasKey(x => x.PartnerId); });
        b.Entity<PartnerApiClient>(e => e.ToTable("PartnerApiClients"));
        b.Entity<PartnerWebhook>(e => e.ToTable("PartnerWebhooks"));
        b.Entity<PartnerBureauVersion>(e => e.ToTable("PartnerBureauVersions"));
        b.Entity<BureauAssociatedInPartner>(e => e.ToTable("BureausAssociatedInPartners"));
        b.Entity<WorkflowBinding>(e => e.ToTable("WorkflowBindings"));
        b.Entity<BureauCategory>(e => e.ToTable("BureauCategories"));
        b.Entity<Bureau>(e => e.ToTable("Bureaus"));
        b.Entity<BureauVersion>(e =>
        {
            e.ToTable("BureauVersions");
            e.Property(x => x.Config).HasColumnType("jsonb");
            e.Property(x => x.OutputSchema).HasColumnType("jsonb");
        });
        b.Entity<FieldDefinition>(e => { e.ToTable("FieldDefinitions"); e.Property(x => x.AllowedValues).HasColumnType("jsonb"); });
        b.Entity<BureauCost>(e => { e.ToTable("BureauCosts"); e.HasMany(x => x.Tiers).WithOne().HasForeignKey(x => x.BureauCostId); });
        b.Entity<BureauCostTier>(e => { e.ToTable("BureauCostTiers"); e.HasKey(x => new { x.BureauCostId, x.FromCall }); });
        b.Entity<Policy>(e => { e.ToTable("Policy"); e.HasKey(x => x.PolicyId); });
        b.Entity<RuleEngine>(e => { e.ToTable("RuleEngines"); e.HasKey(x => x.RuleEngineId); });
        b.Entity<PolicyVersion>(e =>
        {
            e.ToTable("PolicyVersions");
            e.Property(x => x.Rules).HasColumnType("jsonb");
            e.Property(x => x.Bureaus).HasColumnType("jsonb");
            e.HasMany(x => x.RuleRows).WithOne().HasForeignKey(x => x.PolicyVersionId);
            e.HasMany(x => x.BureauRows).WithOne().HasForeignKey(x => x.PolicyVersionId);
        });
        b.Entity<Rule>(e =>
        {
            e.ToTable("Rules"); e.HasKey(x => x.RuleId);
            e.Property(x => x.ConditionTree).HasColumnType("jsonb");
            e.Property(x => x.Actions).HasColumnType("jsonb");
        });
        b.Entity<BureauAssociatedInPolicy>(e => e.ToTable("BureausAssociatedInPolicys"));
        b.Entity<PolicyVersionField>(e => { e.ToTable("PolicyVersionFields"); e.HasKey(x => new { x.PolicyVersionId, x.FieldId }); });
        b.Entity<PolicyTestCase>(e =>
        {
            e.ToTable("PolicyTestCases");
            e.Property(x => x.Input).HasColumnType("jsonb");
            e.Property(x => x.ExpectedRuleResults).HasColumnType("jsonb");
        });
        b.Entity<StepType>(e => { e.ToTable("StepTypes"); e.HasKey(x => x.StepTypeId); });
        b.Entity<StepTypeVersion>(e =>
        {
            e.ToTable("StepTypeVersions");
            e.Property(x => x.ConfigSchema).HasColumnType("jsonb");
            e.Property(x => x.InputSchema).HasColumnType("jsonb");
            e.Property(x => x.OutputSchema).HasColumnType("jsonb");
        });
        b.Entity<Workflow>(e => { e.ToTable("Workflow"); e.HasKey(x => x.WorkflowId); });
        b.Entity<WorkflowVersion>(e =>
        {
            e.ToTable("WorkflowVersions");
            e.Property(x => x.Definition).HasColumnType("jsonb");
            e.Property(x => x.ParametersSchema).HasColumnType("jsonb");
            e.Property(x => x.Layout).HasColumnType("jsonb");
            e.Property(x => x.StopCondition).HasColumnType("jsonb");
            e.HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.WorkflowVersionId);
            e.HasMany(x => x.Transitions).WithOne().HasForeignKey(x => x.WorkflowVersionId);
        });
        b.Entity<Step>(e =>
        {
            e.ToTable("Steps"); e.HasKey(x => x.StepId);
            e.Property(x => x.Config).HasColumnType("jsonb");
            e.Property(x => x.Inputs).HasColumnType("jsonb");
        });
        b.Entity<StepTransition>(e => e.ToTable("StepTransitions"));
        b.Entity<ConfigurationBureau>(e => { e.ToTable("ConfigurationBureaus"); e.HasKey(x => x.ConfigurationBureauId); });
        b.Entity<InputValidation>(e =>
        {
            e.ToTable("InputValidation"); e.HasKey(x => x.InputValidationId);
            e.Property(x => x.ConditionTree).HasColumnType("jsonb");
        });
        b.Entity<ApprovalPolicy>(e => { e.ToTable("ApprovalPolicies"); e.HasKey(x => x.EntityType); });
        b.Entity<ChangeRequest>(e =>
        {
            e.ToTable("ChangeRequests");
            e.Property(x => x.TestReport).HasColumnType("jsonb");
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.ChangeRequestId);
            e.HasMany(x => x.Reviews).WithOne().HasForeignKey(x => x.ChangeRequestId);
        });
        b.Entity<ChangeRequestItem>(e =>
        {
            e.ToTable("ChangeRequestItems");
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
        });
        b.Entity<ChangeRequestReview>(e => e.ToTable("ChangeRequestReviews"));
        b.Entity<AuditLog>(e => { e.ToTable("AuditLogs"); e.Property(x => x.Data).HasColumnType("jsonb"); });

        // Defaults do banco (now(), etc.): o EF não manda valor quando é o default do CLR
        foreach (var entity in b.Model.GetEntityTypes())
            foreach (var p in entity.GetProperties().Where(p => p.Name is "CreatedAt" or "UpdatedAt" or "GrantedAt" or "RequestedAt" or "DecidedAt" or "OccurredAt"))
                p.SetDefaultValueSql("now()");
    }
}
