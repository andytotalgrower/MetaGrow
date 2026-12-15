using MetaGrow.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Data;

internal static class SurveyKnowledgeMapping
{
    // All relationships live in MetaGrow. There are no cross-database foreign keys or source survey updates.
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<SurveyKnowledgeVisit>(visit =>
        {
            visit.ToTable("SurveyKnowledgeVisits");
            visit.Property(v => v.CaseKey).HasMaxLength(64).IsUnicode(false);
            visit.Property(v => v.Family).HasMaxLength(1).IsUnicode(false);
            visit.Property(v => v.Crop).HasMaxLength(128);
            visit.Property(v => v.SiteKey).HasMaxLength(64).IsUnicode(false);
            visit.Property(v => v.SourceHash).HasMaxLength(64).IsUnicode(false);
            visit.Property(v => v.ContentHash).HasMaxLength(64).IsUnicode(false);
            visit.HasIndex(v => v.CaseKey).IsUnique();
            visit.HasIndex(v => new { v.Family, v.Crop, v.Visited, v.CaseKey });
        });
        model.Entity<SurveyKnowledgeDetail>(detail =>
        {
            detail.ToTable("SurveyKnowledgeDetails");
            detail.HasKey(d => d.VisitId);
            detail.HasOne<SurveyKnowledgeVisit>().WithOne().HasForeignKey<SurveyKnowledgeDetail>(d => d.VisitId);
        });
        model.Entity<SurveyKnowledgeSignal>(signal =>
        {
            signal.ToTable("SurveyKnowledgeSignals");
            signal.HasKey(s => new { s.VisitId, s.Block, s.Source, s.Topic, s.Qualifier });
            signal.Property(s => s.Source).HasMaxLength(32);
            signal.Property(s => s.Topic).HasMaxLength(100);
            signal.Property(s => s.Qualifier).HasMaxLength(32);
            signal.HasIndex(s => new { s.Topic, s.VisitId });
            signal.HasOne<SurveyKnowledgeVisit>().WithMany().HasForeignKey(s => s.VisitId);
        });
        model.Entity<SurveyKnowledgeStatement>(statement =>
        {
            statement.ToTable("SurveyKnowledgeStatements");
            statement.HasKey(s => new { s.VisitId, s.Ordinal });
            statement.Property(s => s.Section).HasMaxLength(1);
            statement.Property(s => s.Kind).HasMaxLength(32);
            statement.HasOne<SurveyKnowledgeVisit>().WithMany().HasForeignKey(s => s.VisitId);
        });
        model.Entity<SurveyKnowledgeMention>(mention =>
        {
            mention.ToTable("SurveyKnowledgeMentions");
            mention.HasKey(m => new { m.VisitId, m.Ordinal, m.Topic });
            mention.Property(m => m.Topic).HasMaxLength(100);
            mention.HasIndex(m => new { m.Topic, m.VisitId });
            mention.HasOne<SurveyKnowledgeStatement>().WithMany().HasForeignKey(m => new { m.VisitId, m.Ordinal });
        });
        model.Entity<SurveyKnowledgeRefresh>(refresh =>
        {
            refresh.ToTable("SurveyKnowledgeRefreshes");
            refresh.HasKey(r => r.Day);
        });
    }
}
