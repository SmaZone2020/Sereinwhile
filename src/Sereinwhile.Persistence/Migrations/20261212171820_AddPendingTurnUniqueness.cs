using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingTurnUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Pre-fix databases allowed more than one Pending turn per
            // conversation. Keep the newest Pending turn and mark the older
            // ones interrupted before adding the partial unique index, so an
            // upgrade cannot fail and strand the Host at startup. The UPDATE
            // re-checks Pending so a concurrent terminal write cannot be
            // overwritten. Down drops the index only; the data repair is
            // intentionally one-way.
            migrationBuilder.Sql(
                """
                WITH ranked AS (
                    SELECT turn_id,
                           row_number() OVER (
                               PARTITION BY owner_user_id, conversation_id
                               ORDER BY created_at DESC, turn_id DESC) AS position
                    FROM sereinwhile.chat_turn
                    WHERE status = 'Pending'
                )
                UPDATE sereinwhile.chat_turn AS turn
                SET status = 'Failed',
                    error = 'Interrupted',
                    reservation_retained = COALESCE(
                        (SELECT reservation.state = 'Active'
                         FROM sereinwhile.budget_reservation AS reservation
                         WHERE reservation.reservation_id = turn.reservation_id),
                        FALSE),
                    updated_at = CURRENT_TIMESTAMP
                FROM ranked
                WHERE turn.turn_id = ranked.turn_id
                  AND ranked.position > 1
                  AND turn.status = 'Pending';
                """);

            migrationBuilder.CreateIndex(
                name: "chat_turn_one_pending_uidx",
                schema: "sereinwhile",
                table: "chat_turn",
                columns: new[] { "owner_user_id", "conversation_id" },
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "chat_turn_one_pending_uidx",
                schema: "sereinwhile",
                table: "chat_turn");
        }
    }
}
