using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PowerOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TicketsForecastAndProtocols : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Protocol",
                table: "Sensors",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "Modbus");
            // Sensors that exist already get the protocol the seeder would give them.
            migrationBuilder.Sql("""
                UPDATE Sensors SET Protocol = CASE WHEN MetricType = 'InletTemperature' THEN 'Bacnet'
                    WHEN MetricType IN ('PduPower', 'RackPower') THEN 'Snmp' ELSE 'Modbus' END
                """);

            migrationBuilder.CreateTable(
                name: "CapacityDays",
                columns: table => new
                {
                    SiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    DesignKw = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false),
                    IsSynthetic = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CapacityDays", x => new { x.SiteId, x.Day });
                    table.ForeignKey(
                        name: "FK_CapacityDays_Sites_SiteId",
                        column: x => x.SiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SimulatedTickets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Reference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    IsClosed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatedTickets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SimulatedTicketSystem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatedTicketSystem", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Tickets",
                columns: table => new
                {
                    AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    Number = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tickets", x => x.AlertId);
                    table.ForeignKey(
                        name: "FK_Tickets_Alerts_AlertId",
                        column: x => x.AlertId,
                        principalTable: "Alerts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SimulatedTickets_Reference",
                table: "SimulatedTickets",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Ticket_Due",
                table: "Tickets",
                column: "NextAttemptUtc",
                filter: "[State] IN ('ToOpen', 'ToClose')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CapacityDays");

            migrationBuilder.DropTable(
                name: "SimulatedTickets");

            migrationBuilder.DropTable(
                name: "SimulatedTicketSystem");

            migrationBuilder.DropTable(
                name: "Tickets");

            migrationBuilder.DropColumn(
                name: "Protocol",
                table: "Sensors");
        }
    }
}
