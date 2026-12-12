using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExecutionLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "budget_partition",
                schema: "sereinwhile",
                columns: table => new
                {
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "text", nullable: false),
                    limit_units = table.Column<long>(type: "bigint", nullable: false),
                    settled_actual_units = table.Column<long>(type: "bigint", nullable: false),
                    reserved_units = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_budget_partition", x => new { x.owner_user_id, x.agent_id, x.category });
                    table.CheckConstraint("ck_budget_partition_bound", "settled_actual_units + reserved_units <= limit_units");
                    table.CheckConstraint("ck_budget_partition_category", "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                    table.CheckConstraint("ck_budget_partition_limit", "limit_units >= 0");
                    table.CheckConstraint("ck_budget_partition_reserved", "reserved_units >= 0");
                    table.CheckConstraint("ck_budget_partition_settled", "settled_actual_units >= 0");
                    table.CheckConstraint("ck_budget_partition_version", "version >= 1");
                    table.ForeignKey(
                        name: "FK_budget_partition_agent_budget_allocation_owner_user_id_agen~",
                        columns: x => new { x.owner_user_id, x.agent_id, x.category },
                        principalSchema: "sereinwhile",
                        principalTable: "agent_budget_allocation",
                        principalColumns: new[] { "owner_user_id", "agent_id", "category" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "budget_reservation",
                schema: "sereinwhile",
                columns: table => new
                {
                    reservation_id = table.Column<string>(type: "text", nullable: false),
                    owner_user_id = table.Column<string>(type: "text", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "text", nullable: false),
                    authorization_ticket_id = table.Column<string>(type: "text", nullable: false),
                    grant_id = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<string>(type: "text", nullable: false),
                    capability = table.Column<string>(type: "text", nullable: false),
                    operation = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    scope_kind = table.Column<string>(type: "text", nullable: false),
                    scope_id = table.Column<string>(type: "text", nullable: true),
                    scope_path = table.Column<string>(type: "text", nullable: true),
                    approval_mode = table.Column<string>(type: "text", nullable: false),
                    policy_version = table.Column<int>(type: "integer", nullable: false),
                    reserved_units = table.Column<long>(type: "bigint", nullable: false),
                    actual_units = table.Column<long>(type: "bigint", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false),
                    execution_started = table.Column<bool>(type: "boolean", nullable: false),
                    execution_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    permit_id = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    idempotency_key = table.Column<string>(type: "text", nullable: false),
                    input_price_units_per_million_tokens = table.Column<long>(type: "bigint", nullable: true),
                    output_price_units_per_million_tokens = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_budget_reservation", x => x.reservation_id);
                    table.CheckConstraint("ck_budget_reservation_actual", "actual_units IS NULL OR actual_units >= 0");
                    table.CheckConstraint("ck_budget_reservation_approval_mode", "approval_mode IN ('None', 'PerOperation', 'PreApproved')");
                    table.CheckConstraint("ck_budget_reservation_category", "category IN ('UserInteraction', 'Background', 'Maintenance', 'AuthorizedTask')");
                    table.CheckConstraint("ck_budget_reservation_policy_version", "policy_version >= 1");
                    table.CheckConstraint("ck_budget_reservation_price", "(input_price_units_per_million_tokens IS NULL AND output_price_units_per_million_tokens IS NULL) OR (input_price_units_per_million_tokens IS NOT NULL AND output_price_units_per_million_tokens IS NOT NULL AND input_price_units_per_million_tokens >= 0 AND output_price_units_per_million_tokens >= 0 AND (input_price_units_per_million_tokens > 0 OR output_price_units_per_million_tokens > 0))");
                    table.CheckConstraint("ck_budget_reservation_released_not_started", "state IN ('Active', 'Settled') OR NOT execution_started");
                    table.CheckConstraint("ck_budget_reservation_reserved", "reserved_units > 0");
                    table.CheckConstraint("ck_budget_reservation_scope_kind", "scope_kind IN ('global', 'scope', 'exact', 'prefix')");
                    table.CheckConstraint("ck_budget_reservation_settlement", "(state = 'Settled' AND actual_units IS NOT NULL AND settled_at IS NOT NULL) OR (state <> 'Settled' AND actual_units IS NULL AND settled_at IS NULL)");
                    table.CheckConstraint("ck_budget_reservation_started", "(execution_started AND execution_started_at IS NOT NULL AND permit_id IS NOT NULL) OR (NOT execution_started AND execution_started_at IS NULL AND permit_id IS NULL)");
                    table.CheckConstraint("ck_budget_reservation_state", "state IN ('Active', 'Settled', 'Released', 'Expired')");
                    table.CheckConstraint("ck_budget_reservation_time", "expires_at >= created_at");
                    table.ForeignKey(
                        name: "FK_budget_reservation_budget_partition_owner_user_id_agent_id_~",
                        columns: x => new { x.owner_user_id, x.agent_id, x.category },
                        principalSchema: "sereinwhile",
                        principalTable: "budget_partition",
                        principalColumns: new[] { "owner_user_id", "agent_id", "category" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_budget_reservation_owner_user_id_agent_id_category",
                schema: "sereinwhile",
                table: "budget_reservation",
                columns: new[] { "owner_user_id", "agent_id", "category" });

            migrationBuilder.CreateIndex(
                name: "IX_budget_reservation_owner_user_id_agent_id_category_idempote~",
                schema: "sereinwhile",
                table: "budget_reservation",
                columns: new[] { "owner_user_id", "agent_id", "category", "idempotency_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "budget_reservation",
                schema: "sereinwhile");

            migrationBuilder.DropTable(
                name: "budget_partition",
                schema: "sereinwhile");
        }
    }
}
