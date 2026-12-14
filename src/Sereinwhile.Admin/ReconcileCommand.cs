using System.Data;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.Chat;

namespace Sereinwhile.Admin;

/// <summary>
/// Option A residual report and safe operator reconciliation. Dry-run is the
/// default. --apply only removes redundant completion drafts for matching
/// Completed turns and marks stale Pending turns with Settled reservations and
/// no draft as Failed/Interrupted; the budget ledger is never mutated.
/// </summary>
internal static class ReconcileCommand
{
    private const int DefaultStaleMinutes = 15;

    private const string SettledWithoutChatSql =
        """
        SELECT r.owner_user_id, r.agent_id, r.reservation_id, r.actual_units, r.settled_at
        FROM sereinwhile.budget_reservation AS r
        WHERE r.state = 'Settled'
          AND r.owner_user_id = @owner
          AND NOT EXISTS (
              SELECT 1
              FROM sereinwhile.chat_turn AS t
              JOIN sereinwhile.chat_message AS m
                ON m.owner_user_id = t.owner_user_id
               AND m.agent_id = t.agent_id
               AND m.conversation_id = t.conversation_id
               AND m.message_id = t.assistant_message_id
              WHERE t.reservation_id = r.reservation_id
                AND t.status = 'Completed')
        ORDER BY r.settled_at, r.reservation_id
        """;

    private const string UnfinalizedTurnsBaseSql =
        """
        SELECT t.owner_user_id, t.agent_id, t.conversation_id, t.turn_id, t.status, t.error,
               t.reservation_id, t.reservation_retained, t.created_at, t.updated_at,
               r.state,
               {0}
        FROM sereinwhile.chat_turn AS t
        LEFT JOIN sereinwhile.budget_reservation AS r
          ON r.reservation_id = t.reservation_id
         AND r.owner_user_id = t.owner_user_id
         AND r.agent_id = t.agent_id
        WHERE t.owner_user_id = @owner
          AND t.status <> 'Completed'
          AND (t.reservation_id IS NOT NULL OR t.reservation_retained = true)
        ORDER BY t.created_at, t.turn_id
        """;

    private const string HasDraftExpression =
        "(SELECT EXISTS (SELECT 1 FROM sereinwhile.chat_completion_draft AS d WHERE d.turn_id = t.turn_id))";

    private const string DraftsSql =
        """
        SELECT d.owner_user_id, d.agent_id, d.conversation_id, d.turn_id,
               d.assistant_message_id, d.reservation_id, d.created_at, d.recovered_at,
               d.sources_json,
               t.turn_id IS NOT NULL, t.owner_user_id, t.agent_id, t.conversation_id,
               t.status, t.assistant_message_id, r.state
        FROM sereinwhile.chat_completion_draft AS d
        LEFT JOIN sereinwhile.chat_turn AS t ON t.turn_id = d.turn_id
        LEFT JOIN sereinwhile.budget_reservation AS r
          ON r.reservation_id = d.reservation_id
         AND r.owner_user_id = d.owner_user_id
        WHERE d.owner_user_id = @owner
        ORDER BY d.created_at, d.turn_id
        """;

    private const string DeleteCompletedDraftsSql =
        """
        DELETE FROM sereinwhile.chat_completion_draft AS d
        USING sereinwhile.chat_turn AS t
        WHERE d.owner_user_id = @owner
          AND d.turn_id = t.turn_id
          AND t.owner_user_id = @owner
          AND d.owner_user_id = t.owner_user_id
          AND d.agent_id = t.agent_id
          AND d.conversation_id = t.conversation_id
          AND t.status = 'Completed'
          AND t.assistant_message_id = d.assistant_message_id
        RETURNING d.turn_id
        """;

