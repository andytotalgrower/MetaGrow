using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MetaGrow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSoilKnowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Private cases are loaded separately by the verified importer. No report rows are touched.
            migrationBuilder.CreateTable(
                name: "SoilKnowledgeSources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    SourceHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CaseProductsHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CaseCount = table.Column<int>(type: "int", nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    ExportRulesVersion = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    ExportedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OriginalSourceHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    OriginalSourceBytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoilKnowledgeSources", x => x.Id);
                    table.CheckConstraint("CK_SoilKnowledgeSources_Singleton", "[Id] = 1 AND [CaseCount] > 0");
                });

            migrationBuilder.CreateTable(
                name: "SoilKnowledgeCases",
                columns: table => new
                {
                    CaseId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    LabSoilId = table.Column<int>(type: "int", nullable: false),
                    Crop = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoilKnowledgeCases", x => x.CaseId);
                    table.CheckConstraint("CK_SoilKnowledgeCases_LabSoilId", "[LabSoilId] > 0");
                    table.ForeignKey(
                        name: "FK_SoilKnowledgeCases_SoilKnowledgeSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "SoilKnowledgeSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SoilKnowledgeProducts",
                columns: table => new
                {
                    CaseId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Product = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoilKnowledgeProducts", x => new { x.CaseId, x.Product });
                    table.ForeignKey(
                        name: "FK_SoilKnowledgeProducts_SoilKnowledgeCases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "SoilKnowledgeCases",
                        principalColumn: "CaseId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SoilKnowledgeCases_SourceId",
                table: "SoilKnowledgeCases",
                column: "SourceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SoilKnowledgeProducts");

            migrationBuilder.DropTable(
                name: "SoilKnowledgeCases");

            migrationBuilder.DropTable(
                name: "SoilKnowledgeSources");
        }
    }
}
