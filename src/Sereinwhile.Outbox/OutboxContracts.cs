namespace Sereinwhile.Outbox;

/// <summary>
/// One durable outbox event. Payload is the JSON text already stored in the
/// outbox; the consumer treats it as opaque data and never logs it.
/// </summary>
public sealed record OutboxEnvelope(
    Guid TenantId,
    Guid EventId,
    string EventType,
    string Payload,
    DateTimeOffset OccurredAt);

/// <summary>
/// A consumer handler returns stable effect keys. The consumer inserts the
/// receipt and effects in one PostgreSQL transaction; a retry after a crash is
/// therefore at-least-once for the handler, while the receipt/effect tables keep
/// application effects idempotent.
/// </summary>
public interface IOutboxHandler
{
    ValueTask<IReadOnlyList<string>> HandleAsync(
        OutboxEnvelope envelope,
        CancellationToken cancellationToken);
}

public enum OutboxError
{
    None = 0,
    InvalidRequest,
    HandlerFailed,
    StoreFailure,
}

public sealed record OutboxBatchResult(
    OutboxError Error,
    int Claimed,
    int Processed,
    int Skipped,
    string? Detail = null)
{
    public static OutboxBatchResult Empty { get; } = new(
        OutboxError.None,
        Claimed: 0,
        Processed: 0,
        Skipped: 0);
}

public sealed record OutboxStats(
    int Pending,
    int Processed,
    int Receipts,
    int Effects);
