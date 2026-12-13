namespace Sereinwhile.Persistence;

/// <summary>
/// Relational rows for the Agent control plane. These are adapter-local types;
/// the domain stays free of EF Core attributes and tracking concerns.
/// </summary>
internal sealed class AgentInstanceRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public long Version { get; set; }

    public int PolicyVersion { get; set; }

    public string ModelProvider { get; set; } = string.Empty;

    public string ModelId { get; set; } = string.Empty;

    public string SecretKeyName { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<AgentGrantRow> Grants { get; set; } = [];

    public List<AgentBudgetAllocationRow> Budgets { get; set; } = [];
}

internal sealed class AgentGrantRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string GrantId { get; set; } = string.Empty;

    public string Capability { get; set; } = string.Empty;

    public string Operation { get; set; } = string.Empty;

    public string Purpose { get; set; } = string.Empty;

    public string ScopeKind { get; set; } = string.Empty;

    public string? ScopeId { get; set; }

    public string? ScopePath { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public string ApprovalMode { get; set; } = string.Empty;

    public int PolicyVersion { get; set; }

    public bool Revoked { get; set; }

    public DateTimeOffset RegisteredAt { get; set; }
}

internal sealed class AgentBudgetAllocationRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string Category { get; set; } = string.Empty;

    public long LimitUnits { get; set; }
}

/// <summary>
/// Durable hard-budget partition. The counters are the authoritative ledger;
/// they are never reconstructed from a fresh allocation on restart.
/// </summary>
internal sealed class BudgetPartitionRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string Category { get; set; } = string.Empty;

    public long LimitUnits { get; set; }

    public long SettledActualUnits { get; set; }

    public long ReservedUnits { get; set; }

    public long Version { get; set; }
}

/// <summary>
/// Durable reservation. It stores the identifiers and usage needed to settle an
/// operation after restart, never a prompt body, credential or approval reference.
/// </summary>
internal sealed class BudgetReservationRow
{
    public string ReservationId { get; set; } = string.Empty;

    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string Category { get; set; } = string.Empty;

    public string AuthorizationTicketId { get; set; } = string.Empty;

    public string GrantId { get; set; } = string.Empty;

    public string RequestId { get; set; } = string.Empty;

    public string Capability { get; set; } = string.Empty;

    public string Operation { get; set; } = string.Empty;

    public string Purpose { get; set; } = string.Empty;

    public string ScopeKind { get; set; } = string.Empty;

    public string? ScopeId { get; set; }

    public string? ScopePath { get; set; }

    public string ApprovalMode { get; set; } = string.Empty;

    public int PolicyVersion { get; set; }

    public long ReservedUnits { get; set; }

    public long? ActualUnits { get; set; }

    public string State { get; set; } = string.Empty;

    public bool ExecutionStarted { get; set; }

    public DateTimeOffset? ExecutionStartedAt { get; set; }

    public string? PermitId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? SettledAt { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public long? InputPriceUnitsPerMillionTokens { get; set; }

    public long? OutputPriceUnitsPerMillionTokens { get; set; }
}

internal sealed class BudgetUsageReceiptRow
{
    public string ReservationId { get; set; } = string.Empty;

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public long ActualUnits { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}

internal sealed class AgentCommandReceiptRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public string CommandId { get; set; } = string.Empty;

    public string CommandType { get; set; } = string.Empty;

    public string PayloadHash { get; set; } = string.Empty;

    public long ResultVersion { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}

internal sealed class AgentAuditEventRow
{
    public string AuditId { get; set; } = string.Empty;

    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public string Action { get; set; } = string.Empty;

    public string Outcome { get; set; } = string.Empty;

    public string PolicyError { get; set; } = string.Empty;

    public long Version { get; set; }

    public string? Capability { get; set; }

    public string? Operation { get; set; }

    public string? GrantId { get; set; }

    public string? RequestId { get; set; }

    public long AmountUnits { get; set; }
}

/// <summary>
/// One owner- and Agent-scoped conversation. The composite key includes the Agent
/// so a conversation can never be read or used under another Agent.
/// </summary>
internal sealed class ConversationRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public Guid ConversationId { get; set; }

    public string Title { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<ChatMessageRow> Messages { get; set; } = [];
}

internal sealed class ChatMessageRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }

    public string Role { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public long Sequence { get; set; }

    public List<ChatMessageSourceRow> Sources { get; set; } = [];
}

internal sealed class ChatMessageSourceRow
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }

    public int Ordinal { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public string? Snippet { get; set; }
}

/// <summary>
/// A settled provider completion that has not yet been attached to its chat
/// turn. It is internal-only and is deleted once the turn is completed.
/// </summary>
internal sealed class ChatCompletionDraftRow
{
    public Guid TurnId { get; set; }

    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid AssistantMessageId { get; set; }

    public string? ReservationId { get; set; }

    public string Content { get; set; } = string.Empty;

    public string SourcesJson { get; set; } = "[]";

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public long ActualUnits { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? RecoveredAt { get; set; }
}

internal sealed class ChatTurnRow
{
    public Guid TurnId { get; set; }

    public string OwnerUserId { get; set; } = string.Empty;

    public Guid AgentId { get; set; }

    public Guid ConversationId { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public Guid UserMessageId { get; set; }

    public Guid? AssistantMessageId { get; set; }

    public string Status { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;

    public string? ReservationId { get; set; }

    public bool ReservationRetained { get; set; }

    public int? InputTokens { get; set; }

    public int? OutputTokens { get; set; }

    public long? ActualUnits { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
