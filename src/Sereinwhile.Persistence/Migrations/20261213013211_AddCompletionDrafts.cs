using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompletionDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "chat_completion_draft",
                schema: "sereinwhile",
                columns: table => new
                {
                    turn_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assistant_message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<string>(type: "text", nullable: true),
                    content = table.Column<string>(type: "text", nullable: false),
                    sources_json = table.Column<string>(type: "text", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: false),
                    output_tokens = table.Column<int>(type: "integer", nullable: false),
                    actual_units = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recovered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_completion_draft", x => x.turn_id);
                    table.CheckConstraint("ck_chat_completion_draft_content", "char_length(content) > 0");
                    table.CheckConstraint("ck_chat_completion_draft_units", "input_tokens >= 0 AND output_tokens >= 0 AND actual_units >= 0");
                    table.ForeignKey(
                        name: "FK_chat_completion_draft_chat_turn_turn_id",
                        column: x => x.turn_id,
                        principalSchema: "sereinwhile",
                        principalTable: "chat_turn",
                        principalColumn: "turn_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chat_completion_draft_created_at",
                schema: "sereinwhile",
                table: "chat_completion_draft",
                column: "created_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chat_completion_draft",
                schema: "sereinwhile");
        }
    }
}
