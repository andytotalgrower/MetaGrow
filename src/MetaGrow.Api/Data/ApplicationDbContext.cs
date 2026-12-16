using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Data;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ReportShare> ReportShares => Set<ReportShare>();
    // File bytes are loaded only on download, never with a report or a list of revisions.
    public DbSet<ReportAttachmentFile> ReportAttachmentFiles => Set<ReportAttachmentFile>();
    // Surveys can receive documents before a template or lab results are available.
    public DbSet<PendingSoilReportAttachments> PendingSoilReportAttachments => Set<PendingSoilReportAttachments>();
    public DbSet<SoilReportState> SoilReportStates => Set<SoilReportState>();
    public DbSet<SoilReportRevision> SoilReportRevisions => Set<SoilReportRevision>();
    public DbSet<SoilReportAudit> SoilReportAudits => Set<SoilReportAudit>();
    public DbSet<SoilReportDelivery> SoilReportDeliveries => Set<SoilReportDelivery>();
    public DbSet<QaEmailReceipt> QaEmailReceipts => Set<QaEmailReceipt>();
    public DbSet<ReportReminderSchedule> ReportReminderSchedules => Set<ReportReminderSchedule>();
    public DbSet<ReportReminderRun> ReportReminderRuns => Set<ReportReminderRun>();
    public DbSet<ReportReminderRecipient> ReportReminderRecipients => Set<ReportReminderRecipient>();
    public DbSet<PropertyDeletionRequest> PropertyDeletionRequests => Set<PropertyDeletionRequest>();
    public DbSet<PropertyMergeRequest> PropertyMergeRequests => Set<PropertyMergeRequest>();
    public DbSet<SampleSurveyDeletionRequest> SampleSurveyDeletionRequests => Set<SampleSurveyDeletionRequest>();
    public DbSet<UserEmailAddress> UserEmailAddresses => Set<UserEmailAddress>();
    public DbSet<PageAccessLog> PageAccessLogs => Set<PageAccessLog>();
    public DbSet<MetaGrow.Shared.Models.SoilReportDefinition> SoilReportDefinitions => Set<MetaGrow.Shared.Models.SoilReportDefinition>();
    public DbSet<SoilReportDefinitionAudit> SoilReportDefinitionAudits => Set<SoilReportDefinitionAudit>();
    public DbSet<MetaGrow.Shared.Models.SoilDefinitionField> SoilReportDefinitionFields => Set<MetaGrow.Shared.Models.SoilDefinitionField>();
    public DbSet<SoilReportSectionDefault> SoilReportSectionDefaults => Set<SoilReportSectionDefault>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        SoilReportDefinitionMapping.Configure(builder);
        SoilReportMapping.Configure(builder);
        ReportReminderMapping.Configure(builder);
        // Imported soil examples are separate from the live report workflow and approval history.
        SoilKnowledgeMapping.Configure(builder);
        SurveyKnowledgeMapping.Configure(builder);
        // Preserve the visit if an account is later removed. Addresses are resolved only for admin reads.
        builder.Entity<PageAccessLog>(entity =>
        {
            entity.Property(visit => visit.UserId).HasMaxLength(450).IsRequired();
            entity.Property(visit => visit.PageKey).HasMaxLength(64).IsRequired();
            entity.HasIndex(visit => new { visit.AccessedUtc, visit.Id });
            entity.HasIndex(visit => new { visit.UserId, visit.AccessedUtc, visit.Id });
        });
        builder.Entity<QaEmailReceipt>(entity =>
        {
            // Claim the submission before contacting Graph, including across multiple API instances.
            entity.HasKey(row => new { row.Kind, row.SurveyId, row.Version });
            entity.Property(row => row.Kind).HasMaxLength(12);
            entity.Property(row => row.SenderId).HasMaxLength(450);
            entity.Property(row => row.RecipientId).HasMaxLength(450);
            entity.Property(row => row.RecipientEmail).HasMaxLength(256);
            entity.Property(row => row.Outcome).HasMaxLength(16).IsConcurrencyToken();
        });
        // Defaults are shared by template while personal overrides remain in Identity's existing tokens.
        builder.Entity<SoilReportSectionDefault>(entity =>
        {
            entity.HasKey(item => item.TemplateId);
            entity.Property(item => item.TemplateId).ValueGeneratedNever();
            entity.Property(item => item.PreferenceJson).IsRequired();
            entity.Property(item => item.UpdatedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(item => item.Version).IsConcurrencyToken();
        });

        if (Database.IsSqlServer())
        {
            var phoneNumber = builder.Entity<ApplicationUser>().Property(user => user.PhoneNumber).HasColumnType("nvarchar(max)");
            phoneNumber.Metadata.SetMaxLength(null);
        }

        builder.Entity<RefreshToken>(entity =>
        {
            entity.HasIndex(token => token.TokenHash).IsUnique();
            entity.Property(token => token.TokenHash).HasMaxLength(88).IsRequired();
            entity.Property(token => token.CreatedByIp).HasMaxLength(45);
            entity.HasOne(token => token.User)
                .WithMany(user => user.RefreshTokens)
                .HasForeignKey(token => token.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserEmailAddress>(entity =>
        {
            entity.Property(address => address.Email).HasMaxLength(256).IsRequired();
            entity.Property(address => address.NormalizedEmail).HasMaxLength(256).IsRequired();
            entity.HasIndex(address => address.NormalizedEmail).IsUnique();
            entity.HasIndex(address => address.UserId)
                .HasFilter("[IsPrimary] = 1")
                .IsUnique();
            entity.HasOne(address => address.User)
                .WithMany(user => user.EmailAddresses)
                .HasForeignKey(address => address.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ReportShare>(entity =>
        {
            entity.Property(share => share.ReportArea).HasMaxLength(20).IsRequired();
            entity.Property(share => share.Name).HasMaxLength(120).IsRequired();
            entity.Property(share => share.TokenHash).HasMaxLength(44).IsRequired();
            entity.Property(share => share.ProtectedToken).HasMaxLength(1000).IsRequired();
            entity.Property(share => share.CreatedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(share => share.CreatedByEmail).HasMaxLength(256).IsRequired();
            entity.Property(share => share.RevokedByUserId).HasMaxLength(450);
            entity.Property(share => share.RevokedByEmail).HasMaxLength(256);
            entity.HasIndex(share => share.TokenHash).IsUnique();
            entity.HasIndex(share => new { share.ReportArea, share.SurveyId, share.CreatedUtc });
        });

        builder.Entity<PropertyDeletionRequest>(entity =>
        {
            entity.Property(request => request.PropertyName).HasMaxLength(250).IsRequired();
            entity.Property(request => request.RequestedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(request => request.RequestedByEmail).HasMaxLength(256).IsRequired();
            entity.Property(request => request.ReviewedByUserId).HasMaxLength(450);
            entity.Property(request => request.ReviewedByEmail).HasMaxLength(256);
            entity.Property(request => request.ReviewNote).HasMaxLength(500);
            entity.Property(request => request.LastError).HasMaxLength(1000);
            entity.HasIndex(request => new { request.Status, request.RequestedUtc });
            entity.HasIndex(request => request.PropertyId)
                .HasFilter("[Status] IN (0, 1)")
                .IsUnique();
        });

        builder.Entity<PropertyMergeRequest>(entity =>
        {
            entity.Property(request => request.SourcePropertyName).HasMaxLength(250).IsRequired();
            entity.Property(request => request.TargetPropertyName).HasMaxLength(250).IsRequired();
            entity.Property(request => request.PlanJson).IsRequired();
            entity.Property(request => request.PlanHash).HasMaxLength(64).IsRequired();
            entity.Property(request => request.RequestedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(request => request.RequestedByEmail).HasMaxLength(256).IsRequired();
            entity.Property(request => request.ReviewedByUserId).HasMaxLength(450);
            entity.Property(request => request.ReviewedByEmail).HasMaxLength(256);
            entity.Property(request => request.ReviewNote).HasMaxLength(500);
            entity.Property(request => request.LastError).HasMaxLength(1000);
            entity.HasIndex(request => new { request.Status, request.RequestedUtc });
            entity.HasIndex(request => request.SourcePropertyId)
                .HasFilter("[Status] IN (0, 1)")
                .IsUnique();
        });

        builder.Entity<SampleSurveyDeletionRequest>(entity =>
        {
            entity.Property(request => request.PropertyName).HasMaxLength(250).IsRequired();
            entity.Property(request => request.RequestedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(request => request.RequestedByEmail).HasMaxLength(256).IsRequired();
            entity.Property(request => request.ReviewedByUserId).HasMaxLength(450);
            entity.Property(request => request.ReviewedByEmail).HasMaxLength(256);
            entity.Property(request => request.ReviewNote).HasMaxLength(500);
            entity.Property(request => request.LastError).HasMaxLength(1000);
            entity.HasIndex(request => new { request.Status, request.RequestedUtc });
            entity.HasIndex(request => new { request.SurveyType, request.SurveyId })
                .HasFilter("[Status] IN (0, 1)")
                .IsUnique();
        });
    }
}
