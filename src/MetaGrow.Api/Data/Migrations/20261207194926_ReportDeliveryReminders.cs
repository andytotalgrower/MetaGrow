using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MetaGrow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReportDeliveryReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportReminderRuns",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    SlotUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Html = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportReminderRuns", x => new { x.Mode, x.SlotUtc });
                });

            migrationBuilder.CreateTable(
                name: "ReportReminderSchedules",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    LaunchUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportReminderSchedules", x => x.Mode);
                });

            migrationBuilder.CreateTable(
                name: "SoilReportDeliveries",
                columns: table => new
                {
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sent = table.Column<bool>(type: "bit", nullable: false),
                    SyncPending = table.Column<bool>(type: "bit", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ChangedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RetryUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoilReportDeliveries", x => x.RevisionId);
                    table.ForeignKey(
                        name: "FK_SoilReportDeliveries_SoilReportRevisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "SoilReportRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReportReminderRecipients",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    SlotUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportReminderRecipients", x => new { x.Mode, x.SlotUtc, x.UserId })
                        .Annotation("SqlServer:Clustered", false);
                    table.ForeignKey(
                        name: "FK_ReportReminderRecipients_ReportReminderRuns_Mode_SlotUtc",
                        columns: x => new { x.Mode, x.SlotUtc },
                        principalTable: "ReportReminderRuns",
                        principalColumns: new[] { "Mode", "SlotUtc" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SoilReportDeliveries_SyncPending_RetryUtc",
                table: "SoilReportDeliveries",
                columns: new[] { "SyncPending", "RetryUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportReminderRecipients");

            migrationBuilder.DropTable(
                name: "ReportReminderSchedules");

            migrationBuilder.DropTable(
                name: "SoilReportDeliveries");

            migrationBuilder.DropTable(
                name: "ReportReminderRuns");
        }
    }
}
