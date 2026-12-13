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

    internal DbSet<BudgetPartitionRow> BudgetPartitions => Set<BudgetPartitionRow>();

    internal DbSet<BudgetReservationRow> BudgetReservations => Set<BudgetReservationRow>();

    internal DbSet<BudgetUsageReceiptRow> BudgetUsageReceipts => Set<BudgetUsageReceiptRow>();

    internal DbSet<ConversationRow> Conversations => Set<ConversationRow>();

    internal DbSet<ChatMessageRow> ChatMessages => Set<ChatMessageRow>();

    internal DbSet<ChatMessageSourceRow> ChatMessageSources => Set<ChatMessageSourceRow>();

    internal DbSet<ChatTurnRow> ChatTurns => Set<ChatTurnRow>();

    internal DbSet<ChatCompletionDraftRow> CompletionDrafts => Set<ChatCompletionDraftRow>();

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

        modelBuilder.Entity<BudgetPartitionRow>(entity =>
        {
            entity.ToTable("budget_partition", table =>
            {
                table.HasCheckConstraint(
                    "ck_budget_partition_category",
                    "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                table.HasCheckConstraint("ck_budget_partition_limit", "limit_units >= 0");
                table.HasCheckConstraint("ck_budget_partition_settled", "settled_actual_units >= 0");
                table.HasCheckConstraint("ck_budget_partition_reserved", "reserved_units >= 0");
                table.HasCheckConstraint(
                    "ck_budget_partition_bound",
                    "settled_actual_units + reserved_units <= limit_units");
                table.HasCheckConstraint("ck_budget_partition_version", "version >= 1");
            });
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId, row.Category });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.Category).HasColumnName("category");
            entity.Property(row => row.LimitUnits).HasColumnName("limit_units");
            entity.Property(row => row.SettledActualUnits).HasColumnName("settled_actual_units");
            entity.Property(row => row.ReservedUnits).HasColumnName("reserved_units");
            entity.Property(row => row.Version).HasColumnName("version");
            entity.HasOne<AgentBudgetAllocationRow>()
                .WithMany()
                .HasForeignKey(row => new { row.OwnerUserId, row.AgentId, row.Category })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BudgetReservationRow>(entity =>
        {
            entity.ToTable("budget_reservation", table =>
            {
                table.HasCheckConstraint(
                    "ck_budget_reservation_category",
                    "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                table.HasCheckConstraint(
                    "ck_budget_reservation_state",
                    "state IN ('Active', 'Settled', 'Released', 'Expired')");
                table.HasCheckConstraint(
                    "ck_budget_reservation_approval_mode",
                    "approval_mode IN ('None', 'PerOperation', 'PreApproved')");
                table.HasCheckConstraint(
                    "ck_budget_reservation_scope_kind",
                    "scope_kind IN ('global', 'scope', 'exact', 'prefix')");
                table.HasCheckConstraint("ck_budget_reservation_policy_version", "policy_version >= 1");
                table.HasCheckConstraint("ck_budget_reservation_reserved", "reserved_units > 0");
                table.HasCheckConstraint(
                    "ck_budget_reservation_actual",
                    "actual_units IS NULL OR actual_units >= 0");
                table.HasCheckConstraint(
                    "ck_budget_reservation_time",
                    "expires_at >= created_at");
                table.HasCheckConstraint(
                    "ck_budget_reservation_started",
                    "(execution_started AND execution_started_at IS NOT NULL AND permit_id IS NOT NULL) "
                    + "OR (NOT execution_started AND execution_started_at IS NULL AND permit_id IS NULL)");
                table.HasCheckConstraint(
                    "ck_budget_reservation_settlement",
                    "(state = 'Settled' AND actual_units IS NOT NULL AND settled_at IS NOT NULL) "
                    + "OR (state <> 'Settled' AND actual_units IS NULL AND settled_at IS NULL)");
                table.HasCheckConstraint(
                    "ck_budget_reservation_released_not_started",
                    "state IN ('Active', 'Settled') OR NOT execution_started");
                table.HasCheckConstraint(
                    "ck_budget_reservation_price",
                    "(input_price_units_per_million_tokens IS NULL AND output_price_units_per_million_tokens IS NULL) "
                    + "OR (input_price_units_per_million_tokens IS NOT NULL "
                    + "AND output_price_units_per_million_tokens IS NOT NULL "
                    + "AND input_price_units_per_million_tokens >= 0 "
                    + "AND output_price_units_per_million_tokens >= 0 "
                    + "AND (input_price_units_per_million_tokens > 0 OR output_price_units_per_million_tokens > 0))");
            });
            entity.HasKey(row => row.ReservationId);
            entity.Property(row => row.ReservationId).HasColumnName("reservation_id");
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.Category).HasColumnName("category");
            entity.Property(row => row.AuthorizationTicketId).HasColumnName("authorization_ticket_id");
            entity.Property(row => row.GrantId).HasColumnName("grant_id");
            entity.Property(row => row.RequestId).HasColumnName("request_id");
            entity.Property(row => row.Capability).HasColumnName("capability");
            entity.Property(row => row.Operation).HasColumnName("operation");
            entity.Property(row => row.Purpose).HasColumnName("purpose");
            entity.Property(row => row.ScopeKind).HasColumnName("scope_kind");
            entity.Property(row => row.ScopeId).HasColumnName("scope_id");
            entity.Property(row => row.ScopePath).HasColumnName("scope_path");
            entity.Property(row => row.ApprovalMode).HasColumnName("approval_mode");
            entity.Property(row => row.PolicyVersion).HasColumnName("policy_version");
            entity.Property(row => row.ReservedUnits).HasColumnName("reserved_units");
            entity.Property(row => row.ActualUnits).HasColumnName("actual_units");
            entity.Property(row => row.State).HasColumnName("state");
            entity.Property(row => row.ExecutionStarted).HasColumnName("execution_started");
            entity.Property(row => row.ExecutionStartedAt).HasColumnName("execution_started_at");
            entity.Property(row => row.PermitId).HasColumnName("permit_id");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.ExpiresAt).HasColumnName("expires_at");
            entity.Property(row => row.SettledAt).HasColumnName("settled_at");
            entity.Property(row => row.IdempotencyKey).HasColumnName("idempotency_key");
            entity.Property(row => row.InputPriceUnitsPerMillionTokens)
                .HasColumnName("input_price_units_per_million_tokens");
            entity.Property(row => row.OutputPriceUnitsPerMillionTokens)
                .HasColumnName("output_price_units_per_million_tokens");
            entity.HasIndex(row => new
            {
                row.OwnerUserId,
                row.AgentId,
                row.Category,
                row.IdempotencyKey,
            }).IsUnique();
            entity.HasIndex(row => new { row.OwnerUserId, row.AgentId, row.Category });
            entity.HasOne<BudgetPartitionRow>()
                .WithMany()
                .HasForeignKey(row => new { row.OwnerUserId, row.AgentId, row.Category })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BudgetUsageReceiptRow>(entity =>
        {
            entity.ToTable("budget_usage_receipt", table =>
            {
                table.HasCheckConstraint(
                    "ck_budget_usage_receipt_input_tokens",
                    "input_tokens >= 0");
                table.HasCheckConstraint(
                    "ck_budget_usage_receipt_output_tokens",
                    "output_tokens >= 0");
                table.HasCheckConstraint(
                    "ck_budget_usage_receipt_actual_units",
                    "actual_units >= 0");
            });
            entity.HasKey(row => row.ReservationId);
            entity.Property(row => row.ReservationId).HasColumnName("reservation_id");
            entity.Property(row => row.InputTokens).HasColumnName("input_tokens");
            entity.Property(row => row.OutputTokens).HasColumnName("output_tokens");
            entity.Property(row => row.ActualUnits).HasColumnName("actual_units");
            entity.Property(row => row.RecordedAt).HasColumnName("recorded_at");
            entity.HasOne<BudgetReservationRow>()
                .WithOne()
                .HasForeignKey<BudgetUsageReceiptRow>(row => row.ReservationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ConversationRow>(entity =>
        {
            entity.ToTable("conversation", table =>
            {
                table.HasCheckConstraint("ck_conversation_title", "char_length(title) > 0");
            });
            entity.HasKey(row => new { row.OwnerUserId, row.AgentId, row.ConversationId });
            entity.HasIndex(row => new { row.OwnerUserId, row.ConversationId }).IsUnique();
            entity.HasIndex(row => new { row.OwnerUserId, row.AgentId, row.UpdatedAt });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.ConversationId).HasColumnName("conversation_id");
            entity.Property(row => row.Title).HasColumnName("title").HasMaxLength(120);
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<AgentInstanceRow>()
                .WithMany()
                .HasForeignKey(row => new { row.OwnerUserId, row.AgentId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(row => row.Messages)
                .WithOne()
                .HasForeignKey(message => new
                {
                    message.OwnerUserId,
                    message.AgentId,
                    message.ConversationId,
                })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessageRow>(entity =>
        {
            entity.ToTable("chat_message", table =>
            {
                table.HasCheckConstraint(
                    "ck_chat_message_role",
                    "role IN ('User', 'Assistant')");
            });
            entity.HasKey(row => new
            {
                row.OwnerUserId,
                row.AgentId,
                row.ConversationId,
                row.MessageId,
            });
            entity.HasIndex(row => new { row.OwnerUserId, row.ConversationId, row.Sequence }).IsUnique();
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.ConversationId).HasColumnName("conversation_id");
            entity.Property(row => row.MessageId).HasColumnName("message_id");
            entity.Property(row => row.Role).HasColumnName("role");
            entity.Property(row => row.Content).HasColumnName("content");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.Sequence).HasColumnName("sequence").UseIdentityAlwaysColumn();
            entity.HasMany(row => row.Sources)
                .WithOne()
                .HasForeignKey(source => new
                {
                    source.OwnerUserId,
                    source.AgentId,
                    source.ConversationId,
                    source.MessageId,
                })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessageSourceRow>(entity =>
        {
            entity.ToTable("chat_message_source");
            entity.HasKey(row => new
            {
                row.OwnerUserId,
                row.AgentId,
                row.ConversationId,
                row.MessageId,
                row.Ordinal,
            });
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.ConversationId).HasColumnName("conversation_id");
            entity.Property(row => row.MessageId).HasColumnName("message_id");
            entity.Property(row => row.Ordinal).HasColumnName("ordinal");
            entity.Property(row => row.Title).HasColumnName("title").HasMaxLength(300);
            entity.Property(row => row.Url).HasColumnName("url").HasMaxLength(2048);
            entity.Property(row => row.Snippet).HasColumnName("snippet").HasMaxLength(500);
        });

        modelBuilder.Entity<ChatTurnRow>(entity =>
        {
            entity.ToTable("chat_turn", table =>
            {
                table.HasCheckConstraint(
                    "ck_chat_turn_status",
                    "status IN ('Pending', 'Completed', 'Failed', 'Cancelled')");
                table.HasCheckConstraint(
                    "ck_chat_turn_error",
                    "char_length(error) > 0");
                table.HasCheckConstraint(
                    "ck_chat_turn_tokens",
                    "(input_tokens IS NULL OR input_tokens >= 0) "
                    + "AND (output_tokens IS NULL OR output_tokens >= 0) "
                    + "AND (actual_units IS NULL OR actual_units >= 0)");
                table.HasCheckConstraint(
                    "ck_chat_turn_completion",
                    "(status = 'Completed' AND assistant_message_id IS NOT NULL "
                    + "AND input_tokens IS NOT NULL AND output_tokens IS NOT NULL "
                    + "AND actual_units IS NOT NULL) "
                    + "OR (status <> 'Completed' AND assistant_message_id IS NULL)");
            });
            entity.HasKey(row => row.TurnId);
            entity.HasIndex(row => new
            {
                row.OwnerUserId,
                row.ConversationId,
                row.IdempotencyKey,
            }).IsUnique();
            entity.HasIndex(row => new { row.OwnerUserId, row.ConversationId, row.CreatedAt });
            entity.HasIndex(row => new { row.OwnerUserId, row.ConversationId })
                .HasDatabaseName("chat_turn_one_pending_uidx")
                .HasFilter("status = 'Pending'")
                .IsUnique();
            entity.Property(row => row.TurnId).HasColumnName("turn_id");
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.ConversationId).HasColumnName("conversation_id");
            entity.Property(row => row.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
            entity.Property(row => row.UserMessageId).HasColumnName("user_message_id");
            entity.Property(row => row.AssistantMessageId).HasColumnName("assistant_message_id");
            entity.Property(row => row.Status).HasColumnName("status");
            entity.Property(row => row.Error).HasColumnName("error");
            entity.Property(row => row.ReservationId).HasColumnName("reservation_id");
            entity.Property(row => row.ReservationRetained).HasColumnName("reservation_retained");
            entity.Property(row => row.InputTokens).HasColumnName("input_tokens");
            entity.Property(row => row.OutputTokens).HasColumnName("output_tokens");
            entity.Property(row => row.ActualUnits).HasColumnName("actual_units");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<ConversationRow>()
                .WithMany()
                .HasForeignKey(row => new
                {
                    row.OwnerUserId,
                    row.AgentId,
                    row.ConversationId,
                })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatCompletionDraftRow>(entity =>
        {
            entity.ToTable("chat_completion_draft", table =>
            {
                table.HasCheckConstraint(
                    "ck_chat_completion_draft_content",
                    "char_length(content) > 0");
                table.HasCheckConstraint(
                    "ck_chat_completion_draft_units",
                    "input_tokens >= 0 AND output_tokens >= 0 AND actual_units >= 0");
            });
            entity.HasKey(row => row.TurnId);
            entity.HasIndex(row => row.CreatedAt);
            entity.Property(row => row.TurnId).HasColumnName("turn_id");
            entity.Property(row => row.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(row => row.AgentId).HasColumnName("agent_id");
            entity.Property(row => row.ConversationId).HasColumnName("conversation_id");
            entity.Property(row => row.AssistantMessageId).HasColumnName("assistant_message_id");
            entity.Property(row => row.ReservationId).HasColumnName("reservation_id");
            entity.Property(row => row.Content).HasColumnName("content");
            entity.Property(row => row.SourcesJson).HasColumnName("sources_json");
            entity.Property(row => row.InputTokens).HasColumnName("input_tokens");
            entity.Property(row => row.OutputTokens).HasColumnName("output_tokens");
            entity.Property(row => row.ActualUnits).HasColumnName("actual_units");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.RecoveredAt).HasColumnName("recovered_at");
            entity.HasOne<ChatTurnRow>()
                .WithOne()
                .HasForeignKey<ChatCompletionDraftRow>(row => row.TurnId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
