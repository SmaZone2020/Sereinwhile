using System.Globalization;
using Npgsql;

namespace Sereinwhile.Persistence;

/// <summary>
/// Bounded owner-scoped host audit row. Only identifiers, typed category/action
/// names, bounded resource prefixes and typed outcomes are ever stored here.
/// </summary>
public sealed record HostAuditRecord(
    string AuditId,
    string OwnerUserId,
    Guid? AgentId,
    DateTimeOffset OccurredAt,
    string Category,
    string Action,
    string? TargetKind,
    string? TargetId,
    string? ResourcePrefix,
    string? ToolClass,
    string Outcome,
    string? ErrorCode);

public sealed record HostAuditPage(IReadOnlyList<HostAuditRecord> Events, string? NextCursor);

/// <summary>
/// PostgreSQL adapter for the durable host audit table. Every query and write is
/// parameterized and owner-scoped; no secret, prompt, reasoning or tool
/// argument/result is accepted by this store.
/// </summary>
public sealed class HostAuditStore
{
    public const int MaximumAuditIdLength = 128;
    public const int MaximumActionLength = 128;
    public const int MaximumOutcomeLength = 128;
    public const int MaximumTargetKindLength = 64;
    public const int MaximumTargetIdLength = 256;
    public const int MaximumResourcePrefixLength = 512;
    public const int MaximumPageSize = 200;

    private readonly string _connectionString;

    public HostAuditStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public static bool IsValidCategory(string? category) =>
        category is "management" or "tool" or "radar" or "auth" or "communication" or "workspace";

    public static bool IsValidToolClass(string? toolClass) =>
        toolClass is null or "ReadOnly" or "Mutating" or "External";