    private const string UpdateStalePendingWithDraftSql =
        """
        UPDATE sereinwhile.chat_turn AS t
        SET status = 'Failed',
            error = 'Interrupted',
            reservation_retained = false,
            updated_at = @now
        FROM sereinwhile.budget_reservation AS r
        WHERE t.owner_user_id = @owner
          AND t.status = 'Pending'
          AND t.reservation_id = r.reservation_id
          AND r.owner_user_id = t.owner_user_id
          AND r.agent_id = t.agent_id
          AND r.state = 'Settled'
          AND t.updated_at < @staleBefore
          AND NOT EXISTS (
              SELECT 1
              FROM sereinwhile.chat_completion_draft AS d
              WHERE d.turn_id = t.turn_id)
        RETURNING t.turn_id
        """;

    private const string UpdateStalePendingWithoutDraftSql =
        """
        UPDATE sereinwhile.chat_turn AS t
        SET status = 'Failed',
            error = 'Interrupted',
            reservation_retained = false,
            updated_at = @now
        FROM sereinwhile.budget_reservation AS r
        WHERE t.owner_user_id = @owner
          AND t.status = 'Pending'
          AND t.reservation_id = r.reservation_id
          AND r.owner_user_id = t.owner_user_id
          AND r.agent_id = t.agent_id
          AND r.state = 'Settled'
          AND t.updated_at < @staleBefore
        RETURNING t.turn_id
        """;

    public static async Task<int> RunAsync(
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, "apply", "stale-minutes");
        bool apply = ReadFlag(options, "apply");
        int staleMinutes = ReadStaleMinutes(options);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset staleBefore = now.AddMinutes(-staleMinutes);

        await using var connection = new NpgsqlConnection(config.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(apply ? IsolationLevel.ReadCommitted : IsolationLevel.RepeatableRead)
            .ConfigureAwait(false);

        bool hasDraftTable = await TableExistsAsync(connection, transaction, "sereinwhile.chat_completion_draft")
            .ConfigureAwait(false);

        var deletedDrafts = new List<Guid>();
        var finalizedTurns = new List<Guid>();
        if (apply)
        {
            if (hasDraftTable)
            {
                await using var delete = new NpgsqlCommand(DeleteCompletedDraftsSql, connection, transaction);
                delete.Parameters.AddWithValue("owner", config.OwnerUserId);
                await using NpgsqlDataReader reader = await delete.ExecuteReaderAsync().ConfigureAwait(false);
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    deletedDrafts.Add(reader.GetFieldValue<Guid>(0));
                }
            }

            await using var update = new NpgsqlCommand(
                hasDraftTable ? UpdateStalePendingWithDraftSql : UpdateStalePendingWithoutDraftSql,
                connection,
                transaction);
            update.Parameters.AddWithValue("owner", config.OwnerUserId);
            AddTimestamp(update, "staleBefore", staleBefore);
            AddTimestamp(update, "now", now);
            await using NpgsqlDataReader updateReader = await update.ExecuteReaderAsync().ConfigureAwait(false);
            while (await updateReader.ReadAsync().ConfigureAwait(false))
            {
                finalizedTurns.Add(updateReader.GetFieldValue<Guid>(0));
            }
        }

