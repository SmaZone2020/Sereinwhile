using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Sereinwhile.Persistence;

namespace SW0017.ChatChecks;

internal static class MigrationChecks
{
    private const string PreviousMigration = "20261212131119_AddChatConversations";
    private const string Owner = "owner-sw0017-migration";

    public static async Task RunAsync(string connectionString)
    {
        Guid agentId = Guid.NewGuid();
        Guid conversationId = Guid.NewGuid();
        Guid oldestTurnId = Guid.NewGuid();
        Guid middleTurnId = Guid.NewGuid();
        Guid newestTurnId = Guid.NewGuid();

        await using (AgentControlDbContext context = CreateContext(connectionString))
        {
            IMigrator migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);
        }

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.agent_instance
                    (owner_user_id, agent_id, name, status, version, policy_version,
                     model_provider, model_id, secret_key_name, created_at, updated_at)
                VALUES
                    (@owner, @agent, 'Migration Agent', 'Available', 1, 1,
                     'synthetic', 'migration-model', 'MIGRATION_KEY', now(), now());

                INSERT INTO sereinwhile.conversation
                    (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
                VALUES
                    (@owner, @agent, @conversation, 'Migration fixture', now(), now());

                INSERT INTO sereinwhile.agent_budget_allocation
                    (owner_user_id, agent_id, category, limit_units)
                VALUES
                    (@owner, @agent, 'UserInteraction', 1000);

                INSERT INTO sereinwhile.budget_partition
                    (owner_user_id, agent_id, category, limit_units,
                     settled_actual_units, reserved_units, version)
                VALUES
                    (@owner, @agent, 'UserInteraction', 1000, 0, 0, 1);

                INSERT INTO sereinwhile.budget_reservation
                    (reservation_id, owner_user_id, agent_id, category,
                     authorization_ticket_id, grant_id, request_id, capability,
                     operation, purpose, scope_kind, scope_id, scope_path,
                     approval_mode, policy_version, reserved_units, actual_units,
                     state, execution_started, execution_started_at, permit_id,
                     created_at, expires_at, settled_at, idempotency_key,
                     input_price_units_per_million_tokens,
                     output_price_units_per_million_tokens)
                VALUES
                    ('migration-active-res', @owner, @agent, 'UserInteraction',
                     'fixture-ticket', 'fixture-grant', 'fixture-request',
                     'model.completion', 'invoke', 'user-interaction', 'scope',
                     'local', NULL, 'PreApproved', 1, 10, NULL, 'Active', false,
                     NULL, NULL, now(), now() + interval '1 hour', NULL,
                     'migration-active-res-key', NULL, NULL),
                    ('migration-settled-res', @owner, @agent, 'UserInteraction',
                     'fixture-ticket', 'fixture-grant', 'fixture-request',
                     'model.completion', 'invoke', 'user-interaction', 'scope',
                     'local', NULL, 'PreApproved', 1, 10, 5, 'Settled', false,
                     NULL, NULL, now(), now() + interval '1 hour', now(),
                     'migration-settled-res-key', NULL, NULL);

                INSERT INTO sereinwhile.chat_turn
                    (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
                     user_message_id, assistant_message_id, status, error, reservation_id,
                     reservation_retained, input_tokens, output_tokens, actual_units,
                     created_at, updated_at)
                VALUES
                    (@oldest, @owner, @agent, @conversation, 'migration-key-1',
                     @user1, NULL, 'Pending', 'None', 'migration-active-res', false,
                     NULL, NULL, NULL,
                     now() - interval '3 minutes', now() - interval '3 minutes'),
                    (@middle, @owner, @agent, @conversation, 'migration-key-2',
                     @user2, NULL, 'Pending', 'None', 'migration-settled-res', false,
                     NULL, NULL, NULL,
                     now() - interval '2 minutes', now() - interval '2 minutes'),
                    (@newest, @owner, @agent, @conversation, 'migration-key-3',
                     @user3, NULL, 'Pending', 'None', NULL, false, NULL, NULL, NULL,
                     now() - interval '1 minute', now() - interval '1 minute');
                """,
                connection);
            command.Parameters.AddWithValue("owner", Owner);
            command.Parameters.AddWithValue("agent", agentId);
            command.Parameters.AddWithValue("conversation", conversationId);
            command.Parameters.AddWithValue("oldest", oldestTurnId);
            command.Parameters.AddWithValue("middle", middleTurnId);
            command.Parameters.AddWithValue("newest", newestTurnId);
            command.Parameters.AddWithValue("user1", Guid.NewGuid());
            command.Parameters.AddWithValue("user2", Guid.NewGuid());
            command.Parameters.AddWithValue("user3", Guid.NewGuid());
            await command.ExecuteNonQueryAsync();
        }

        await using (AgentControlDbContext context = CreateContext(connectionString))
        {
            IMigrator migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync();
        }

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using (var command = new NpgsqlCommand(
                """
                SELECT turn_id, status, error, reservation_retained
                FROM sereinwhile.chat_turn
                WHERE conversation_id = @conversation
                ORDER BY created_at
                """,
                connection))
            {
                command.Parameters.AddWithValue("conversation", conversationId);
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
                var rows = new List<(Guid TurnId, string Status, string Error, bool Retained)>();
                while (await reader.ReadAsync())
                {
                    rows.Add((
                        reader.GetFieldValue<Guid>(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetBoolean(3)));
                }

                Check.Equal(3, rows.Count, "All three fixture turns remain after the migration.");
                Check.True(rows[0].TurnId == oldestTurnId, "The oldest turn is the first fixture row.");
                Check.Equal("Failed", rows[0].Status, "The oldest duplicate is marked Failed.");
                Check.Equal("Interrupted", rows[0].Error, "The oldest duplicate records the interruption.");
                Check.True(
                    rows[0].Retained,
                    "A duplicate with an Active reservation is marked retained.");
                Check.Equal("Failed", rows[1].Status, "The middle duplicate is marked Failed.");
                Check.Equal("Interrupted", rows[1].Error, "The middle duplicate records the interruption.");
                Check.True(
                    !rows[1].Retained,
                    "A duplicate with a Settled reservation is not marked retained.");
                Check.Equal(newestTurnId, rows[2].TurnId, "The newest pending turn survives.");
                Check.Equal("Pending", rows[2].Status, "The newest pending turn stays Pending.");
                Check.True(!rows[2].Retained, "The surviving turn without a reservation is not retained.");
            }

            await using var duplicate = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.chat_turn
                    (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
                     user_message_id, assistant_message_id, status, error, reservation_id,
                     reservation_retained, input_tokens, output_tokens, actual_units,
                     created_at, updated_at)
                VALUES
                    (@turn, @owner, @agent, @conversation, 'migration-key-4',
                     @user, NULL, 'Pending', 'None', NULL, false, NULL, NULL, NULL,
                     now(), now())
                """,
                connection);
            duplicate.Parameters.AddWithValue("turn", Guid.NewGuid());
            duplicate.Parameters.AddWithValue("owner", Owner);
            duplicate.Parameters.AddWithValue("agent", agentId);
            duplicate.Parameters.AddWithValue("conversation", conversationId);
            duplicate.Parameters.AddWithValue("user", Guid.NewGuid());
            try
            {
                await duplicate.ExecuteNonQueryAsync();
                throw new CheckFailedException(
                    "The partial unique index accepted a second Pending turn.");
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                // Expected: the partial unique index is the durable defense.
            }
        }

        Console.WriteLine(
            "PASS  migration cleans duplicate Pending turns and enforces one Pending per conversation");
    }

    private static AgentControlDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(
                connectionString,
                migrations => migrations.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
            .Options;
        return new AgentControlDbContext(options);
    }
}
