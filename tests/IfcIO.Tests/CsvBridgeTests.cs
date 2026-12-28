using System.Globalization;
using System.Text;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class CsvBridgeTests
{
    [Fact]
    public void ExportCsv_WritesHeaderAndPropertyValues()
    {
        var model = IfcModel.Create("CSV Export Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var wall = new IfcElement
        {
            Id = 1,
            Name = "External Wall",
            IfcType = "IfcWall",
            GlobalId = "0X_WALL_GUID_12345"
        };
        var pset = new IfcPropertySet { Name = "Pset_WallCommon" };
        pset.Add("FireRating", 120);
        pset.Add("LoadBearing", true);
        wall.PropertySets.Add(pset);

        storey.Elements.Add(wall);

        using var sw = new StringWriter();
        model.ExportCsv(sw, ["FireRating", "LoadBearing"], ";");

        string csvOutput = sw.ToString();
        var lines = csvOutput.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Equal("Id;GlobalId;Type;Name;Storey;FireRating;LoadBearing", lines[0]);
        Assert.Equal("1;0X_WALL_GUID_12345;IfcWall;External Wall;Level 1;120;.T.", lines[1]);
    }

    [Fact]
    public void ImportCsv_UpdatesPropertiesOnMatchingElements()
    {
        var model = IfcModel.Create("CSV Import Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var wall = new IfcElement
        {
            Id = 42,
            Name = "Original Name",
            IfcType = "IfcWall",
            GlobalId = "GUID_TARGET_001"
        };
        var pset = new IfcPropertySet { Name = "Pset_WallCommon" };
        pset.Add("FireRating", 30);
        wall.PropertySets.Add(pset);

        storey.Elements.Add(wall);

        string csvData = """
            Id;GlobalId;Type;Name;Storey;Pset_WallCommon.FireRating;Pset_WallCommon.AcousticRating
            42;GUID_TARGET_001;IfcWall;Original Name;Level 1;90;45dB
            """;

        using var sr = new StringReader(csvData);
        var (elementsUpdated, propertiesUpdated) = model.ImportCsv(sr, ";");

        Assert.Equal(1, elementsUpdated);
        Assert.Equal(2, propertiesUpdated);

        Assert.Equal("90", pset.GetValue("FireRating"));
        Assert.Equal("45dB", pset.GetValue("AcousticRating"));
    }

    [Fact]
    public void ExportAndImport_RoundtripsPropertyModifications()
    {
        var model = IfcModel.Create("Roundtrip Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var col = new IfcElement
        {
            Id = 10,
            Name = "Column 10",
            IfcType = "IfcColumn",
            GlobalId = "COL_GUID_10"
        };
        var pset = new IfcPropertySet { Name = "CustomProps" };
        pset.Add("Manufacturer", "Acme Precast");
        col.PropertySets.Add(pset);
        storey.Elements.Add(col);

        // Export to CSV
        var sb = new StringBuilder();
        using (var sw = new StringWriter(sb))
        {
            model.ExportCsv(sw, ["CustomProps.Manufacturer"], ",");
        }

        // Edit CSV
        string modifiedCsv = sb.ToString().Replace("Acme Precast", "Global Steel Ltd");

        // Import back
        using (var sr = new StringReader(modifiedCsv))
        {
            var (elems, props) = model.ImportCsv(sr, ",");
            Assert.Equal(1, elems);
            Assert.Equal(1, props);
        }

        Assert.Equal("Global Steel Ltd", pset.GetValue("Manufacturer"));
    }

    [Theory]
    [InlineData("\n", "\n", true)]
    [InlineData("\n", "\r\n", false)]
    [InlineData("\r\n", "\n", false)]
    [InlineData("\r\n", "\r\n", true)]
    [InlineData("\r", "\r", true)]
    public void ImportCsv_KeepsLineBreaksInsideQuotedFields(string fieldBreak, string rowEnd, bool finalRowEnd)
    {
        var (model, psets) = CreateWalls(2);
        string csv = string.Join(
            rowEnd,
            "Id;GlobalId;Name;Pset.Note",
            $"1;GUID_1;\"Two{fieldBreak}lines\";\"first{fieldBreak}{fieldBreak}second\"",
            $"2;GUID_2;Wall 2;\"say \"\"hi\"\"{fieldBreak}\"\"bye\"\"\"") + (finalRowEnd ? rowEnd : string.Empty);

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((2, 2), result);
        Assert.Equal($"first{fieldBreak}{fieldBreak}second", psets[0].GetValue("Note"));
        Assert.Equal($"say \"hi\"{fieldBreak}\"bye\"", psets[1].GetValue("Note"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ImportCsv_KeepsLineBreakInHeaderField(string fieldBreak)
    {
        var (model, psets) = CreateWalls(1);
        string csv = $"Id;\"Pset.Fire{fieldBreak}Rating\"\n1;90\n";

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((1, 1), result);
        Assert.Equal("90", psets[0].GetValue($"Fire{fieldBreak}Rating"));
    }

    [Theory]
    [InlineData(";")]
    [InlineData(",")]
    [InlineData("|")]
    [InlineData("\t")]
    [InlineData("||")]
    public void ExportAndImportCsv_KeepsEveryRowAndValue(string delimiter)
    {
        string[] notes = [$"left{delimiter}right", "one\r\ntwo\nthree", "12\" pipe\n\"\"", "a;b,c|d\te", "ends with |"];
        string[] columns = ["Pset.Note", "Pset.Multi\r\nline"];
        var (source, sourcePsets) = CreateWalls(notes.Length);
        for (int i = 0; i < notes.Length; i++)
        {
            source.Storeys[0].Elements[i].Name = $"{delimiter}Two\nlines \"{i}\"";
            ((IfcPropertySingleValue)sourcePsets[i].Properties[0]).Value = notes[i];
            sourcePsets[i].Add("Multi\r\nline", notes[^(i + 1)]);
        }

        using var writer = new StringWriter();
        source.ExportCsv(writer, columns, delimiter);
        var (target, targetPsets) = CreateWalls(notes.Length);
        var result = target.ImportCsv(new StringReader(writer.ToString()), delimiter);

        Assert.Equal((notes.Length, 2 * notes.Length), result);
        for (int i = 0; i < notes.Length; i++)
        {
            Assert.Equal(notes[i], targetPsets[i].GetValue("Note"));
            Assert.Equal(notes[^(i + 1)], targetPsets[i].GetValue("Multi\r\nline"));
        }
    }

    [Theory]
    [InlineData("|", "a|b", "\"a|b\"")]
    [InlineData("\t", "a\tb", "\"a\tb\"")]
    [InlineData("|", "a;b", "\"a;b\"")]
    [InlineData("\t", "a,b", "\"a,b\"")]
    [InlineData(";", "a|b\tc", "a|b\tc")]
    [InlineData("||", "a|", "\"a|\"")]
    [InlineData("||", "a|b", "a|b")]
    public void ExportCsv_QuotesValuesThatWouldSplitAtTheDelimiter(string delimiter, string value, string field)
    {
        var (model, psets) = CreateWalls(1);
        ((IfcPropertySingleValue)psets[0].Properties[0]).Value = value;

        using var writer = new StringWriter();
        model.ExportCsv(writer, ["Note"], delimiter);

        Assert.Equal(
            string.Join(delimiter, "1", "GUID_1", "IfcWall", "Wall", "Level 1", field),
            writer.ToString().Split(Environment.NewLine)[1]);
    }

    [Theory]
    [InlineData("Id;Pset.Note\n1;new\n2;\"never closed", 3)]
    [InlineData("Id;Pset.Note\r\n1;\"new\r\nvalue\"\r\n2;\"never closed\r\n", 4)]
    [InlineData("Id;Pset.Note\r1;new\r2;\"never closed\r", 3)]
    [InlineData("Id;Pset.Note\n1;new\n2;\"quote missing\n1;\"a;b\"\n", 3)]
    [InlineData("Id;Pset.Note\n1;\"not closed", 2)]
    public void ImportCsv_MalformedQuotedField_ThrowsAndLeavesModelUnchanged(string csv, int line)
    {
        var (model, psets) = CreateWalls(2);

        var error = Assert.Throws<FormatException>(() => model.ImportCsv(new StringReader(csv), ";"));

        Assert.Contains($"line {line.ToString(CultureInfo.InvariantCulture)} ", error.Message, StringComparison.Ordinal);
        Assert.All(psets, pset => Assert.Equal("old", Assert.IsType<IfcPropertySingleValue>(Assert.Single(pset.Properties)).Value));
        Assert.All(model.AllElements, element => Assert.Single(element.PropertySets));
    }

    [Fact]
    public void ImportCsv_QuoteInsideUnquotedField_DoesNotJoinRows()
    {
        var (model, psets) = CreateWalls(2);
        string csv = "Id;Name;Pset.Note\n1;5\" pipe;new\n2;6\" pipe;12\" duct\n";

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((2, 2), result);
        Assert.Equal("new", psets[0].GetValue("Note"));
        Assert.Equal("12\" duct", psets[1].GetValue("Note"));
    }

    [Fact]
    public void ImportCsv_AllowsSpacesAroundQuotedFields()
    {
        var (model, psets) = CreateWalls(2);
        string csv = "Id;Pset.Note;Pset.Other\n1; \"a;\nb\" ;x\n2;\"ab\"c;y\n";

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((2, 4), result);
        Assert.Equal("a;\nb", psets[0].GetValue("Note"));
        Assert.Equal("abc", psets[1].GetValue("Note"));
    }

    [Fact]
    public void ImportCsv_SkipsBlankLinesAndAcceptsShortRows()
    {
        var (model, psets) = CreateWalls(2);
        string csv = "Id\tPset.Note\r\n\r\n   \n\t\n1\tnew\n2";

        var result = model.ImportCsv(new StringReader(csv), "\t");

        Assert.Equal((1, 1), result);
        Assert.Equal("new", psets[0].GetValue("Note"));
        Assert.Equal("old", psets[1].GetValue("Note"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\nId;Pset.Note\n1;new\n")]
    [InlineData("\n1;\"not closed")]
    [InlineData("\r\n1;\"not closed")]
    public void ImportCsv_WithoutHeaderLine_ImportsNothing(string csv)
    {
        var (model, psets) = CreateWalls(1);

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((0, 0), result);
        Assert.Equal("old", psets[0].GetValue("Note"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void ImportCsv_BlankFirstLine_LeavesReaderAtTheNextLine(string rowEnd)
    {
        string csv = string.Join(rowEnd, string.Empty, "Id;Pset.Note", "1;new", string.Empty);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        foreach (TextReader reader in new TextReader[] { new StringReader(csv), new StreamReader(stream) })
        {
            var (model, psets) = CreateWalls(1);

            Assert.Equal((0, 0), model.ImportCsv(reader, ";"));
            Assert.Equal((1, 1), model.ImportCsv(reader, ";"));
            Assert.Equal("new", psets[0].GetValue("Note"));
        }
    }

    [Theory]
    [InlineData("Name;Pset.Note", ";", "\n")]
    [InlineData("Name;Pset.Note", ";", "\r")]
    [InlineData("\"Na\nme\";Pset.Note", ";", "\r\n")]
    [InlineData("Name|", "||", "\n")] // The look-ahead for the delimiter reaches the line break
    [InlineData("Name|", "||", "\r")]
    [InlineData("Name|", "||", "\r\n")]
    public void ImportCsv_RejectedHeader_ConsumesOnlyTheHeader(string header, string delimiter, string rowEnd)
    {
        var (model, _) = CreateWalls(1);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(header + rowEnd + "next" + rowEnd));
        using var reader = new StreamReader(stream);

        Assert.Throws<FormatException>(() => model.ImportCsv(reader, delimiter));

        Assert.Equal("next", reader.ReadLine());
    }

    [Theory]
    [InlineData("Id;Pset.Note\r\n1;new\r\n", ";", "new")]
    [InlineData("Id||Pset.Note\r\n\r\n1||\"a||\"\"b\"\"\"", "||", "a||\"b\"")]
    [InlineData("Id;Pset.Note\n1;one\";two\n", ";", "one;two")]
    public void ImportCsv_ReadLineOnlyReader_UpdatesProperties(string csv, string delimiter, string expected)
    {
        var (model, psets) = CreateWalls(1);
        using var reader = new LineOnlyReader(csv);

        Assert.Equal((1, 1), model.ImportCsv(reader, delimiter));
        Assert.Equal(expected, psets[0].GetValue("Note"));
    }

    [Fact]
    public void ImportCsv_ReadLineOnlyReader_LeavesLaterLinesAfterRejectedHeader()
    {
        var (model, _) = CreateWalls(1);
        using var reader = new LineOnlyReader("Name;Pset.Note\r\nnext\r\n");

        Assert.Throws<FormatException>(() => model.ImportCsv(reader, ";"));
        Assert.Equal("next", reader.ReadLine());
    }

    private sealed class LineOnlyReader(string content) : TextReader
    {
        private readonly StringReader _reader = new(content);

        public override string? ReadLine() => _reader.ReadLine();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _reader.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void ImportCsv_RepeatedRows_KeepTheFirstTypeAndOrderAndTheLastValue()
    {
        var (model, psets) = CreateWalls(1);
        string csv = "Id;Pset.Count;Pset.Other;pset.other\n1;1;a;b\n1;2;c\n1;three\n";

        var result = model.ImportCsv(new StringReader(csv), ";");

        Assert.Equal((3, 6), result);
        Assert.Equal(["Note", "Count", "Other"], psets[0].Properties.Select(p => p.Name));
        Assert.Equal("IfcInteger", ((IfcPropertySingleValue)psets[0].Properties[1]).Type);
        Assert.Equal("three", psets[0].GetValue("Count"));
        Assert.Equal("c", psets[0].GetValue("Other"));
    }

    [Theory]
    [InlineData("1;a\n2;b\n1;c\n", "c", "b")]
    [InlineData("1;a\n1;b\n2;c\n", "b", "c")]
    [InlineData("2;a\n1;b\n2;c\n1;d\n", "d", "c")]
    public void ImportCsv_SharedPropertySet_TakesTheLastValueForEachElement(string rows, string first, string second)
    {
        var (model, psets) = CreateWalls(2);
        model.AllElements.Last().PropertySets[0] = psets[0];

        model.ImportCsv(new StringReader("Id;Pset.Note\n" + rows), ";");

        Assert.Equal([first, second], model.AllElements.Select(e => e.PropertySets[0].GetValue("Note")));
        Assert.Equal("old", psets[0].GetValue("Note"));
    }

    [Fact]
    public void ImportCsv_UpdatesDistinctElementsThatCompareEqual()
    {
        var model = IfcModel.Create("CSV Records Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);
        var first = new SourceElement(42) { Id = 1, Name = "First", GlobalId = "G1" };
        var second = new SourceElement(42) { Id = 2, Name = "Second", GlobalId = "G2" };
        storey.Elements.Add(first);
        storey.Elements.Add(second);

        using var reader = new StringReader("GlobalId;Pset.Note\nG1;first\nG2;second\n");
        Assert.Equal((2, 2), model.ImportCsv(reader, ";"));
        Assert.Equal("first", Assert.Single(first.PropertySets).GetValue("Note"));
        Assert.Equal("second", Assert.Single(second.PropertySets).GetValue("Note"));
    }

    private sealed class SourceElement(int sourceId) : IfcElement
    {
        private int SourceId { get; } = sourceId;

        public override bool Equals(object? obj) => obj is SourceElement other && SourceId == other.SourceId;
        public override int GetHashCode() => SourceId;
    }

    private static (IfcModel Model, IfcPropertySet[] Psets) CreateWalls(int count)
    {
        var model = IfcModel.Create("CSV Records Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);
        var psets = new IfcPropertySet[count];
        for (int i = 0; i < count; i++)
        {
            int id = i + 1;
            psets[i] = new IfcPropertySet { Name = "Pset" };
            psets[i].Add("Note", "old");
            var wall = new IfcElement
            {
                Id = id,
                Name = "Wall",
                IfcType = "IfcWall",
                GlobalId = "GUID_" + id.ToString(CultureInfo.InvariantCulture)
            };
            wall.PropertySets.Add(psets[i]);
            storey.Elements.Add(wall);
        }

        return (model, psets);
    }
}
