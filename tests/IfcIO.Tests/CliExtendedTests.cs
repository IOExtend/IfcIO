using System.Globalization;
using System.Text;
using IfcIO.Bcf;
using IfcIO.Cli;
using IfcIO.Model;
using IfcIO.Model.Cost;
using IfcIO.Model.Sequence;
using IfcIO.Schema;
using Microsoft.VisualBasic.FileIO;
using Xunit;

namespace IfcIO.Tests;

// Runs the command-line tool, which writes warnings to Console.Error; see ConsoleErrorGroup.
[Collection(ConsoleErrorGroup.Name)]
public class CliExtendedTests
{
    private static string CreateModelWithScheduleAndCost()
    {
        var model = IfcModel.Create("Scheduled Tower", IfcSchema.Ifc4);
        var storey = model.AddStorey("L1", 0.0);
        var wall = storey.AddWall("Exterior Wall");

        var schedule = model.AddWorkSchedule("Tower Schedule");
        schedule.StartTime = new DateTime(2026, 1, 1);
        schedule.FinishTime = new DateTime(2026, 6, 30);
        var task = schedule.AddTask("Construct Walls", "WBS-1.1", new DateTime(2026, 2, 1), new DateTime(2026, 3, 1));
        task.AssignElement(wall);

        var costSchedule = model.AddCostSchedule("Master Budget", "USD", IfcCostScheduleType.Budget);
        var costItem = costSchedule.AddCostItem("Wall Masonry", "04.20.00", unitRate: 150.0, quantity: 200.0, unitBasis: "m2");
        costItem.AssignElement(wall);

        string path = Path.Combine(Path.GetTempPath(), $"scheduled_{Guid.NewGuid():N}.ifc");
        model.Save(path);
        return path;
    }

