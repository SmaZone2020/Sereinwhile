using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialAgentControlPlane : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "sereinwhile");

            migrationBuilder.CreateTable(
                name: "agent_instance",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    policy_version = table.Column<int>(type: "integer", nullable: false),
                    model_provider = table.Column<string>(type: "text", nullable: false),
                    model_id = table.Column<string>(type: "text", nullable: false),
                    secret_key_name = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_instance", x => new { x.owner_user_id, x.agent_id });
                    table.CheckConstraint("ck_agent_instance_policy_version", "policy_version >= 1");
                    table.CheckConstraint("ck_agent_instance_status", "status IN ('Paused', 'Available', 'Revoked')");
                    table.CheckConstraint("ck_agent_instance_version", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "agent_audit_event",
                schema: "sereinwhile",
                columns: table => new
                {
                    audit_id = table.Column<string>(type: "text", nullable: false),
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    policy_error = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    capability = table.Column<string>(type: "text", nullable: true),
                    operation = table.Column<string>(type: "text", nullable: true),
                    grant_id = table.Column<string>(type: "text", nullable: true),
                    request_id = table.Column<string>(type: "text", nullable: true),
                    amount_units = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_audit_event", x => x.audit_id);
                    table.ForeignKey(
                        name: "FK_agent_audit_event_agent_instance_owner_user_id_agent_id",
                        columns: x => new { x.owner_user_id, x.agent_id },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_instance",
                        principalColumns: new[] { "owner_user_id", "agent_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_budget_allocation",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "text", nullable: false),
                    limit_units = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_budget_allocation", x => new { x.owner_user_id, x.agent_id, x.category });
                    table.CheckConstraint("ck_agent_budget_category", "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                    table.CheckConstraint("ck_agent_budget_limit", "limit_units >= 0");
                    table.ForeignKey(
                        name: "FK_agent_budget_allocation_agent_instance_owner_user_id_agent_~",
                        columns: x => new { x.owner_user_id, x.agent_id },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_instance",
                        principalColumns: new[] { "owner_user_id", "agent_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_command_receipt",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<string>(type: "text", nullable: false),
                    command_type = table.Column<string>(type: "text", nullable: false),
                    payload_hash = table.Column<string>(type: "text", nullable: false),
                    result_version = table.Column<long>(type: "bigint", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_command_receipt", x => new { x.owner_user_id, x.agent_id, x.command_id });
                    table.ForeignKey(
                        name: "FK_agent_command_receipt_agent_instance_owner_user_id_agent_id",
                        columns: x => new { x.owner_user_id, x.agent_id },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_instance",
                        principalColumns: new[] { "owner_user_id", "agent_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_grant",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grant_id = table.Column<string>(type: "text", nullable: false),
                    capability = table.Column<string>(type: "text", nullable: false),
                    operation = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    scope_kind = table.Column<string>(type: "text", nullable: false),
                    scope_id = table.Column<string>(type: "text", nullable: true),
                    scope_path = table.Column<string>(type: "text", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_mode = table.Column<string>(type: "text", nullable: false),
                    policy_version = table.Column<int>(type: "integer", nullable: false),
                    revoked = table.Column<bool>(type: "boolean", nullable: false),
                    registered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_grant", x => new { x.owner_user_id, x.agent_id, x.grant_id });
                    table.CheckConstraint("ck_agent_grant_approval_mode", "approval_mode IN ('None', 'PerOperation', 'PreApproved')");
                    table.CheckConstraint("ck_agent_grant_policy_version", "policy_version >= 1");
                    table.CheckConstraint("ck_agent_grant_scope_kind", "scope_kind IN ('global', 'scope', 'exact', 'prefix')");
                    table.ForeignKey(
                        name: "FK_agent_grant_agent_instance_owner_user_id_agent_id",
                        columns: x => new { x.owner_user_id, x.agent_id },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_instance",
                        principalColumns: new[] { "owner_user_id", "agent_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_audit_event_owner_user_id_agent_id_occurred_at",
                schema: "sereinwhile",
                table: "agent_audit_event",
                columns: new[] { "owner_user_id", "agent_id", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_audit_event",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "agent_budget_allocation",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "agent_command_receipt",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "agent_grant",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "agent_instance",
                schema: "sereinwhile");
        }
    }
}