        var settledWithoutChat = new List<SettledWithoutChat>();
        await using (var command = new NpgsqlCommand(SettledWithoutChatSql, connection, transaction))
        {
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                settledWithoutChat.Add(new SettledWithoutChat(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    reader.GetFieldValue<DateTimeOffset>(4)));
            }
        }

        string unfinalizedSql = string.Format(
            CultureInfo.InvariantCulture,
            UnfinalizedTurnsBaseSql,
            hasDraftTable ? HasDraftExpression : "false");
        var unfinalized = new List<UnfinalizedTurn>();
        await using (var command = new NpgsqlCommand(unfinalizedSql, connection, transaction))
        {
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                string? reservationId = reader.IsDBNull(6) ? null : reader.GetString(6);
                string? reservationState = reader.IsDBNull(10) ? null : reader.GetString(10);
                DateTimeOffset updatedAt = reader.GetFieldValue<DateTimeOffset>(9);
                bool hasDraft = reader.GetBoolean(11);
                bool repairable = string.Equals(reader.GetString(4), "Pending", StringComparison.Ordinal)
                    && string.Equals(reservationState, "Settled", StringComparison.Ordinal)
                    && !hasDraft
                    && updatedAt < staleBefore;
                unfinalized.Add(new UnfinalizedTurn(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetFieldValue<Guid>(2),
                    reader.GetFieldValue<Guid>(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reservationId,
                    reader.GetBoolean(7),
                    reader.GetFieldValue<DateTimeOffset>(8),
                    updatedAt,
                    reservationState,
                    hasDraft,
                    repairable,
                    repairable ? "mark_failed_interrupted" : null));
            }
        }

        var drafts = new List<CompletionDraft>();
        if (hasDraftTable)
        {
            await using var command = new NpgsqlCommand(DraftsSql, connection, transaction);
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                drafts.Add(ReadDraft(reader));
            }
        }

        await transaction.CommitAsync().ConfigureAwait(false);

        var report = new ReconcileReport(
            OwnerUserId: config.OwnerUserId,
            DryRun: !apply,
            Applied: apply,
            StaleMinutes: staleMinutes,
            StaleCutoff: staleBefore,
            DraftTablePresent: hasDraftTable,
            SettledReservationsWithoutCompletedChatTurn: settledWithoutChat,
            UnfinalizedTurns: unfinalized,
            CompletionDrafts: drafts,
            Repairs: new RepairSummary(apply, deletedDrafts, finalizedTurns));
        Console.WriteLine(JsonSerializer.Serialize(report, AdminCli.JsonOptions));
        return 0;
    }

    private static CompletionDraft ReadDraft(NpgsqlDataReader reader)
    {
        string draftOwner = reader.GetString(0);
        Guid draftAgent = reader.GetFieldValue<Guid>(1);
        Guid draftConversation = reader.GetFieldValue<Guid>(2);
        Guid turnId = reader.GetFieldValue<Guid>(3);
        Guid assistantMessageId = reader.GetFieldValue<Guid>(4);
        string? reservationId = reader.IsDBNull(5) ? null : reader.GetString(5);
        DateTimeOffset createdAt = reader.GetFieldValue<DateTimeOffset>(6);
        DateTimeOffset? recoveredAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7);
        string sourcesJson = reader.GetString(8);
        bool turnPresent = reader.GetBoolean(9);
        string? turnOwner = reader.IsDBNull(10) ? null : reader.GetString(10);
        Guid? turnAgent = reader.IsDBNull(11) ? null : reader.GetFieldValue<Guid>(11);
        Guid? turnConversation = reader.IsDBNull(12) ? null : reader.GetFieldValue<Guid>(12);
        string? turnStatus = reader.IsDBNull(13) ? null : reader.GetString(13);
        Guid? turnAssistantMessageId = reader.IsDBNull(14) ? null : reader.GetFieldValue<Guid>(14);
        string? reservationState = reader.IsDBNull(15) ? null : reader.GetString(15);

        string? conflictReason;
        string disposition;
        bool repairable = false;
        if (!turnPresent)
        {
            conflictReason = "turn_missing";
            disposition = "conflict";
        }
        else if (!string.Equals(draftOwner, turnOwner, StringComparison.Ordinal)
            || draftAgent != turnAgent
            || draftConversation != turnConversation)
        {
            conflictReason = "turn_scope_mismatch";
            disposition = "conflict";
        }
        else if (string.Equals(turnStatus, "Completed", StringComparison.Ordinal))
        {
            if (turnAssistantMessageId == assistantMessageId)
            {
                conflictReason = null;
                disposition = "redundant_completed_draft";
                repairable = true;
            }
            else
            {
                conflictReason = "completed_assistant_mismatch";
                disposition = "conflict";
            }
        }
        else if (string.Equals(turnStatus, "Pending", StringComparison.Ordinal))
        {
            if (reservationId is not null
                && !string.Equals(reservationState, "Settled", StringComparison.Ordinal)
                && !string.Equals(reservationState, "Released", StringComparison.Ordinal))
            {
                conflictReason = reservationState is null ? "reservation_missing" : "reservation_unresolved";
                disposition = "conflict";
            }
            else if (!TryValidateSources(sourcesJson))
            {
                conflictReason = "invalid_sources";
                disposition = "conflict";
            }
            else if (recoveredAt is not null)
            {
                conflictReason = "recovered_conflict";
                disposition = "conflict";
            }
            else
            {
                conflictReason = null;
                disposition = "recoverable_pending";
            }
        }
        else
        {
            conflictReason = $"terminal_turn_{(turnStatus ?? "unknown").ToLowerInvariant()}";
            disposition = "conflict";
        }

        return new CompletionDraft(
            draftOwner,
            draftAgent,
            draftConversation,
            turnId,
            assistantMessageId,
            reservationId,
            createdAt,
            recoveredAt,
            turnStatus,
            reservationState,
            conflictReason is not null,
            conflictReason,
            disposition,
            repairable,
            repairable ? "delete_redundant_completed_draft" : null);
    }

    private static bool TryValidateSources(string json)
    {
        try
        {
            List<ChatSourceReference?>? parsed = JsonSerializer.Deserialize<List<ChatSourceReference?>>(json);
            if (parsed is null)
            {
                return false;
            }

            foreach (ChatSourceReference? source in parsed)
            {
                if (source is null
                    || !ChatSourceReference.TryCreate(
                        source.Title,
                        source.Url,
                        source.Snippet,
                        out ChatSourceReference? validated)
                    || validated is null)
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<bool> TableExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string qualifiedTable)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection, transaction);
        command.Parameters.AddWithValue("name", qualifiedTable);
        object? result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is true;
    }

    private static int ReadStaleMinutes(IReadOnlyDictionary<string, string?> options)
    {
        if (!options.TryGetValue("stale-minutes", out string? raw))
        {
            return DefaultStaleMinutes;
        }

        if (raw is null
            || !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value is < 1 or > 10_080)
        {
            throw new AdminUsageException("--stale-minutes must be an integer between 1 and 10080.");
        }

        return value;
    }

    private static bool ReadFlag(IReadOnlyDictionary<string, string?> options, string name)
    {
        if (!options.TryGetValue(name, out string? value))
        {
            return false;
        }

        if (value is not null)
        {
            throw new AdminUsageException($"--{name} does not take a value.");
        }

        return true;
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private static void CheckOptions(
        IReadOnlyDictionary<string, string?> options,
        params string[] allowed)
    {
        foreach (string key in options.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw new AdminUsageException($"Unknown option '--{key}'.");
            }
        }
    }

    private sealed record ReconcileReport(
        string OwnerUserId,
        bool DryRun,
        bool Applied,
        int StaleMinutes,
        DateTimeOffset StaleCutoff,
        bool DraftTablePresent,
        IReadOnlyList<SettledWithoutChat> SettledReservationsWithoutCompletedChatTurn,
        IReadOnlyList<UnfinalizedTurn> UnfinalizedTurns,
        IReadOnlyList<CompletionDraft> CompletionDrafts,
        RepairSummary Repairs);

    private sealed record RepairSummary(
        bool Applied,
        IReadOnlyList<Guid> DeletedCompletedTurnDrafts,
        IReadOnlyList<Guid> FinalizedPendingSettledTurns);

    private sealed record SettledWithoutChat(
        string OwnerUserId,
        Guid AgentId,
        string ReservationId,
        long ActualUnits,
        DateTimeOffset SettledAt);

    private sealed record UnfinalizedTurn(
        string OwnerUserId,
        Guid AgentId,
        Guid ConversationId,
        Guid TurnId,
        string Status,
        string Error,
        string? ReservationId,
        bool ReservationRetained,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        string? ReservationState,
        bool HasDraft,
        bool Repairable,
        string? RepairKind);

    private sealed record CompletionDraft(
        string OwnerUserId,
        Guid AgentId,
        Guid ConversationId,
        Guid TurnId,
        Guid AssistantMessageId,
        string? ReservationId,
        DateTimeOffset CreatedAt,
        DateTimeOffset? RecoveredAt,
        string? TurnStatus,
        string? ReservationState,
        bool Conflict,
        string? ConflictReason,
        string Disposition,
        bool Repairable,
        string? RepairKind);
}
