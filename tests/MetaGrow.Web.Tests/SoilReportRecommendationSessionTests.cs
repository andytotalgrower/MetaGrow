using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportRecommendationSessionTests
{
    private static SoilReportDocument Example() => new()
    {
        Id = Guid.NewGuid(), Revision = 3, Status = "Ready for QA",
        Actions = [new() { Title = "Advice", Text = "Retain the saved agronomic advice." }],
        Options = new() { ShowHistory = false },
        Blocks = [new() { LabSoilId = 1, Name = "North", Recommendations = [
            new() { Product = "Lime", CalculatedRate = 100, Rate = 120, Overridden = true, Reason = "Original adjustment" },
            new() { Product = "Dolomite", CalculatedRate = 50, Rate = 50 }] },
            new() { LabSoilId = 2, Name = "South", Recommendations = [new() { Product = "Lime", CalculatedRate = 200, Rate = 200 }] },
            new() { LabSoilId = 3, Name = "Excluded", Excluded = true, Recommendations = [
                new() { Product = "Lime", CalculatedRate = 300, Rate = 350, Overridden = true, Reason = "Keep excluded override" }] }]
    };
    private static SoilReportProduct[] Products() => [new() { ProductName = "Lime" }, new() { ProductName = "Dolomite" }, new() { ProductName = "Gypsum" }];

    [Fact]
    public void Draft_rates_undo_and_contributions_do_not_mutate_the_saved_report()
    {
        var report = Example(); var before = JsonSerializer.Serialize(report);
        var session = new SoilReportRecommendationSession(report, 42, Products());
        var cell = session.Products.First(row => row.Product == "Lime").Cells[1];
        session.SetRate(cell, 1000);
        Assert.Equal(390, session.Contribution(1, "Calcium"));
        Assert.Equal(5, session.Contribution(1, "Magnesium"));
        Assert.Equal(1, session.ChangeCount);
        session.Undo(cell);
        Assert.False(session.HasChanges);
        Assert.Equal(55.6, session.Contribution(1, "Calcium"), 2);
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Save_preserves_revision_guards_other_content_and_hidden_overrides_and_keeps_audit_notes_private()
    {
        var report = Example(); var before = JsonSerializer.Serialize(report);
        var session = new SoilReportRecommendationSession(report, 42, Products());
        var north = session.Products.First(row => row.Product == "Lime").Cells[1];
        session.Restore(north);
        var gypsum = session.AddProduct("gypsum");
        session.SetRate(gypsum.Cells[2], 300);
        var edit = session.BuildEdit("Internal commercial discussion, audit only.");
        Assert.Equal(report.Id, edit.ExpectedRevisionId); Assert.Equal(42, edit.ExpectedVersion);
        Assert.Equal([3], edit.ExcludedLabSoilIds); Assert.False(edit.Options.ShowHistory);
        Assert.Equal(report.Actions[0].Text, edit.Actions[0].Text);
        Assert.DoesNotContain(edit.Overrides, item => item.LabSoilId == 1 && item.Product == "Lime");
        Assert.Contains(edit.Overrides, item => item.LabSoilId == 3 && item.Reason == "Keep excluded override");
        var added = Assert.Single(edit.Overrides, item => item.Product == "Gypsum");
        Assert.Equal(300, added.Rate);
        Assert.DoesNotContain("Internal commercial", added.Reason);
        Assert.Equal("Internal commercial discussion, audit only.", edit.Reason);
        edit.Actions[0].Text = "Independent draft";
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Paste_and_fill_validate_every_cell_before_changing_any_rates()
    {
        var session = new SoilReportRecommendationSession(Example(), 1, Products());
        session.Paste(0, 0, "1,000\t200\r\n300\t\r\n");
        var rows = session.Products.ToArray();
        Assert.Equal(1000, rows[0].Cells[1].Rate); Assert.Equal(200, rows[0].Cells[2].Rate);
        Assert.Equal(300, rows[1].Cells[1].Rate); Assert.Equal(0, rows[1].Cells[2].Rate);
        var before = JsonSerializer.Serialize(session.Rows);
        Assert.Throws<ArgumentException>(() => session.Paste(0, 0, "900\t800\ninvalid\t700"));
        Assert.Equal(before, JsonSerializer.Serialize(session.Rows));
        Assert.Throws<ArgumentException>(() => session.Paste(1, 0, "1\t2\n3\t4"));
        Assert.Throws<ArgumentException>(() => session.Fill("Lime", [1, 999], 12));
        Assert.Equal(before, JsonSerializer.Serialize(session.Rows));
        session.Fill("Lime", [1, 2], 456);
        Assert.All(rows[0].Cells.Values, cell => Assert.Equal(456, cell.Rate));
    }

    [Fact]
    public void Removed_products_remain_recoverable_and_new_rows_can_be_discarded()
    {
        var session = new SoilReportRecommendationSession(Example(), 1, Products());
        var lime = session.Products.First(row => row.Product == "Lime");
        lime.Cells[1].Reason = "Old rate-change explanation";
        session.RemoveProduct(lime);
        Assert.Contains(lime, session.Rows); Assert.All(lime.Cells.Values, cell => Assert.Equal(0, cell.Rate));
        Assert.All(lime.Cells.Values, cell => Assert.Empty(cell.Reason));
        var edit = session.BuildEdit("Removed after review.");
        Assert.Equal(2, edit.Overrides.Count(item => item.Product == "Lime" && item.Rate == 0));
        var gypsum = session.AddProduct("Gypsum");
        session.SetRate(gypsum.Cells[1], 200);
        session.RemoveProduct(gypsum);
        Assert.DoesNotContain(gypsum, session.Rows);
        Assert.DoesNotContain(session.BuildEdit("Removal review").Overrides, item => item.Product == "Gypsum");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100001)]
    [InlineData(double.NaN)]
    public void Invalid_rates_and_frozen_statuses_are_rejected(double rate)
    {
        var report = Example(); var session = new SoilReportRecommendationSession(report, 1, Products());
        Assert.Throws<ArgumentException>(() => session.SetRate(session.Products.First().Cells[1], rate));
        report.Status = "Approved";
        Assert.Throws<InvalidOperationException>(() => new SoilReportRecommendationSession(report, 1, Products()));
    }
}
