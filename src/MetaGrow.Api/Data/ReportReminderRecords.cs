using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Data;

/// <summary>The first enabled run fixes the soil inception date, independently for live and preview mail.</summary>
public sealed class ReportReminderSchedule
{
    public string Mode { get; set; } = "";
    public DateTime LaunchUtc { get; set; }
}

/// <summary>One immutable snapshot per Brisbane time slot, including slots with no outstanding work.</summary>
public sealed class ReportReminderRun
{
    public string Mode { get; set; } = "";
    public DateTime SlotUtc { get; set; }
    public string Subject { get; set; } = "";
    public string Html { get; set; } = "";
}

/// <summary>Recipient-level delivery and a renewable retry time survive process restarts.</summary>
public sealed class ReportReminderRecipient
{
    public string Mode { get; set; } = "";
    public DateTime SlotUtc { get; set; }
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime NextAttemptUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}

/// <summary>Records the explicit staff instruction for one approved revision, independent of its QA status.</summary>
public sealed class SoilReportDelivery
{
    public Guid RevisionId { get; set; }
    public bool Sent { get; set; }
    public bool SyncPending { get; set; }
    public string ActorId { get; set; } = "";
    public DateTime ChangedUtc { get; set; }
    public DateTime RetryUtc { get; set; }
}

internal static class ReportReminderMapping
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<ReportReminderSchedule>(entity =>
        {
            entity.HasKey(x => x.Mode);
            entity.Property(x => x.Mode).HasMaxLength(12);
        });
        builder.Entity<ReportReminderRun>(entity =>
        {
            entity.HasKey(x => new { x.Mode, x.SlotUtc });
            entity.Property(x => x.Mode).HasMaxLength(12);
        });
        builder.Entity<ReportReminderRecipient>(entity =>
        {
            entity.HasKey(x => new { x.Mode, x.SlotUtc, x.UserId }).IsClustered(false);
            entity.Property(x => x.Mode).HasMaxLength(12);
            entity.Property(x => x.UserId).HasMaxLength(450);
            entity.Property(x => x.Email).HasMaxLength(256);
            entity.HasOne<ReportReminderRun>().WithMany().HasForeignKey(x => new { x.Mode, x.SlotUtc });
        });
        builder.Entity<SoilReportDelivery>(entity =>
        {
            entity.HasKey(x => x.RevisionId);
            entity.HasOne<SoilReportRevision>().WithOne().HasForeignKey<SoilReportDelivery>(x => x.RevisionId);
            entity.HasIndex(x => new { x.SyncPending, x.RetryUtc });
            entity.Property(x => x.ActorId).HasMaxLength(450);
        });
    }
}
