using IfcIO.Core;
using Xunit;

namespace IfcIO.Tests;

public class StepReaderTests
{
    [Fact]
    public void OfType_PreservesCasingAndTheLastEntityWithADuplicateId()
    {
        using var text = new StringReader("DATA;#1=IFCWALL();#2=ifcwall();#3=IfcWall();#1=IFCSLAB();ENDSEC;");
        var step = StepReader.Read(text);

        Assert.Collection(step.OfType("IFCWALL"),
            first => Assert.Equal("ifcwall", first.Type),
            second => Assert.Equal("IfcWall", second.Type));
        Assert.Equal(1, Assert.Single(step.OfType("ifcslab")).Id);
    }

    [Fact]
    public void OfType_SeesReplacementAndDeletionThroughThePublicDictionary()
    {
        using var text = new StringReader("DATA;#1=IFCWALL();#2=IFCSLAB();ENDSEC;");
        var step = StepReader.Read(text);
        Assert.Single(step.OfType("ifcwall"));

        var entities = step.Entities;
        var deferredQuery = step.OfType("IFCWALL");
        entities[1] = new StepEntity { Id = 1, Type = "IFCSLAB", RawArgs = "" };
        Assert.Empty(deferredQuery);
        Assert.Equal(2, step.OfType("ifcslab").Count());
        entities.Remove(1);
        Assert.Equal(2, Assert.Single(step.OfType("IFCSLAB")).Id);
    }

    [Fact]
    public void OfType_DoesNotReturnAnEntityRemovedDuringEnumeration()
    {
        var step = StepReader.Read(new StringReader("DATA;#1=IFCWALL();#2=IFCWALL();ENDSEC;"));
        using var enumerator = step.OfType("IFCWALL").GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current.Id);

        Assert.True(step.Entities.Remove(2));

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void GetRaw_ReusesAFullArgumentOrAnAlreadyMaterializedString()
    {
        string payload = "(" + new string('0', 10_000) + ")";
        var single = new StepEntity { Id = 1, Type = "IFCA", RawArgs = payload };
        Assert.Same(payload, single.GetRaw(0));
        var multiple = new StepEntity { Id = 2, Type = "IFCA", RawArgs = payload + ",1" };
        string materialized = multiple.Arguments[0];
        Assert.Same(materialized, multiple.GetRaw(0));
    }

    [Fact]
    public void TypedAccessorsAndMaterializedArgumentsAgreeOnQuotedAndNestedValues()
    {
        var step = StepReader.Read(new StringReader(@"DATA;#10=IFCA('a''b,(c)',(#2,(#3,#4),#5),1.25E2,.t.,$, -9);ENDSEC;"));
        var entity = step.Find(10)!;

        void Check()
        {
            Assert.Equal("a'b,(c)", entity.GetString(0));
            Assert.Collection(entity.GetRefList(1), first => Assert.Equal(2, first), second => Assert.Equal(5, second));
            Assert.Equal(125.0, entity.GetReal(2));
            Assert.True(entity.GetBool(3));
            Assert.Null(entity.GetRaw(4));
            Assert.Equal(-9, entity.GetInt(5));
            Assert.Null(entity.GetString(6));
        }

        Check();
        Assert.Equal(6, entity.Arguments.Count);
        Check();
    }

