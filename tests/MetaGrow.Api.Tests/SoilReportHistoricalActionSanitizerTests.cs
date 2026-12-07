using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Tests;

/// <summary>Historical prose is style context: retain final edits without old identities, aliases or prescriptions.</summary>
public sealed class SoilReportHistoricalActionSanitizerTests
{
    [Fact]
    public void Final_saved_words_are_used_and_origin_is_classified_before_redaction()
    {
        var document = new SoilReportDocument { Actions = [
            new() { Title = "Summary", Text = "Overall, targeted improvements will help." },
            new() { Title = "Lime", Text = "Use the final agronomist wording.",
                AiSource = new() { OriginalTitle = "Lime", OriginalText = "Private original advice", Evidence = ["Private old evidence"] } },
            new() { Title = "Boron", Text = "Follow the reviewed program.",
                AiSource = new() { OriginalTitle = "Boron", OriginalText = "Follow the reviewed program." } }
        ] };

        var actions = SoilReportHistoricalActionSanitizer.Sanitize(document);

        Assert.Equal(new[] { "manual", "ai-edited", "ai-reviewed" }, actions.Select(action => action.Origin));
        Assert.Equal("Use the final agronomist wording.", actions[1].Text);
        Assert.DoesNotContain(actions, action => action.Text.Contains("Private", StringComparison.Ordinal));
        Assert.Equal("Use the final agronomist wording.", document.Actions[1].Text);
    }

