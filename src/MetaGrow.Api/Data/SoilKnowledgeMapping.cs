using MetaGrow.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Data;

internal static class SoilKnowledgeMapping
{
    // The legacy export is a single immutable set. Newly approved reports stay in their revision tables.
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<SoilKnowledgeSource>(source =>
        {
            source.ToTable("SoilKnowledgeSources", table =>
                table.HasCheckConstraint("CK_SoilKnowledgeSources_Singleton", "[Id] = 1 AND [CaseCount] > 0"));
            source.Property(s => s.Id).ValueGeneratedNever();
            source.Property(s => s.SourceHash).HasMaxLength(64).IsUnicode(false);
            source.Property(s => s.CaseProductsHash).HasMaxLength(64).IsUnicode(false);
            source.Property(s => s.OriginalSourceHash).HasMaxLength(64).IsUnicode(false);
            source.Property(s => s.ExportRulesVersion).HasMaxLength(80).IsUnicode(false);
        });
        model.Entity<SoilKnowledgeCase>(item =>
        {
            item.ToTable("SoilKnowledgeCases", table =>
                table.HasCheckConstraint("CK_SoilKnowledgeCases_LabSoilId", "[LabSoilId] > 0"));
            item.HasKey(c => c.CaseId);
            item.Property(c => c.CaseId).HasMaxLength(64).IsUnicode(false);
            item.Property(c => c.Crop).HasMaxLength(160);
            // The lab ID refers to external chemistry only. All database relationships stay in MetaGrow.
            item.HasOne<SoilKnowledgeSource>().WithMany().HasForeignKey(c => c.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SoilKnowledgeProduct>(link =>
        {
            link.ToTable("SoilKnowledgeProducts");
            link.HasKey(p => new { p.CaseId, p.Product });
            link.Property(p => p.CaseId).HasMaxLength(64).IsUnicode(false);
            link.Property(p => p.Product).HasMaxLength(160);
            link.HasOne<SoilKnowledgeCase>().WithMany().HasForeignKey(p => p.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