    public async Task AppendAsync(HostAuditRecord record, CancellationToken cancellationToken = default)
    {
        Validate(record);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.host_audit_event (
                audit_id, owner_user_id, agent_id, occurred_at, category, action,
                target_kind, target_id, resource_prefix, tool_class, outcome, error_code)
            VALUES (
                @audit, @owner, @agent, @occurredAt, @category, @action,
                @targetKind, @targetId, @resourcePrefix, @toolClass, @outcome, @errorCode)
            """,
            connection);
        AddRecord(command, record);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateOutcomeAsync(
        string auditId,
        string ownerUserId,
        string outcome,
        string? errorCode,
        CancellationToken cancellationToken = default)
    {
        if (!IsBoundedText(auditId, MaximumAuditIdLength)
            || !IsBoundedText(ownerUserId, 256)
            || !IsBoundedText(outcome, MaximumOutcomeLength)
            || (errorCode is not null && !IsBoundedText(errorCode, MaximumOutcomeLength)))
        {
            throw new ArgumentException("The audit outcome update is invalid.");
        }

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.host_audit_event
            SET outcome = @outcome, error_code = @errorCode
            WHERE audit_id = @audit AND owner_user_id = @owner
            """,
            connection);
        command.Parameters.AddWithValue("audit", auditId);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("outcome", outcome);
        command.Parameters.AddWithValue("errorCode", errorCode is null ? DBNull.Value : errorCode);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException("The host audit record was not found.");
        }
    }

    public async Task<HostAuditPage> ReadAsync(
        string ownerUserId,
        string? category,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (!IsBoundedText(ownerUserId, 256)
            || limit is < 1 or > MaximumPageSize
            || (category is not null && !IsValidCategory(category)))
        {
            throw new ArgumentException("The host audit query is invalid.");
        }

        DateTimeOffset? beforeTime = null;
        string? beforeAuditId = null;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out DateTimeOffset parsedTime, out string parsedId))
            {
                throw new ArgumentException("The host audit cursor is invalid.");
            }

            beforeTime = parsedTime;
            beforeAuditId = parsedId;
        }

        const string Select = """
            SELECT audit_id, owner_user_id, agent_id, occurred_at, category, action,
                   target_kind, target_id, resource_prefix, tool_class, outcome, error_code
            FROM sereinwhile.host_audit_event
            WHERE owner_user_id = @owner
            """;
        var sql = new System.Text.StringBuilder(Select);
        if (category is not null)
        {
            sql.Append(" AND category = @category");
        }

        if (beforeTime is not null)
        {
            sql.Append(" AND (occurred_at, audit_id) < (@beforeTime, @beforeAuditId)");
        }

        sql.Append(" ORDER BY occurred_at DESC, audit_id DESC LIMIT @take");

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql.ToString(), connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        if (category is not null)
        {
            command.Parameters.AddWithValue("category", category);
        }

        if (beforeTime is not null)
        {
            command.Parameters.AddWithValue("beforeTime", beforeTime.Value);
            command.Parameters.AddWithValue("beforeAuditId", beforeAuditId!);
        }

        command.Parameters.AddWithValue("take", limit + 1);
        var events = new List<HostAuditRecord>(limit + 1);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(new HostAuditRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<Guid>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        string? nextCursor = null;
        if (events.Count > limit)
        {
            events.RemoveAt(limit);
            HostAuditRecord last = events[^1];
            nextCursor = FormatCursor(last);
        }

        return new HostAuditPage(events, nextCursor);
    }

    public static bool TryParseCursor(string cursor, out DateTimeOffset occurredAt, out string auditId)
    {
        occurredAt = default;
        auditId = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 256)
        {
            return false;
        }

        int separator = cursor.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == cursor.Length - 1)
        {
            return false;
        }

        string ticksText = cursor[..separator];
        string id = cursor[(separator + 1)..];
        if (!long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            || ticks <= 0
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !IsBoundedText(id, MaximumAuditIdLength))
        {
            return false;
        }

        occurredAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        auditId = id;
        return true;
    }

    private static string FormatCursor(HostAuditRecord record) =>
        $"{record.OccurredAt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)}:{record.AuditId}";

    private static void Validate(HostAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!IsBoundedText(record.AuditId, MaximumAuditIdLength)
            || !IsBoundedText(record.OwnerUserId, 256)
            || record.OccurredAt == default
            || !IsValidCategory(record.Category)
            || !IsBoundedText(record.Action, MaximumActionLength)
            || !IsBoundedText(record.Outcome, MaximumOutcomeLength)
            || (record.TargetKind is not null && !IsBoundedText(record.TargetKind, MaximumTargetKindLength))
            || (record.TargetId is not null && !IsBoundedText(record.TargetId, MaximumTargetIdLength))
            || (record.ResourcePrefix is not null && !IsBoundedText(record.ResourcePrefix, MaximumResourcePrefixLength))
            || !IsValidToolClass(record.ToolClass)
            || (record.ErrorCode is not null && !IsBoundedText(record.ErrorCode, MaximumOutcomeLength)))
        {
            throw new ArgumentException("The host audit record is invalid.");
        }
    }

    private static void AddRecord(NpgsqlCommand command, HostAuditRecord record)
    {
        command.Parameters.AddWithValue("audit", record.AuditId);
        command.Parameters.AddWithValue("owner", record.OwnerUserId);
        command.Parameters.AddWithValue("agent", record.AgentId is null ? DBNull.Value : record.AgentId.Value);
        command.Parameters.AddWithValue("occurredAt", record.OccurredAt);
        command.Parameters.AddWithValue("category", record.Category);
        command.Parameters.AddWithValue("action", record.Action);
        command.Parameters.AddWithValue("targetKind", record.TargetKind is null ? DBNull.Value : record.TargetKind);
        command.Parameters.AddWithValue("targetId", record.TargetId is null ? DBNull.Value : record.TargetId);
        command.Parameters.AddWithValue("resourcePrefix", record.ResourcePrefix is null ? DBNull.Value : record.ResourcePrefix);
        command.Parameters.AddWithValue("toolClass", record.ToolClass is null ? DBNull.Value : record.ToolClass);
        command.Parameters.AddWithValue("outcome", record.Outcome);
        command.Parameters.AddWithValue("errorCode", record.ErrorCode is null ? DBNull.Value : record.ErrorCode);
    }

    private static bool IsBoundedText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && !value.Any(char.IsControl);
}
