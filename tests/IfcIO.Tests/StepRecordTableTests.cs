using IfcIO.Core;
using Xunit;

namespace IfcIO.Tests;

public sealed class StepRecordTableTests
{
    private static StepFile ReadForImport(string data) =>
        StepReader.ReadForImport(new StringReader("ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n" + data + "\nENDSEC;\nEND-ISO-10303-21;\n"));

    [Fact]
    public void RepeatedIdKeepsOnlyTheLastRecord()
    {
        var file = ReadForImport(string.Join("\n", Enumerable.Range(1, 30).Select(i =>
            $"#1=IFCBUILDINGSTOREY('First',$,'Storey {i}');")));
        var storey = file.Find(1);
        Assert.Equal("IFCBUILDINGSTOREY", storey!.Type);
        Assert.Equal("Storey 30", storey.GetString(2));
        Assert.Equal("IFCBUILDINGSTOREY", file.FindType(1));
        Assert.Equal(1, file.EntityCount);
    }

    [Fact]
    public void RepeatedIdAfterWholeRecordIsHeldByTheTable()
    {
        // The first record is longer than the compact form keeps, so it is held whole and then replaced
        string longDescription = new string('x', 2100);
        var file = ReadForImport(
            $"#1=IFCBUILDINGSTOREY('First',$,'{longDescription}');\n#1=IFCBUILDINGSTOREY('Last',$,'Final');");
        var storey = file.Find(1);
        Assert.Equal("Final", storey!.GetString(2));
        Assert.Equal("IFCBUILDINGSTOREY", file.FindType(1));
    }

    [Fact]
    public void FindTypeMatchesFindWithoutReadingTheRecord()
    {
        var file = ReadForImport("#2=IFCWALLSTANDARDCASE('G',$,$,$);\n#7=IFCSPACE('S',$,$,$);");
        Assert.Equal("IFCWALLSTANDARDCASE", file.FindType(2));
        Assert.Equal("IFCSPACE", file.FindType(7));
        Assert.Null(file.FindType(9));
        Assert.Null(file.FindType(null));
    }
}