    [Theory]
    [InlineData(@"\S\D", "\u00C4")]
    [InlineData(@"\PA\\S\D", "\u00C4")]
    [InlineData(@"\PB\\S\!", "\u0104")]
    [InlineData(@"\PC\\S\!", "\u0126")]
    [InlineData(@"\PD\\S\" + "\"", "\u0138")]
    [InlineData(@"\PE\\S\0", "\u0410")]
    [InlineData(@"\PF\\S\G", "\u0627")]
    [InlineData(@"\PG\\S\P", "\u03A0")]
    [InlineData(@"\PH\\S\`", "\u05D0")]
    [InlineData(@"\PI\\S\]", "\u0130")]
    [InlineData(@"\PE\\S\0\X\C4\PA\\S\D", "\u0410\u00C4\u00C4")]
    [InlineData(@"\X4\0001F6000001F638\X0\", "\U0001F600\U0001F638")]
    [InlineData(@"\X2\03C0\X0\\X4\0001F600\X0\", "\u03C0\U0001F600")]
    [InlineData(@"\X2\00E9\N\0062\X0\", "\u00E9b")]
    [InlineData(@"\X4\0001\N\F600\F\00000062\X0\", "\U0001F600b")]
    [InlineData(@"\X4\00110000\X0\", @"\X4\00110000\X0\")]
    [InlineData(@"\X4\0000D800\X0\", @"\X4\0000D800\X0\")]
    [InlineData(@"\X4\123\X0\", @"\X4\123\X0\")]
    [InlineData(@"\X4\ABCDEF", @"\X4\ABCDEF")]
    [InlineData(@"\S\'", "\u00A7")]
    [InlineData(@"a\N\b\F\c", "abc")]
    [InlineData(@"\PG\\S\!\S\""", "\u02BD\u02BC")] // legacy .NET Greek mappings
    [InlineData(@"\PH\\S\!\S\`", "\\S\\!\u05D0")] // an unassigned byte stays as written
    public void Unescape_DecodesStepPageAndUnicodeDirectives(string source, string expected)
    {
        Assert.Equal(expected, StepWriter.Unescape(source));
    }

    [Fact]
    public void Unescape_UsesLegacyPageMappingWithoutAFileHeader()
    {
        Assert.Equal("A\u203EB", StepWriter.Unescape(@"A\PH\\S\/B"));
    }

    [Fact]
    public void GetString_UsesLegacyPageMappingOnAStandaloneEntity()
    {
        var entity = new StepEntity { Id = 1, Type = "IFCA", RawArgs = @"'A\PH\\S\/B'" };
        Assert.Equal("A\u203EB", entity.GetString(0));
    }

    [Theory]
    [InlineData("2;1", "\u203E")]
    [InlineData("4;1", "\u00AF")]
    public void Read_UsesTheDeclaredStepEditionInHeaderStrings(string level, string expected)
    {
        using var reader = new StringReader($@"HEADER; FILE_DESCRIPTION(('\PH\\S\/'),'{level}');
            FILE_NAME('\PH\\S\/', '', (), (), '', '', ''); ENDSEC;");
        var file = StepReader.Read(reader);
        Assert.Equal(expected, file.Description);
        Assert.Equal(expected, file.FileName);
    }

    [Theory]
    [InlineData(@"\PG\\S\!\S\""", "\u2018\u2019")] // ISO 8859-7:2003
    [InlineData(@"\PG\\S\$\S\%\S\*", "\u20AC\u20AF\u037A")]
    [InlineData(@"\PH\\S\/\S\}\S\~", "\u00AF\u200E\u200F")] // ISO 8859-8:1999
    public void Read_UsesCurrentPageMappingsInEntitiesWhenDeclared(string source, string expected)
    {
        using var reader = new StringReader($"HEADER; FILE_DESCRIPTION(('View'),'4;1'); ENDSEC; DATA; #1=IFCA('{source}'); ENDSEC;");
        Assert.Equal(expected, StepReader.Read(reader).Find(1)!.GetString(0));
    }

    [Theory]
    [InlineData("'2;1' \\N\\", "2;1", "\u203E")]
    [InlineData("\\F\\'2;1'", "2;1", "\u203E")]
    [InlineData("'3;1'\\N\\", "3;1", "\u00AF")]
    [InlineData("'4;1'", "4;1", "\u00AF")]
    [InlineData(@"'2;\N\1'", "2;1", "\u203E")]
    [InlineData(@"'\X\32;1'", "2;1", "\u203E")]
    [InlineData(@"'\F\3;\F\1' \N\", "3;1", "\u00AF")]
    [InlineData(@"'\X2\0032\X0\;1'", "2;1", "\u203E")]
    public void Read_DecodesTheImplementationLevel(string levelArgument, string level, string expected)
    {
        string name = @"\PH\\S\/";
        using var reader = new StringReader("HEADER; FILE_DESCRIPTION(('" + name + "')," + levelArgument + "); FILE_NAME('" + name + "', '', (), (), '', '', ''); ENDSEC;");
        var file = StepReader.Read(reader);
        Assert.Equal(level, file.ImplementationLevel);
        Assert.Equal(expected, file.Description);
        Assert.Equal(expected, file.FileName);
    }

    [Fact]
    public void Read_IgnoresRawControlCharactersAsLineBreaks()
    {
        using var reader = new StringReader(
            "DATA;\t#1\t=\tIF\fCA('a\tb\u0001c\u007Fd\\X\\09e',.EXTER\tNAL.,'\\S\\\t'',#\t2);\u001A\0 ENDSEC;");
        var file = StepReader.Read(reader);

        var entity = file.Find(1)!;
        Assert.Equal("IFCA", entity.Type);
        Assert.Equal("abcd\te", entity.GetString(0));
        Assert.Equal(".EXTERNAL.", entity.GetRaw(1));
        Assert.Equal("\u00A7", entity.GetString(2));
        Assert.Equal(2, entity.GetRef(3));
    }

    [Fact]
    public void Read_ResetsTheCodePageForEachString()
    {
        var file = StepReader.Read(new StringReader(
            @"DATA; #1=IFCA('\PE\\S\0','\S\0','\X4\0001F600\X0\'); ENDSEC;"));

        var entity = file.Find(1)!;
        Assert.Equal("\u0410", entity.GetString(0));
        Assert.Equal("\u00B0", entity.GetString(1));
        Assert.Equal("\U0001F600", entity.GetString(2));
    }

    [Fact]
    public void Read_UsesStatementBoundariesRatherThanLineBoundaries()
    {
        const string text = """
            ISO-10303-21; HEADER; FILE_SCHEMA(('IFC4')); ENDSEC;
            DATA; /* ; #99=IFCFAKE(); */ #1=IFCA('a;') /* before ; */; #2=/* inside */IFCB(#1,
              /* comment across
              two lines */(2,3)); #3=IFCC('It''s /* literal */;');
            ENDSEC; END-ISO-10303-21;
            """;

        var file = StepReader.Read(new StringReader(text));

        Assert.Equal("IFC4", file.Schema);
        Assert.Equal(3, file.Entities.Count);
        Assert.Equal("a;", file.Find(1)!.GetString(0));
        Assert.Equal("IFCB", file.Find(2)!.Type);
        Assert.Equal(1, file.Find(2)!.GetRef(0));
        Assert.Equal("(2,3)", file.Find(2)!.GetRaw(1));
        Assert.Equal("It's /* literal */;", file.Find(3)!.GetString(0));
    }

    [Fact]
    public void Read_IgnoresPhysicalBreaksButPreservesSpacesAndEncodedNewlines()
    {
        const string text = "ISO-10303-21;\nDATA;\n#1=IFCA('first;\r\n  second;\\X\\0A\nthird  ',#2);#2=IF\nCB();\nENDSEC;\n";

        var file = StepReader.Read(new StringReader(text));

        Assert.Equal("first;  second;\nthird  ", file.Find(1)!.GetString(0));
        Assert.Equal(2, file.Find(1)!.GetRef(1));
        Assert.Equal("IFCB", file.Find(2)!.Type);
    }

    [Fact]
    public void Read_UsesReadLineAndKeepsCommentAndStringStateAcrossPhysicalLines()
    {
        using var text = new LineReader(
            "DATA; /", "* #9=IFCFAKE(); *", "/ #1=IFCA('a'", "';b\\X2\\03", "C0\\X0\\'); ENDSEC;");
        var file = StepReader.Read(text);

        Assert.Single(file.Entities);
        Assert.Equal("a';b\u03C0", file.Find(1)!.GetString(0));
    }

    private sealed class LineReader(params string[] lines) : TextReader
    {
        private int _index;
        public override string? ReadLine() => _index < lines.Length ? lines[_index++] : null;
    }

    [Fact]
    public void Read_ApostropheUsedAsShiftedByteDoesNotEndTheString()
    {
        using var text = new StringReader(@"DATA;#1=IFCA('\S\'',#2);#2=IFCB('\PG\\S\P\S\'');ENDSEC;");
        var file = StepReader.Read(text);

        Assert.Equal(2, file.Entities.Count);
        Assert.Equal("\u00A7", file.Find(1)!.GetString(0));
        Assert.Equal(2, file.Find(1)!.GetRef(1));
        Assert.Equal("\u03A0\u00A7", file.Find(2)!.GetString(0));
    }

    [Theory]
    [InlineData("DATA; #1=IFCA('unfinished")]
    [InlineData("DATA; #1=IFCA(); ENDSEC; /* unfinished")]
    [InlineData("DATA; #1=IFCA(); #2=IFCB()")]
    [InlineData("DATA; #1=IFCA();")]
    public void Read_ReportsIncompleteInput(string input)
    {
        Assert.Throws<InvalidDataException>(() => StepReader.Read(new StringReader(input)));
    }

    [Fact]
    public void Read_PopulatesHeaderFieldsFromMultilineStatements()
    {
        const string text = """
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(
                ('a view; it''s valid', 'secondary'),
                '2;1');
            FILE_NAME ('owner''s model.ifc',
                '2026-11-23T15:30:00',
                ('A, First', 'B. Last'),
                ('Org (BIM)', 'Other org'),
                'Processor 1', 'Source 2', 'Approved');
            FILE_SCHEMA (('IFC2X3'));
            ENDSEC;
            DATA;
            ENDSEC;
            END-ISO-10303-21;
            """;

        var file = StepReader.Read(new StringReader(text));

        Assert.Equal("a view; it's valid", file.Description);
        Assert.Collection(file.Descriptions, first => Assert.Equal("a view; it's valid", first),
            second => Assert.Equal("secondary", second));
        Assert.Equal("2;1", file.ImplementationLevel);
        Assert.Equal("owner's model.ifc", file.FileName);
        Assert.Equal("2026-11-23T15:30:00", file.TimeStamp);
        Assert.Equal("A, First, B. Last", file.Author);
        Assert.Equal("Org (BIM), Other org", file.Organization);
        Assert.Equal("Processor 1", file.PreprocessorVersion);
        Assert.Equal("Source 2", file.OriginatingSystem);
        Assert.Equal("Approved", file.Authorization);
        Assert.Equal("IFC2X3", file.Schema);
    }

    [Fact]
    public void ReadForImport_GivesTheEntitiesOfTheEditableFile()
    {
        // A long text, a character outside Latin-1, repeated IDs in both directions and more than one storage chunk
        string longText = new('x', 5_000);
        var lines = Enumerable.Range(10, 200).Select(i => $"#{i}=IFCPOINT('{new string('p', 1_000)}',{i});");
        string text = "DATA;#1=IFCWALL('caf\u00E9');#2=IfcWall('\u0416');#3=IFCSLAB('" + longText + "');#4=IFCSLAB(1);"
            + string.Concat(lines) + "#1=IFCSLAB('" + longText + "');#3=IFCWALL(2);ENDSEC;";
        var editable = StepReader.Read(new StringReader(text));
        var imported = StepReader.ReadForImport(new StringReader(text));

        static (int, string, string) Describe(StepEntity e) => (e.Id, e.Type, e.RawArgs);
        Assert.Equal(editable.Entities.Count, imported.EntityCount);
        Assert.Equal(editable.Entities.Values.Select(Describe), imported.InFileOrder(_ => true).Select(Describe));
        foreach (string type in new[] { "ifcwall", "IFCSLAB", "IFCPOINT", "IFCDOOR" })
            Assert.Equal(editable.OfType(type).Select(Describe), imported.IndexedOfType(type).Select(Describe));
        Assert.All(editable.Entities.Values, e => Assert.Equal(Describe(e), Describe(imported.Find(e.Id)!)));
        Assert.Null(imported.Find(9));
        Assert.Null(imported.Find(null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)] // 64 texts of 1,024 characters have the size of a storage chunk
    public void ReadForImport_ReadsARecordWithoutArgumentsAtTheStartOfAChunk(int recordsBefore)
    {
        string filled = string.Concat(Enumerable.Range(10, recordsBefore).Select(i => $"#{i}=IFCPOINT('{new string('p', 1_022)}');"));
        var step = StepReader.ReadForImport(new StringReader($"DATA;{filled}#1=IFCWALL();ENDSEC;"));

        Assert.Equal("", step.Find(1)!.RawArgs);
        Assert.Equal(recordsBefore + 1, step.InFileOrder(_ => true).Count());
    }
}
