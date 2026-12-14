using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sereinwhile.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProviderUsageReceipt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "budget_usage_receipt",
                schema: "sereinwhile",
                columns: table => new
                {
                    reservation_id = table.Column<string>(type: "text", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: false),
                    output_tokens = table.Column<int>(type: "integer", nullable: false),
                    actual_units = table.Column<long>(type: "bigint", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_budget_usage_receipt", x => x.reservation_id);
                    table.CheckConstraint("ck_budget_usage_receipt_actual_units", "actual_units >= 0");
                    table.CheckConstraint("ck_budget_usage_receipt_input_tokens", "input_tokens >= 0");
                    table.CheckConstraint("ck_budget_usage_receipt_output_tokens", "output_tokens >= 0");
                    table.ForeignKey(
                        name: "FK_budget_usage_receipt_budget_reservation_reservation_id",
                        column: x => x.reservation_id,
                        principalSchema: "sereinwhile",
                        principalTable: "budget_reservation",
                        principalColumn: "reservation_id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "budget_usage_receipt",
                schema: "sereinwhile");
        }
    }
}
