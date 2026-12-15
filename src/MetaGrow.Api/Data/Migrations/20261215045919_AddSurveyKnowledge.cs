using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MetaGrow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSurveyKnowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeRefreshes",
                columns: table => new
                {
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    BananaVisits = table.Column<int>(type: "int", nullable: false),
                    MultiCropVisits = table.Column<int>(type: "int", nullable: false),
                    LinkedVisits = table.Column<int>(type: "int", nullable: false),
                    Signals = table.Column<int>(type: "int", nullable: false),
                    Statements = table.Column<int>(type: "int", nullable: false),
                    Mentions = table.Column<int>(type: "int", nullable: false),
                    Added = table.Column<int>(type: "int", nullable: false),
                    Revised = table.Column<int>(type: "int", nullable: false),
                    Removed = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeRefreshes", x => x.Day);
                });

            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeVisits",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CaseKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Family = table.Column<string>(type: "varchar(1)", unicode: false, maxLength: 1, nullable: false),
                    Crop = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ApplicationId = table.Column<int>(type: "int", nullable: false),
                    SiteKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Visited = table.Column<DateOnly>(type: "date", nullable: false),
                    Available = table.Column<DateOnly>(type: "date", nullable: false),
                    ProfileJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SourceHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeVisits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeDetails",
                columns: table => new
                {
                    VisitId = table.Column<int>(type: "int", nullable: false),
                    Preferred = table.Column<bool>(type: "bit", nullable: false),
                    InterpretationJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    LinksJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ExamplesJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeDetails", x => x.VisitId);
                    table.ForeignKey(
                        name: "FK_SurveyKnowledgeDetails_SurveyKnowledgeVisits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "SurveyKnowledgeVisits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeSignals",
                columns: table => new
                {
                    VisitId = table.Column<int>(type: "int", nullable: false),
                    Block = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Topic = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Qualifier = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeSignals", x => new { x.VisitId, x.Block, x.Source, x.Topic, x.Qualifier });
                    table.ForeignKey(
                        name: "FK_SurveyKnowledgeSignals_SurveyKnowledgeVisits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "SurveyKnowledgeVisits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeStatements",
                columns: table => new
                {
                    VisitId = table.Column<int>(type: "int", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Section = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Example = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeStatements", x => new { x.VisitId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_SurveyKnowledgeStatements_SurveyKnowledgeVisits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "SurveyKnowledgeVisits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SurveyKnowledgeMentions",
                columns: table => new
                {
                    VisitId = table.Column<int>(type: "int", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Topic = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyKnowledgeMentions", x => new { x.VisitId, x.Ordinal, x.Topic });
                    table.ForeignKey(
                        name: "FK_SurveyKnowledgeMentions_SurveyKnowledgeStatements_VisitId_Ordinal",
                        columns: x => new { x.VisitId, x.Ordinal },
                        principalTable: "SurveyKnowledgeStatements",
                        principalColumns: new[] { "VisitId", "Ordinal" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SurveyKnowledgeMentions_Topic_VisitId",
                table: "SurveyKnowledgeMentions",
                columns: new[] { "Topic", "VisitId" });

            migrationBuilder.CreateIndex(
                name: "IX_SurveyKnowledgeSignals_Topic_VisitId",
                table: "SurveyKnowledgeSignals",
                columns: new[] { "Topic", "VisitId" });

            migrationBuilder.CreateIndex(
                name: "IX_SurveyKnowledgeVisits_CaseKey",
                table: "SurveyKnowledgeVisits",
                column: "CaseKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SurveyKnowledgeVisits_Family_Crop_Visited_CaseKey",
                table: "SurveyKnowledgeVisits",
                columns: new[] { "Family", "Crop", "Visited", "CaseKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SurveyKnowledgeDetails");

            migrationBuilder.DropTable(
                name: "SurveyKnowledgeMentions");

            migrationBuilder.DropTable(
                name: "SurveyKnowledgeRefreshes");

            migrationBuilder.DropTable(
                name: "SurveyKnowledgeSignals");

            migrationBuilder.DropTable(
                name: "SurveyKnowledgeStatements");

            migrationBuilder.DropTable(
                name: "SurveyKnowledgeVisits");
        }
    }
}