    [Fact]
    public void Known_names_sample_references_and_contact_details_are_removed_from_title_and_text()
    {
        var document = new SoilReportDocument
        {
            PropertyName = "Private Valley", Agronomist = "Alice Agronomist", AgronomistEmail = "alice@example.test", AgronomistPhone = "0419 656 251",
            Blocks = [new() { Name = "North Orchard", SampleReference = "PRIVATE-REF-ABC", LabSoilId = 131447769, BlockId = 112233 }],
            Actions = [new() { Title = "Private Valley: North Orchard", Text = "Alice Agronomist reviewed North Orchard, PRIVATE-REF-ABC and sample 131447769 at Private Valley. Contact alice@example.test or 0419 656 251." }]
        };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        foreach (var privateText in new[] { "Private Valley", "Alice Agronomist", "North Orchard", "PRIVATE-REF-ABC", "131447769", "alice@example.test", "0419" })
            Assert.DoesNotContain(privateText, action.Title + action.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[historical block]", action.Title);
        Assert.Contains("reviewed", action.Text);
    }

    [Fact]
    public void Numeric_block_references_do_not_confuse_the_same_number_in_a_rate_or_chemical_name()
    {
        var document = new SoilReportDocument { Blocks = [new() { Name = "5", BlockId = 5 }], Actions = [new()
        { Title = "Boron", Text = "Block 5 has low boron. Apply 5 kg/ha while considering CaCl2 pH and review blocks 5, 6 and 7." }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        Assert.Contains("Block [historical block]", action.Text);
        Assert.Contains("Apply [historical value] kg/ha", action.Text);
        Assert.Contains("CaCl2", action.Text);
        Assert.Contains("blocks [historical block], [historical block] and [historical block]", action.Text);
        Assert.DoesNotContain("Apply [historical block]", action.Text);
    }

    [Fact]
    public void Old_aliases_and_tissue_identifiers_do_not_become_current_report_block_aliases()
    {
        var document = new SoilReportDocument
        {
            Tissue = new() { Samples = [new() { BlockName = "Private tissue block", SampleReference = "TISSUE-PRIVATE", LabTissueId = 987654 }], MissingSamples = ["Pending Orchard"] },
            Actions = [new() { Title = "Follow-up", Text = "[B1] and [HB99] accompany [T2], Private tissue block, TISSUE-PRIVATE and Pending Orchard; sample987654 needs follow-up." }]
        };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        foreach (var oldReference in new[] { "[B1]", "[HB99]", "[T2]", "Private tissue block", "TISSUE-PRIVATE", "Pending Orchard", "987654" })
            Assert.DoesNotContain(oldReference, action.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[historical block]", action.Text);
    }

    [Fact]
    public void Generic_contacts_urls_and_numeric_rates_ranges_or_schedules_are_removed()
    {
        var document = new SoilReportDocument { Actions = [new() { Title = "Lime (Ca/pH)",
            Text = "See https://private.example.test/report/7243 or www.farm.example.test, contact other@example.test or +61 419 656 251. Apply 2,000 kg/ha, 0.5 t/ha or 2-4 t/ha every 14–21 days; target 6.5 and test 3e-5 ppm." }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        foreach (var oldValue in new[] { "example.test", "+61", "2,000", "0.5", "2-4", "14", "21", "6.5", "3e-5", "7243" })
            Assert.DoesNotContain(oldValue, action.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[historical value] kg/ha", action.Text);
    }

    [Fact]
    public void Numeric_identifiers_are_hidden_even_when_they_touch_an_identifier_label()
    {
        var document = new SoilReportDocument { SurveyId = 7243, Blocks = [new() { LabSoilId = 123, BlockId = 5 }],
            Actions = [new() { Title = "Follow-up", Text = "LabSoilId123, blockId5 and survey7243 need follow-up. Use CaCl2 pH and NO3 results." }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        Assert.DoesNotContain("123", action.Text); Assert.DoesNotContain("7243", action.Text); Assert.DoesNotContain("Id5", action.Text);
        Assert.Contains("CaCl2", action.Text); Assert.Contains("NO3", action.Text);
    }

    [Fact]
    public void Windows_unc_paths_and_document_filenames_are_removed_as_complete_private_references()
    {
        var document = new SoilReportDocument { PropertyName = "Private Valley", Actions = [new()
        {
            Title = "Review the recommendations",
            Text = "See \"C:\\Private Valley\\Soil Reports\\customer-soil7243.pdf\", \\\\private-server\\private-share\\customer-name\\soil.csv and file:///C:/private/customer.xlsx. Read Nerada_2026_7243.docx. Continue with the reviewed program."
        }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        foreach (var privateText in new[] { "Private Valley", "customer-soil", "Soil Reports", "private-server", "private-share", "customer-name", "soil.csv", "customer.xlsx", "Nerada" })
            Assert.DoesNotContain(privateText, action.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Continue with the reviewed program.", action.Text);
    }

    [Fact]
    public void Unknown_guid_and_hash_identifiers_are_not_forwarded_in_historical_advice()
    {
        var guid = Guid.NewGuid();
        var hash = new string('a', 64);
        var document = new SoilReportDocument { Actions = [new() { Title = "Review", Text = $"Report {guid:D}, revision {{{guid:D}}}, case {guid:N} and evidence {hash} supplied this wording." }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        Assert.DoesNotContain(guid.ToString("D"), action.Text);
        Assert.DoesNotContain(guid.ToString("N"), action.Text);
        Assert.DoesNotContain(hash, action.Text);
        Assert.Contains("supplied this wording.", action.Text);
    }

    [Fact]
    public void A_private_directory_without_a_filename_has_no_unmasked_tail()
    {
        var document = new SoilReportDocument { Actions = [new() { Title = "Review", Text = "Check the old folder C:\\Customers\\Unknown Private Farm for notes and then proceed." }] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        Assert.DoesNotContain("Customers", action.Text); Assert.DoesNotContain("Unknown Private Farm", action.Text);
        Assert.Contains("[historical identity]", action.Text);
    }

    [Fact]
    public void Missing_or_malformed_legacy_properties_do_not_throw_or_forward_oversized_prose()
    {
        Assert.Empty(SoilReportHistoricalActionSanitizer.Sanitize(null!));
        Assert.Empty(SoilReportHistoricalActionSanitizer.Sanitize(new() { Actions = null! }));
        var document = new SoilReportDocument { Blocks = null!, Tissue = null!, NotSampled = null!, SampleMatches = null!, Actions = [
            null!, new() { Title = null!, Text = "missing title" }, new() { Title = "Missing text", Text = null! },
            new() { Title = new string('x', 121), Text = "Oversized heading." },
            new() { Title = "Oversized advice", Text = new string('x', 5001) },
            new() { Title = "Hidden controls", Text = "Do not forward \0 this." },
            new() { Title = "Summary", Text = "Overall, targeted\n\timprovements are supported." }
        ] };

        var action = Assert.Single(SoilReportHistoricalActionSanitizer.Sanitize(document));

        Assert.Equal("Summary", action.Title);
        Assert.Equal("Overall, targeted improvements are supported.", action.Text);
    }

    [Fact]
    public void Input_and_redaction_expansion_are_bounded()
    {
        var document = new SoilReportDocument { Actions = Enumerable.Range(0, 51)
            .Select(_ => new SoilReportAction { Title = "Summary", Text = "Overall, a sound foundation supports practical improvements." }).ToList() };
        Assert.Equal(50, SoilReportHistoricalActionSanitizer.Sanitize(document).Count);
        document.Actions = [new() { Title = "Heavy numeric content", Text = string.Join(' ', Enumerable.Repeat("1", 2000)) }];
        Assert.Empty(SoilReportHistoricalActionSanitizer.Sanitize(document));
    }
}
