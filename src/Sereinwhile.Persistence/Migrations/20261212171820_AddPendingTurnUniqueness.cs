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
