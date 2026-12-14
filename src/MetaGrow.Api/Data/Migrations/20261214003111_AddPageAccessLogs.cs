using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MetaGrow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPageAccessLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PageAccessLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AccessedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PageKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SurveyId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PageAccessLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PageAccessLogs_AccessedUtc_Id",
                table: "PageAccessLogs",
                columns: new[] { "AccessedUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PageAccessLogs_UserId_AccessedUtc_Id",
                table: "PageAccessLogs",
                columns: new[] { "UserId", "AccessedUtc", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PageAccessLogs");
        }
    }
}
