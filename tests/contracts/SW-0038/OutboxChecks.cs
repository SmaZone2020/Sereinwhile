using System.Text.Json;
using Npgsql;
using Sereinwhile.Outbox;

namespace SW0038.OutboxChecks;

internal static class OutboxChecks
{
    private const string TenantName = "outbox-test";
    private const string ConsumerId = "projection-test";
    private static readonly Guid TenantId = Guid.Parse("7a1f3c0e-0d1b-4a6e-9a51-000000000038");
    private static readonly Guid EventOne = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid EventTwo = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid EventThree = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid EventFour = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly Guid EventFive = Guid.Parse("55555555-5555-4555-8555-555555555555");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T05:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task RunAsync(string connectionString)
    {
        await OutboxSchema.ApplyAsync(connectionString).ConfigureAwait(false);
        await SeedAsync(connectionString, EventOne, """{"value":1}""").ConfigureAwait(false);
        var consumer = new PostgresOutboxConsumer(connectionString, ConsumerId);
        var calls = 0;
        var handler = new DelegateHandler(_ =>
        {
            calls++;
            return ValueTask.FromResult<IReadOnlyList<string>>(["effect-one"]);
        });
        OutboxBatchResult first = await consumer.ConsumeBatchAsync(10, Now, handler, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.None, first.Error, "The first batch succeeds.");
        Check.Equal(1, first.Claimed, "The first event is claimed.");
        Check.Equal(1, first.Processed, "The first event is applied.");
        Check.Equal(0, first.Skipped, "The first event is not skipped.");
        Check.Equal(1, calls, "The handler is called once.");
        OutboxStats stats = await consumer.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        Check.Equal(0, stats.Pending, "No event remains pending.");
        Check.Equal(1, stats.Processed, "One event is processed.");
        Check.Equal(1, stats.Receipts, "One receipt exists.");
        Check.Equal(1, stats.Effects, "One effect exists.");

        OutboxBatchResult empty = await consumer.ConsumeBatchAsync(10, Now, handler, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.None, empty.Error, "An empty batch is successful.");
        Check.Equal(0, empty.Claimed, "The processed event is not claimed again.");

        await MarkUnprocessedAsync(connectionString, EventOne).ConfigureAwait(false);
        var skippedCalls = 0;
        var skippingHandler = new DelegateHandler(_ =>
        {
            skippedCalls++;
            return ValueTask.FromResult<IReadOnlyList<string>>(["effect-one"]);
        });
        OutboxBatchResult redelivered = await consumer
            .ConsumeBatchAsync(10, Now.AddMinutes(1), skippingHandler, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.None, redelivered.Error, "A redelivered event is acknowledged.");
        Check.Equal(1, redelivered.Claimed, "The redelivered event is claimed.");
        Check.Equal(0, redelivered.Processed, "The redelivered event is not applied again.");
        Check.Equal(1, redelivered.Skipped, "The redelivered event is skipped.");
        Check.Equal(0, skippedCalls, "The handler is not called for an existing receipt.");
        OutboxStats afterRedelivery = await consumer.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        Check.Equal(1, afterRedelivery.Effects, "Redelivery does not duplicate the effect.");

        await SeedAsync(connectionString, EventTwo, """{"value":2}""").ConfigureAwait(false);
        var failing = new DelegateHandler(_ => throw new InvalidOperationException("synthetic handler failure"));
        OutboxBatchResult failed = await consumer.ConsumeBatchAsync(10, Now.AddMinutes(2), failing, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.HandlerFailed, failed.Error, "A handler failure is typed.");
        OutboxStats afterFailure = await consumer.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        Check.Equal(1, afterFailure.Pending, "A failed event remains pending.");
        Check.Equal(1, afterFailure.Receipts, "A failed handler writes no receipt.");
        Check.Equal(1, afterFailure.Effects, "A failed handler writes no effect.");

        var retry = new DelegateHandler(_ => ValueTask.FromResult<IReadOnlyList<string>>(["effect-two"]));
        OutboxBatchResult recovered = await consumer.ConsumeBatchAsync(10, Now.AddMinutes(3), retry, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.None, recovered.Error, "The failed event can be retried.");
        Check.Equal(1, recovered.Processed, "The retried event is applied once.");

        await SeedAsync(connectionString, EventThree, """{"value":3}""").ConfigureAwait(false);
        var concurrentCalls = 0;
        var concurrentHandler = new DelegateHandler(_ =>
        {
            Interlocked.Increment(ref concurrentCalls);
            return ValueTask.FromResult<IReadOnlyList<string>>(["effect-three"]);
        });
        var firstConsumer = new PostgresOutboxConsumer(connectionString, ConsumerId);
        var secondConsumer = new PostgresOutboxConsumer(connectionString, ConsumerId);
        OutboxBatchResult[] concurrent = await Task.WhenAll(
                firstConsumer.ConsumeBatchAsync(1, Now.AddMinutes(4), concurrentHandler, CancellationToken.None).AsTask(),
                secondConsumer.ConsumeBatchAsync(1, Now.AddMinutes(4), concurrentHandler, CancellationToken.None).AsTask())
            .ConfigureAwait(false);
        Check.Equal(1, concurrent.Sum(result => result.Processed), "One concurrent consumer applies the event.");
        Check.Equal(1, concurrentCalls, "The concurrent handler is called once.");

        await SeedAsync(connectionString, EventFour, """{"value":4}""").ConfigureAwait(false);
        var invalid = new DelegateHandler(_ => ValueTask.FromResult<IReadOnlyList<string>>([string.Empty]));
        OutboxBatchResult invalidResult = await consumer
            .ConsumeBatchAsync(10, Now.AddMinutes(5), invalid, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxError.HandlerFailed, invalidResult.Error, "An invalid effect key is rejected.");
        OutboxStats finalStats = await consumer.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        Check.Equal(1, finalStats.Pending, "The invalid event remains pending.");
        Check.Equal(3, finalStats.Effects, "Only three valid effects were written.");

        var writer = new PostgresOutboxWriter(connectionString);
        var produced = new OutboxEnvelope(
            TenantId,
            EventFive,
            "test.producer",
            """{"value":5}""",
            Now.AddMinutes(6));
        OutboxWriteResult written = await writer.WriteAsync(produced, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxWriteError.None, written.Error, "The producer writes an event.");
        Check.Equal(EventFive, written.Event?.EventId, "The produced event id round-trips.");
        using (JsonDocument payload = JsonDocument.Parse(written.Event?.Payload ?? "null"))
        {
            Check.Equal(5, payload.RootElement.GetProperty("value").GetInt32(), "The produced payload round-trips.");
        }

        OutboxWriteResult duplicate = await writer.WriteAsync(produced, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(OutboxWriteError.Duplicate, duplicate.Error, "A repeated event id is a duplicate.");
        Check.Equal(EventFive, duplicate.Event?.EventId, "The existing event is returned.");

        OutboxWriteResult invalidPayload = await writer.WriteAsync(
            produced with { Payload = "not-json" },
            CancellationToken.None).ConfigureAwait(false);
        Check.Equal(OutboxWriteError.InvalidRequest, invalidPayload.Error, "Invalid JSON is rejected.");

        OutboxWriteResult invalidId = await writer.WriteAsync(
            produced with { EventId = Guid.Empty },
            CancellationToken.None).ConfigureAwait(false);
        Check.Equal(OutboxWriteError.InvalidRequest, invalidId.Error, "An empty event id is rejected.");

        OutboxStats afterProducer = await consumer.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        Check.Equal(2, afterProducer.Pending, "The produced event is pending until a consumer applies it.");
        Check.Equal(3, afterProducer.Processed, "The producer does not mark its event processed.");
    }

    private static async Task SeedAsync(
        string connectionString,
        Guid eventId,
        string payload)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using (NpgsqlCommand tenant = new(
            "INSERT INTO sereinwhile.tenant (tenant_id, name) VALUES (@tenant, @name) ON CONFLICT DO NOTHING",
            connection))
        {
            tenant.Parameters.AddWithValue("tenant", TenantId);
            tenant.Parameters.AddWithValue("name", TenantName);
            await tenant.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await using NpgsqlCommand insert = new(
            "INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload, occurred_at) "
            + "VALUES (@tenant, @event, 'test.event', @payload::jsonb, @now)",
            connection);
        insert.Parameters.AddWithValue("tenant", TenantId);
        insert.Parameters.AddWithValue("event", eventId);
        insert.Parameters.AddWithValue("payload", payload);
        insert.Parameters.AddWithValue("now", Now);
        await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task MarkUnprocessedAsync(string connectionString, Guid eventId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using NpgsqlCommand update = new(
            "UPDATE sereinwhile.outbox SET processed = false, processed_at = NULL WHERE event_id = @event",
            connection);
        update.Parameters.AddWithValue("event", eventId);
        await update.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private sealed class DelegateHandler(
        Func<OutboxEnvelope, ValueTask<IReadOnlyList<string>>> handler) : IOutboxHandler
    {
        public ValueTask<IReadOnlyList<string>> HandleAsync(
            OutboxEnvelope envelope,
            CancellationToken cancellationToken) =>
            handler(envelope);
    }
}
