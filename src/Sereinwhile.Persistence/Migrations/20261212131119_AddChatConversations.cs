using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChatConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conversation",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_conversation", x => new { x.owner_user_id, x.agent_id, x.conversation_id });
                    table.CheckConstraint("ck_conversation_title", "char_length(title) > 0");
                    table.ForeignKey(
                        name: "FK_conversation_agent_instance_owner_user_id_agent_id",
                        columns: x => new { x.owner_user_id, x.agent_id },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_instance",
                        principalColumns: new[] { "owner_user_id", "agent_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chat_message",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_message", x => new { x.owner_user_id, x.agent_id, x.conversation_id, x.message_id });
                    table.CheckConstraint("ck_chat_message_role", "role IN ('User', 'Assistant')");
                    table.ForeignKey(
                        name: "FK_chat_message_conversation_owner_user_id_agent_id_conversati~",
                        columns: x => new { x.owner_user_id, x.agent_id, x.conversation_id },
                        principalSchema: "sereinwhile",
                        principalTable: "conversation",
                        principalColumns: new[] { "owner_user_id", "agent_id", "conversation_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chat_turn",
                schema: "sereinwhile",
                columns: table => new
                {
                    turn_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    user_message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assistant_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    error = table.Column<string>(type: "text", nullable: false),
                    reservation_id = table.Column<string>(type: "text", nullable: true),
                    reservation_retained = table.Column<bool>(type: "boolean", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: true),
                    output_tokens = table.Column<int>(type: "integer", nullable: true),
                    actual_units = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_turn", x => x.turn_id);
                    table.CheckConstraint("ck_chat_turn_completion", "(status = 'Completed' AND assistant_message_id IS NOT NULL AND input_tokens IS NOT NULL AND output_tokens IS NOT NULL AND actual_units IS NOT NULL) OR (status <> 'Completed' AND assistant_message_id IS NULL)");
                    table.CheckConstraint("ck_chat_turn_error", "char_length(error) > 0");
                    table.CheckConstraint("ck_chat_turn_status", "status IN ('Pending', 'Completed', 'Failed', 'Cancelled')");
                    table.CheckConstraint("ck_chat_turn_tokens", "(input_tokens IS NULL OR input_tokens >= 0) AND (output_tokens IS NULL OR output_tokens >= 0) AND (actual_units IS NULL OR actual_units >= 0)");
                    table.ForeignKey(
                        name: "FK_chat_turn_conversation_owner_user_id_agent_id_conversation_~",
                        columns: x => new { x.owner_user_id, x.agent_id, x.conversation_id },
                        principalSchema: "sereinwhile",
                        principalTable: "conversation",
                        principalColumns: new[] { "owner_user_id", "agent_id", "conversation_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chat_message_source",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    snippet = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_message_source", x => new { x.owner_user_id, x.agent_id, x.conversation_id, x.message_id, x.ordinal });
                    table.ForeignKey(
                        name: "FK_chat_message_source_chat_message_owner_user_id_agent_id_con~",
                        columns: x => new { x.owner_user_id, x.agent_id, x.conversation_id, x.message_id },
                        principalSchema: "sereinwhile",
                        principalTable: "chat_message",
                        principalColumns: new[] { "owner_user_id", "agent_id", "conversation_id", "message_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_owner_user_id_conversation_id_sequence",
                schema: "sereinwhile",
                table: "chat_message",
                columns: new[] { "owner_user_id", "conversation_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_chat_turn_owner_user_id_agent_id_conversation_id",
                schema: "sereinwhile",
                table: "chat_turn",
                columns: new[] { "owner_user_id", "agent_id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_turn_owner_user_id_conversation_id_created_at",
                schema: "sereinwhile",
                table: "chat_turn",
                columns: new[] { "owner_user_id", "conversation_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_turn_owner_user_id_conversation_id_idempotency_key",
                schema: "sereinwhile",
                table: "chat_turn",
                columns: new[] { "owner_user_id", "conversation_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_conversation_owner_user_id_agent_id_updated_at",
                schema: "sereinwhile",
                table: "conversation",
                columns: new[] { "owner_user_id", "agent_id", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "IX_conversation_owner_user_id_conversation_id",
                schema: "sereinwhile",
                table: "conversation",
                columns: new[] { "owner_user_id", "conversation_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chat_message_source",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "chat_turn",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "chat_message",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "conversation",
                schema: "sereinwhile");
        }
    }
}
