using Microsoft.EntityFrameworkCore;

namespace Sereinwhile.Persistence;

/// <summary>
/// EF Core ownership for the control-plane relational state. The same adapter
/// owns authoritative rows, idempotency receipts and audit in one database
/// transaction, as required by ADR-0006.
/// </summary>
public sealed class AgentControlDbContext : DbContext
{
    public AgentControlDbContext(DbContextOptions<AgentControlDbContext> options)
        : base(options)
    {
    }

    internal DbSet<AgentInstanceRow> Agents => Set<AgentInstanceRow>();

    internal DbSet<AgentGrantRow> Grants => Set<AgentGrantRow>();

    internal DbSet<AgentBudgetAllocationRow> Budgets => Set<AgentBudgetAllocationRow>();

    internal DbSet<AgentCommandReceiptRow> Receipts => Set<AgentCommandReceiptRow>();

    internal DbSet<AgentAuditEventRow> Audits => Set<AgentAuditEventRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("sereinwhile");

        modelBuilder.Entity<AgentInstanceRow>(entity =>
        {
            entity.ToTable("agent_instance", table =>
            {
                table.HasCheckConstraint(
                    "ck_agent_instance_status",
                    "status IN ('Paused', 'Available', 'Revoked')");
                table.HasCheckConstraint("ck_agent_instance_version", "version >= 1");
                table.HasCheckConstraint("ck_agent_instance_policy_version", "policy_version >= 1");
            });
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.Name).HasColumnName("name");
            entity.Property(row => row.Status).HasColumnName("status");
            entity.Property(row => row.Version).HasColumnName("version");
            entity.Property(row => row.PolicyVersion).HasColumnName("policy_version");
            entity.Property(row => row.ModelProvider).HasColumnName("model_provider");
            entity.Property(row => row.ModelId).HasColumnName("model_id");
            entity.Property(row => row.SecretKeyName).HasColumnName("secret_key_name");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasMany(row => row.Grants)
                .WithOne()
                .HasForeignKey(grant => new { grant.OwnerUserId, grant.AgentId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(row => row.Budgets)
                .WithOne()
                .HasForeignKey(budget => new { budget.OwnerUserId, budget.AgentId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentGrantRow>(entity =>
        {
            entity.ToTable("agent_grant", table =>
            {
                table.HasCheckConstraint(
                    "ck_agent_grant_scope_kind",
                    "scope_kind IN ('global', 'scope', 'exact', 'prefix')");
                table.HasCheckConstraint(
                    "ck_agent_grant_approval_mode",
                    "approval_mode IN ('None', 'PerOperation', 'PreApproved')");
                table.HasCheckConstraint("ck_agent_grant_policy_version", "policy_version >= 1");
            });
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId, row.GrantId });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.GrantId).HasColumnName("grant_id");
            entity.Property(row => row.Capability).HasColumnName("capability");
            entity.Property(row => row.Operation).HasColumnName("operation");
            entity.Property(row => row.Purpose).HasColumnName("purpose");
            entity.Property(row => row.ScopeKind).HasColumnName("scope_kind");
            entity.Property(row => row.ScopeId).HasColumnName("scope_id");
            entity.Property(row => row.ScopePath).HasColumnName("scope_path");
            entity.Property(row => row.ExpiresAt).HasColumnName("expires_at");
            entity.Property(row => row.ApprovalMode).HasColumnName("approval_mode");
            entity.Property(row => row.PolicyVersion).HasColumnName("policy_version");
            entity.Property(row => row.Revoked).HasColumnName("revoked");
            entity.Property(row => row.RegisteredAt).HasColumnName("registered_at");
        });

        modelBuilder.Entity<AgentBudgetAllocationRow>(entity =>
        {
            entity.ToTable("agent_budget_allocation", table =>
            {
                table.HasCheckConstraint(
                    "ck_agent_budget_category",
                    "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                table.HasCheckConstraint("ck_agent_budget_limit", "limit_units >= 0");
            });
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId, row.Category });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.Category).HasColumnName("category");
            entity.Property(row => row.LimitUnits).HasColumnName("limit_units");
        });

        modelBuilder.Entity<AgentCommandReceiptRow>(entity =>
        {
            entity.ToTable("agent_command_receipt");
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId, row.CommandId });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.CommandId).HasColumnName("command_id");
            entity.Property(row => row.CommandType).HasColumnName("command_type");
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash");
            entity.Property(row => row.ResultVersion).HasColumnName("result_version");
            entity.Property(row => row.RecordedAt).HasColumnName("recorded_at");
            entity.HasOne<AgentInstanceRow>()
                .WithMany()
                .HasForeignKey(row => new { row.OwnerUserId, row.AgentId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentAuditEventRow>(entity =>
        {
            entity.ToTable("agent_audit_event");
            entity.HasKey(row => row.AuditId);
            entity.Property(row => row.AuditId).HasColumnName("audit_id");
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.Property(row => row.Action).HasColumnName("action");
            entity.Property(row => row.Outcome).HasColumnName("outcome");
            entity.Property(row => row.PolicyError).HasColumnName("policy_error");
            entity.Property(row => row.Version).HasColumnName("version");
            entity.Property(row => row.Capability).HasColumnName("capability");
            entity.Property(row => row.Operation).HasColumnName("operation");
            entity.Property(row => row.GrantId).HasColumnName("grant_id");
            entity.Property(row => row.RequestId).HasColumnName("request_id");
            entity.Property(row => row.AmountUnits).HasColumnName("amount_units");
            entity.HasIndex(row => new { row.OwnerUserId, row.AgentId, row.OccurredAt });
            entity.HasOne<AgentInstanceRow>()
                .WithMany()
                .HasForeignKey(row => new { row.OwnerUserId, row.AgentId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
