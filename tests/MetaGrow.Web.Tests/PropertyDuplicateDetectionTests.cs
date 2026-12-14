using ApiModels;
using Metagen.Shared.Models;
using Metagen.Shared.Services;

namespace MetaGrow.Web.Tests;

public class PropertyDuplicateDetectionTests
{
    private readonly StringSimilarityService _service = new();

    [Fact]
    public void FindsNamesThatOnlyDifferBySpacingAndPunctuation()
    {
        var candidates = Find("O'Brien Farms", "O Brien Farms");

        var candidate = Assert.Single(candidates);
        Assert.Equal(PropertyDuplicateConfidence.VeryHigh, candidate.Confidence);
        Assert.Equal(0, candidate.EditDistance);
    }

    [Fact]
    public void MorrowFarmsOnlyFormOneDuplicatePair()
    {
        // A shared surname is useful for searching, but it cannot establish a duplicate.
        var farms = Properties("John Morrow", "Michael Morrow", "TW Morrow", "TW Morrow PTY LTD");
        var pair = Assert.Single(_service.FindPotentialDuplicateProperties(farms));

        Assert.Equal(PropertyDuplicateConfidence.VeryHigh, pair.Confidence);
        Assert.Equal(0, pair.EditDistance);
        Assert.Contains("business suffixes", pair.Explanation);
        Assert.Equal(["TW Morrow", "TW Morrow PTY LTD"],
            new[] { pair.First.PropertyName!, pair.Second.PropertyName! }.Order().ToArray());
    }

    [Theory]
    [InlineData("Pty. Ltd.")]
    [InlineData("Proprietary Limited")]
    [InlineData("PTYLTD")]
    [InlineData("P/L")]
    [InlineData("P.T.Y. L.T.D.")]
    [InlineData("and Co.")]
    [InlineData("Company Pty Ltd")]
    public void IgnoresTrailingBusinessNamesBeforeCheckingLength(string suffix)
    {
        var pair = Assert.Single(Find("Riverbend", $"River Bend {suffix}"));
        Assert.Equal(PropertyDuplicateConfidence.VeryHigh, pair.Confidence);
    }

    [Fact]
    public void StillChecksForTyposAfterRemovingDifferentSuffixes()
    {
        var pair = Assert.Single(Find("Riverbend Pty Ltd", "Riverband Co."));
        Assert.Equal(PropertyDuplicateConfidence.Likely, pair.Confidence);
        Assert.Equal(1, pair.EditDistance);
    }

    [Theory]
    [InlineData("Green Valley 1 Pty Ltd", "Green Valley 2")]
    [InlineData("Pty Ltd", "Company Limited")]
    [InlineData("The Company Farm", "The Farm")]
    [InlineData("Acme Pty Ltd North", "Acme North")]
    [InlineData("Empty", "Em")]
    public void DoesNotCreatePairsFromMissingOrDistinctBaseNames(string first, string second)
    {
        // Preserve numbers and meaningful words inside names. Only trailing tokens may be removed.
        Assert.Empty(Find(first, second));
    }

    [Fact]
    public void FindsSingleCharacterTypingErrors()
    {
        var candidates = Find("Green Valley Farms", "Green Valey Farms");

        var candidate = Assert.Single(candidates);
        Assert.Equal(PropertyDuplicateConfidence.Likely, candidate.Confidence);
        Assert.Equal(1, candidate.EditDistance);
    }

    [Fact]
    public void FindsTwoCharacterDifferencesOnlyForLongerNames()
    {
        var candidates = Find("Riverbend Orchards", "Riverband Orchard");

        var candidate = Assert.Single(candidates);
        Assert.Equal(PropertyDuplicateConfidence.Possible, candidate.Confidence);
        Assert.Equal(2, candidate.EditDistance);
    }

    [Fact]
    public void DoesNotFlagDifferentNumberedFarms()
    {
        var candidates = Find("Test Farm 1", "Test Farm 2");

        Assert.Empty(candidates);
    }

    [Fact]
    public void DoesNotUseOneCharacterMatchingForVeryShortNames()
    {
        var candidates = Find("ABC", "ADC");

        Assert.Empty(candidates);
    }

    [Fact]
    public void ExcludesPropertiesCalledMetagen()
    {
        var candidates = Find("Metagen", " metagen ");

        Assert.Empty(candidates);
    }

    [Fact]
    public void BestMatchIgnoresCaseSpacingAndBusinessSuffixVariants()
    {
        var properties = Properties("Bundaberg Farming Co.", "Alloway Farm");

        var match = _service.FindBestMatchingProperty("BUNDABERG FARMING COMPANY PTY LTD", properties);

        Assert.Equal("Bundaberg Farming Co.", match?.PropertyName);
    }

    [Fact]
    public void BestMatchAcceptsAnObviousTypingError()
    {
        var properties = Properties("Green Valley Farms", "Blue Hills");

        var match = _service.FindBestMatchingProperty("Green Valey Farms", properties);

        Assert.Equal("Green Valley Farms", match?.PropertyName);
    }

    [Fact]
    public void BestMatchDoesNotGuessWhenTwoPropertiesAreEquallyPlausible()
    {
        var properties = Properties("Smith Farm North", "Smith Farm South");

        var match = _service.FindBestMatchingProperty("Smith Farm", properties);

        Assert.Null(match);
    }

    [Fact]
    public void BestMatchDoesNotCrossNumberedFarms()
    {
        var properties = Properties("Test Farm 1", "Test Farm 2");

        var match = _service.FindBestMatchingProperty("Test Farm 2", properties);

        Assert.Equal("Test Farm 2", match?.PropertyName);
    }

    [Fact]
    public void BestBlockMatchIgnoresCaseSpacingAndPunctuation()
    {
        var blocks = Blocks("Blueberry Block A", "Avocado 1");

        var match = _service.FindBestMatchingBlock("blueberry-block-a", blocks);

        Assert.Equal("Blueberry Block A", match?.BlockName);
    }

    [Fact]
    public void BestBlockMatchAcceptsAnObviousTypingError()
    {
        var blocks = Blocks("Peanut Leaf", "North Paddock");

        var match = _service.FindBestMatchingBlock("Peenut Leaf", blocks);

        Assert.Equal("Peanut Leaf", match?.BlockName);
    }

    [Fact]
    public void BestBlockMatchDoesNotGuessBetweenDuplicateNames()
    {
        var blocks = Blocks("Block 1", "Block 1");

        var match = _service.FindBestMatchingBlock("Block 1", blocks);

        Assert.Null(match);
    }

    [Fact]
    public void BestBlockMatchDoesNotCrossNumberedBlocks()
    {
        var blocks = Blocks("Block 1", "Block 2");

        var match = _service.FindBestMatchingBlock("Block 2", blocks);

        Assert.Equal("Block 2", match?.BlockName);
    }

    private List<PropertyDuplicateCandidate> Find(string first, string second) =>
        _service.FindPotentialDuplicateProperties(
        [
            new Property { PropertyId = 1, PropertyName = first, IsActive = true },
            new Property { PropertyId = 2, PropertyName = second, IsActive = true }
        ]);

    private static List<Property> Properties(params string[] names) => names
        .Select((name, index) => new Property { PropertyId = index + 1, PropertyName = name, IsActive = true })
        .ToList();

    private static List<Block> Blocks(params string[] names) => names
        .Select((name, index) => new Block { BlockId = index + 1, BlockName = name, IsActive = true })
        .ToList();
}