    [Fact]
    public void Cli_Schedule_ExecutesSuccessfullyAndExportsCsv()
    {
        string ifcPath = CreateModelWithScheduleAndCost();
        string csvPath = Path.Combine(Path.GetTempPath(), $"schedule_{Guid.NewGuid():N}.csv");
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            int code = Program.Main(["schedule", ifcPath, "--sim-date", "2026-02-15", "--export-csv", csvPath]);
            Assert.Equal(0, code);
            Assert.True(File.Exists(csvPath));
            Assert.Equal(
                [
                    "Schedule;TaskName;WBS;TaskType;StartDate;FinishDate;AssignedElements",
                    "Tower Schedule;Construct Walls;WBS-1.1;Construction;2026-02-01;2026-03-01;1"
                ],
                File.ReadAllLines(csvPath));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            if (File.Exists(ifcPath)) File.Delete(ifcPath);
            if (File.Exists(csvPath)) File.Delete(csvPath);
        }
    }

    [Fact]
    public void Cli_Cost_ExecutesSuccessfullyAndExportsCsv()
    {
        string ifcPath = CreateModelWithScheduleAndCost();
        string csvPath = Path.Combine(Path.GetTempPath(), $"cost_{Guid.NewGuid():N}.csv");
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            int code = Program.Main(["cost", ifcPath, "--export-csv", csvPath]);
            Assert.Equal(0, code);
            Assert.True(File.Exists(csvPath));
            Assert.Equal(
                [
                    "Schedule;CostCode;Name;UnitRate;Quantity;UnitBasis;TotalCost;Currency;AssignedElements",
                    "Master Budget;04.20.00;Wall Masonry;150;200;m2;30000;USD;1"
                ],
                File.ReadAllLines(csvPath));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            if (File.Exists(ifcPath)) File.Delete(ifcPath);
            if (File.Exists(csvPath)) File.Delete(csvPath);
        }
    }

    // One case per character that forces quoting, and one with a CRLF next to quotes and the delimiter.
    [Theory]
    [InlineData("Walls; north")]
    [InlineData("Walls, north")]
    [InlineData("Walls \"north\"")]
    [InlineData("Walls\rnorth")]
    [InlineData("Walls\nnorth")]
    [InlineData("Walls; \"north\"\r\nside")]
    public void Cli_ScheduleAndCost_ExportCsv_KeepsSpecialCharactersInTextFields(string text)
    {
        var model = IfcModel.Create("Scheduled Tower", IfcSchema.Ifc4);
        var wall = model.AddStorey("L1", 0.0).AddWall("Exterior Wall");
        model.AddWorkSchedule(text)
            .AddTask(text, text, new DateTime(2026, 2, 1), new DateTime(2026, 3, 1))
            .AssignElement(wall);
        model.AddCostSchedule(text, text, IfcCostScheduleType.Budget)
            .AddCostItem(text, text, unitRate: 150.0, quantity: 200.0, unitBasis: text)
            .AssignElement(wall);

        string ifcPath = Path.Combine(Path.GetTempPath(), $"special_{Guid.NewGuid():N}.ifc");
        string schedulePath = Path.ChangeExtension(ifcPath, ".schedule.csv");
        string costPath = Path.ChangeExtension(ifcPath, ".cost.csv");
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            model.Save(ifcPath);
            Assert.Equal(0, Program.Main(["schedule", ifcPath, "--export-csv", schedulePath]));
            Assert.Equal(0, Program.Main(["cost", ifcPath, "--export-csv", costPath]));

            var scheduleRows = ReadCsv(schedulePath);
            Assert.Equal(2, scheduleRows.Count);
            Assert.Equal(7, scheduleRows[0].Length);
            Assert.Equal([text, text, text, "Construction", "2026-02-01", "2026-03-01", "1"], scheduleRows[1]);

            var costRows = ReadCsv(costPath);
            Assert.Equal(2, costRows.Count);
            Assert.Equal(9, costRows[0].Length);
            Assert.Equal([text, text, text, "150", "200", text, "30000", text, "1"], costRows[1]);

            // The parser also accepts some unquoted commas and quotes, so check the written form too.
            string quoted = $"\"{text.Replace("\"", "\"\"")}\"";
            Assert.Contains($"{quoted};{quoted};{quoted};Construction;", File.ReadAllText(schedulePath));
            Assert.Contains($"{quoted};{quoted};{quoted};150;200;{quoted};30000;{quoted};1", File.ReadAllText(costPath));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            if (File.Exists(ifcPath)) File.Delete(ifcPath);
            if (File.Exists(schedulePath)) File.Delete(schedulePath);
            if (File.Exists(costPath)) File.Delete(costPath);
        }
    }

    // A parser from the .NET runtime, so the export is not checked by IfcIO's own CSV code.
    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(";");

        var rows = new List<string[]>();
        while (!parser.EndOfData) rows.Add(parser.ReadFields()!);
        return rows;
    }

    [Fact]
    public void Cli_Bcf_Read_ExecutesSuccessfully()
    {
        string bcfPath = Path.Combine(Path.GetTempPath(), $"issues_{Guid.NewGuid():N}.bcfzip");
        try
        {
            var archive = new BcfArchive("Coordination Check");
            var topic = archive.AddTopic("Clash at Column C3", "MEP duct interferes with structural column", "Clash", "High");
            topic.AddComment("Reviewing reroute options.", "Coordinator");
            archive.Save(bcfPath);

            int code = Program.Main(["bcf", "read", bcfPath]);
            Assert.Equal(0, code);
        }
        finally
        {
            if (File.Exists(bcfPath)) File.Delete(bcfPath);
        }
    }

    [Fact]
    public void Cli_Cost_ReportsTheBilledCurrencyOrLeavesTheMixedTotalBlank()
    {
        var model = IfcModel.Create("Budget", IfcSchema.Ifc4);
        var schedule = model.AddCostSchedule("Estimate", "EUR");
        var mixed = schedule.AddCostItem("Mixed");
        mixed.AddCostValue(10, "EUR");
        mixed.AddCostValue(20, "USD");
        schedule.AddCostItem("Dollar only").AddCostValue(20, "USD");
        model.AddCostSchedule("Dollar exposure", "EUR").AddCostItem("US supplier").AddCostValue(40, "USD");
        string path = Path.Join(Path.GetTempPath(), $"cost_{Guid.NewGuid():N}.ifc");
        string csv = Path.ChangeExtension(path, ".csv");
        var original = Console.Out;
        var originalCulture = CultureInfo.CurrentCulture;
        using var output = new StringWriter();
        try
        {
            model.Save(path);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Console.SetOut(output);
            Assert.Equal(0, Program.Main(["cost", path, "--export-csv", csv]));
            Assert.Contains("Grand Total Cost: unavailable", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("  Total Cost: unavailable", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("  Total Cost: 40.00 USD", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Cost: 20.00 USD", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("30.00 EUR", output.ToString(), StringComparison.Ordinal);
            var rows = ReadCsv(csv);
            Assert.Equal(("Mixed", "", ""), (rows[1][2], rows[1][6], rows[1][7]));
            Assert.Equal(("Dollar only", "20", "USD"), (rows[2][2], rows[2][6], rows[2][7]));
        }
        finally
        {
            Console.SetOut(original);
            CultureInfo.CurrentCulture = originalCulture;
            File.Delete(path);
            File.Delete(csv);
        }
    }

    [Fact]
    public void Cli_Patch_PrintsElementTypeWriteWarningsToStandardErrorUpToALimit()
    {
        string source = Path.Join(Path.GetTempPath(), $"types_{Guid.NewGuid():N}.ifc");
        string target = Path.ChangeExtension(source, ".out.ifc");
        var original = Console.Error;
        using var error = new StringWriter();
        try
        {
            var model = IfcModel.Create("Types", IfcSchema.Ifc2x3);
            for (int i = 1; i <= 102; i++) model.GetOrCreateType($"Door {i}", "IFCDOORSTYLE");
            File.WriteAllText(source, model.ToStepString().Replace(".NOTDEFINED.,.F.,.F.", ".WOOD.,.F.,.F."));
            Console.SetError(error);
            Assert.Equal(0, Program.Main(["patch", source, "--migrate", "ifc4", "-o", target]));
        }
        finally
        {
            Console.SetError(original);
            File.Delete(source);
            File.Delete(target);
        }
        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(50, lines.Count(line => line.Contains("omitted ConstructionType", StringComparison.Ordinal)));
        Assert.Equal(50, lines.Count(line => line.Contains("omitted Sizeable", StringComparison.Ordinal)));
        Assert.Contains("Warning: 104 more element type warnings are not listed.", lines);
    }

    [Fact]
    public void Cli_Cost_PrintsWhatTheReaderReportsToStandardError()
    {
        string ifcPath = Path.Join(Path.GetTempPath(), $"cost_{Guid.NewGuid():N}.ifc");
        var original = Console.Error;
        using var error = new StringWriter();
        try
        {
            File.WriteAllText(ifcPath, """
                ISO-10303-21;
                HEADER;
                FILE_DESCRIPTION((''),'2;1');
                FILE_NAME('','',(''),(''),'','','');
                FILE_SCHEMA(('IFC4'));
                ENDSEC;
                DATA;
                #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,#2);
                #2=IFCUNITASSIGNMENT((#3));
                #3=IFCMONETARYUNIT('EUR');
                #4=IFCMONETARYUNIT('USD');
                #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,$,$,.ESTIMATE.,$,$,$);
                #21=IFCCOSTITEM('0000000000000000000021',$,'Parent',$,$,$,$,(#23),$);
                #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
                #24=IFCCOSTITEM('0000000000000000000024',$,'Europe',$,$,$,$,(#25),$);
                #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(10.),$,$,$,$,$,$,$);
                #26=IFCCOSTITEM('0000000000000000000026',$,'America',$,$,$,$,(#27),$);
                #27=IFCCOSTVALUE($,$,#28,$,$,$,$,$,$,$);
                #28=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(20.),#4);
                #29=IFCRELNESTS('0000000000000000000029',$,$,$,#21,(#24,#26));
                #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
                ENDSEC;
                END-ISO-10303-21;
                """);
            Console.SetError(error);
            Assert.Equal(0, Program.Main(["cost", ifcPath]));
        }
        finally
        {
            Console.SetError(original);
            if (File.Exists(ifcPath)) File.Delete(ifcPath);
        }
        Assert.Contains("Warning: IFCCOSTITEM #21: its roll-up sums amounts in EUR, USD", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_ValidateIds_ReportsUnsupportedMaterialRestrictionAndPassesSupportedSpecification()
    {
        var dir = Directory.CreateTempSubdirectory("ifcio-validate-ids-");
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            var model = IfcModel.Create("IDS materials", IfcSchema.Ifc4);
            var element = model.AddExtrudedRectangle("Window", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
            element.MaterialConstituentSet = new IfcMaterialConstituentSet
            {
                Name = "Window materials",
                Constituents =
                {
                    new() { Name = "Frame", Material = new IfcMaterial { Name = "Aluminium" }, Fraction = 0.3 },
                    new() { Name = "Glazing", Material = new IfcMaterial { Name = "Glass" }, Fraction = 0.7 },
                },
            };
            string ifcPath = Path.Combine(dir.FullName, "window.ifc");
            model.Save(ifcPath);

            string supportedPath = Path.Combine(dir.FullName, "supported.ids");
            File.WriteAllText(supportedPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <ids xmlns="http://standards.buildingsmart.org/IDS">
                  <info><title>Supported material</title><version>1.0</version></info>
                  <specifications>
                    <specification name="Glass required" ifcVersion="IFC4">
                      <applicability minOccurs="1" maxOccurs="unbounded">
                        <entity><name><simpleValue>IFCBUILDINGELEMENTPROXY</simpleValue></name></entity>
                      </applicability>
                      <requirements>
                        <material><value><simpleValue>Glass</simpleValue></value></material>
                      </requirements>
                    </specification>
                  </specifications>
                </ids>
                """);
            string unsupportedPath = Path.Combine(dir.FullName, "unsupported.ids");
            File.WriteAllText(unsupportedPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <ids xmlns="http://standards.buildingsmart.org/IDS">
                  <info><title>Unsupported material</title><version>1.0</version></info>
                  <specifications>
                    <specification name="Unsupported material restriction" ifcVersion="IFC4">
                      <applicability minOccurs="1" maxOccurs="unbounded">
                        <entity><name><simpleValue>IFCBUILDINGELEMENTPROXY</simpleValue></name></entity>
                      </applicability>
                      <requirements>
                        <material><value xmlns:xs="http://www.w3.org/2001/XMLSchema">
                          <xs:restriction base="xs:string">
                            <xs:enumeration value="Glass"/><xs:pattern value="Steel"/>
                          </xs:restriction>
                        </value></material>
                      </requirements>
                    </specification>
                  </specifications>
                </ids>
                """);

            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                Console.SetOut(output);
                Console.SetError(error);
                Assert.Equal(1, Program.Main(["validate-ids", ifcPath, unsupportedPath]));
                string text = output.ToString();
                Assert.Contains("IDS Specification: \"Unsupported material\" (v1.0)", text, StringComparison.Ordinal);
                Assert.Contains("Passed: 0, Failed: 0", text, StringComparison.Ordinal);
                Assert.Contains("Not evaluated: 1", text, StringComparison.Ordinal);
                Assert.Contains("IDS Validation INCOMPLETE: unsupported specifications were not evaluated.", text, StringComparison.Ordinal);
                Assert.Contains("  [UNSUPPORTED] Unsupported material restriction: unsupported material value in requirements",
                    error.ToString(), StringComparison.Ordinal);
            }

            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                Console.SetOut(output);
                Console.SetError(error);
                Assert.Equal(0, Program.Main(["validate-ids", ifcPath, supportedPath]));
                string text = output.ToString();
                Assert.Contains("IDS Specification: \"Supported material\" (v1.0)", text, StringComparison.Ordinal);
                Assert.Contains("Passed: 1, Failed: 0", text, StringComparison.Ordinal);
                Assert.Contains("IDS Validation PASSED (100% compliant)", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Not evaluated:", text, StringComparison.Ordinal);
                Assert.DoesNotContain("[UNSUPPORTED]", error.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            dir.Delete(recursive: true);
        }
    }
}
