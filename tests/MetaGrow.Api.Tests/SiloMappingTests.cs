using ApiModels;
using MetaGrow.Api.Services.SoilReports;

namespace MetaGrow.Api.Tests;

public class SiloMappingTests
{
    [Fact]
    public void Ingham_report_uses_the_local_cell_and_the_regional_calendar_for_all_thirteen_blocks()
    {
        const int property = 2100443953;
        var ingham = new SiloPropertyCellDto(property,null,null,-18.65m,146.15m,"Confirmed locality (Ingham)");
        var southDavidson = new SiloCollectionPointDto(2,"South Davidson Rd",-17.9703872m,145.7793092m,-17.95m,145.80m);
        // Report 7327 has blocks 35905–35917 and no sample coordinates on any of them.
        foreach (var block in Enumerable.Range(35905,13))
        {
            var result = BiologicalProductClimate.Locate([southDavidson],[ingham],property,block,"mcs");
            Assert.Equal(ingham,result.Cell);
            Assert.Equal(southDavidson,result.Calendar);
        }
        var distant = southDavidson with { GridLatitude = -17.70m };
        Assert.Null(BiologicalProductClimate.Locate([distant],[ingham],property,35905,"mcs").Calendar);
    }

    [Fact]
    public void Multi_cell_property_requires_an_unambiguous_block_and_never_borrows_another_property()
    {
        var one = new SiloPropertyCellDto(8,null,null,-18.65m,146.15m,"Mapped block boundary");
        var two = one with { GridLatitude = -18.60m };
        var rows = new[] { one,two,one with {BlockKind="crop",BlockId=12},two with {BlockKind="banana",BlockId=12} };
        Assert.Equal(one.GridLatitude,BiologicalProductClimate.Locate([],rows,8,12,"mcs").Cell!.GridLatitude);
        Assert.Equal(two.GridLatitude,BiologicalProductClimate.Locate([],rows,8,12,"banana").Cell!.GridLatitude);
        Assert.Null(BiologicalProductClimate.Locate([],rows,8,12,"").Cell);
        Assert.Null(BiologicalProductClimate.Locate([],rows,8,13,"mcs").Cell);
        Assert.Null(BiologicalProductClimate.Locate([],rows,9,12,"mcs").Cell);
    }
}
