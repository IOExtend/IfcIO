using System.Text;
using IfcIO.Bcf;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class BcfArchiveTests
{
    [Fact]
    public void BcfArchive_RoundtripWithSnapshots_PreservesTopicsAndViewpoints()
    {
        const string selectedId = "3$v9a8K2n1_abcDEF01234";
        const string hiddenId = "1$a2b3c4d5_xyzUVW98765";
        var archive = new BcfArchive("MEP Coordination");

        var topic = archive.AddTopic("Pipe and Beam Interference", "Main chilled water pipe clashes with structural beam", "Clash", "Critical");
        topic.CreationAuthor = "BIM Manager";
        topic.AssignedTo = "HVAC Lead";
        topic.AddComment("Please lower the pipe run by 150mm.", "Structure Lead");

        var vp = new BcfViewpoint
        {
            CameraPosition = new IfcVector3(10.0, 5.0, 3.0),
            CameraDirection = new IfcVector3(0.0, 1.0, 0.0),
            CameraUpVector = new IfcVector3(0.0, 0.0, 1.0),
            FieldOfView = 60.0,
            SnapshotData = Encoding.UTF8.GetBytes("FAKE_PNG_BINARY_BYTES_FOR_TEST")
        };
        vp.SelectedElementGuids.Add(selectedId);
        vp.HiddenElementGuids.Add(hiddenId);
        topic.Viewpoints.Add(vp);

        using var ms = new MemoryStream();
        archive.Save(ms);
        ms.Position = 0;

        var loaded = BcfArchive.Open(ms);
        Assert.Single(loaded.Topics);
        var loadedTopic = loaded.Topics[0];

        Assert.Equal("Pipe and Beam Interference", loadedTopic.Title);
        Assert.Equal("Critical", loadedTopic.Priority);
        Assert.Equal("BIM Manager", loadedTopic.CreationAuthor);
        Assert.Equal("HVAC Lead", loadedTopic.AssignedTo);
        Assert.Single(loadedTopic.Comments);
        Assert.Equal("Please lower the pipe run by 150mm.", loadedTopic.Comments[0].Comment);

        Assert.Single(loadedTopic.Viewpoints);
        var loadedVp = loadedTopic.Viewpoints[0];
        Assert.NotNull(loadedVp.CameraPosition);
        Assert.Equal(10.0, loadedVp.CameraPosition.Value.X);
        Assert.Single(loadedVp.SelectedElementGuids);
        Assert.Equal(selectedId, loadedVp.SelectedElementGuids[0]);
        Assert.Single(loadedVp.HiddenElementGuids);
        Assert.Equal(hiddenId, loadedVp.HiddenElementGuids[0]);
        Assert.NotNull(loadedVp.SnapshotData);
        Assert.Equal("FAKE_PNG_BINARY_BYTES_FOR_TEST", Encoding.UTF8.GetString(loadedVp.SnapshotData));

        // Test archive search helpers
        var foundByElem = loaded.FindTopicsByElement(selectedId);
        Assert.Single(foundByElem);

        var foundByStatus = loaded.FindTopicsByStatus("Open");
        Assert.Single(foundByStatus);
    }

    [Fact]
    public void BcfArchive_Roundtrip_KeepsTheMomentOfDatesWithAnOffsetAndTheDueDate()
    {
        var archive = new BcfArchive("Dates");
        var topic = archive.AddTopic("Offset dates", "Written by a tool in UTC+3", "Issue", "Normal");
        topic.CreationDate = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(3));
        topic.DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, 125, TimeSpan.FromHours(-5));
        topic.AddComment("Check on site.", "Site Lead");
        topic.Comments[0].Date = new DateTimeOffset(2026, 12, 26, 9, 15, 0, TimeSpan.FromHours(1));

        string markup = ReadMarkup(archive);
        Assert.Contains("<Date>2026-12-25T07:00:00Z</Date>", markup); // header File/Date
        Assert.Contains("<CreationDate>2026-12-25T07:00:00Z</CreationDate>", markup);
        Assert.Contains("<DueDate>2026-12-31T23:30:00.125Z</DueDate>", markup);
        Assert.Contains("<Date>2026-12-26T08:15:00Z</Date>", markup); // comment

        using var ms = new MemoryStream();
        archive.Save(ms);
        ms.Position = 0;
        var loaded = Assert.Single(BcfArchive.Open(ms).Topics);

        Assert.Equal(new DateTimeOffset(2026, 12, 25, 7, 0, 0, TimeSpan.Zero), loaded.CreationDate);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 23, 30, 0, 125, TimeSpan.Zero), loaded.DueDate);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 8, 15, 0, TimeSpan.Zero), Assert.Single(loaded.Comments).Date);
    }

    [Fact]
    public void BcfArchive_WritesTopicFieldsInBcf21OrderAndWholeSecondsWithoutAFraction()
    {
        var archive = new BcfArchive("Order");
        var topic = archive.AddTopic("Ordered", "Has a description", "Issue", "Normal");
        topic.CreationDate = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        topic.AssignedTo = "Site Lead";
        topic.DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        string markup = ReadMarkup(archive);

        int creation = markup.IndexOf("<CreationDate>2026-12-25T10:00:00Z</CreationDate>", StringComparison.Ordinal);
        int due = markup.IndexOf("<DueDate>2026-12-31T18:30:00Z</DueDate>", StringComparison.Ordinal);
        int assigned = markup.IndexOf("<AssignedTo>", StringComparison.Ordinal);
        int description = markup.IndexOf("<Description>", StringComparison.Ordinal);
        Assert.True(creation >= 0 && due > creation && assigned > due && description > assigned, markup);
    }

    [Theory]
    [InlineData("18:30:00")]
    [InlineData("2026-12-31")]
    [InlineData("31/12/2026 18:30")]
    public void BcfArchive_Open_LeavesAnIncompleteDueDateUnset(string dueDate)
    {
        var archive = new BcfArchive("Incomplete");
        var topic = archive.AddTopic("Due", "Time only", "Issue", "Normal");
        topic.DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        using var edited = new MemoryStream();
        archive.Save(edited);
        using (var zip = new System.IO.Compression.ZipArchive(edited, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.Single(e => e.Name == "markup.bcf");
            string markup;
            using (var reader = new StreamReader(entry.Open())) markup = reader.ReadToEnd();
            markup = markup.Replace("<DueDate>2026-12-31T18:30:00Z</DueDate>", $"<DueDate>{dueDate}</DueDate>", StringComparison.Ordinal);
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write(markup);
        }
        edited.Position = 0;

        Assert.Null(Assert.Single(BcfArchive.Open(edited).Topics).DueDate);
    }

    [Theory]
    [InlineData("2026-12-31T24:00:00Z", "2027-01-01T00:00:00Z")]
    [InlineData("2026-12-31T24:00:00.000+02:00", "2026-12-31T22:00:00Z")]
    [InlineData("9999-12-31T24:00:00+02:00", "9999-12-31T22:00:00Z")]
    [InlineData("0001-01-01T24:00:00+14:00", "0001-01-01T10:00:00Z")]
    [InlineData("2026-12-31T24:00:00+14:00", "2026-12-31T10:00:00Z")]
    [InlineData("2026-12-31T24:00:00-14:00", "2027-01-01T14:00:00Z")]
    [InlineData("2026-12-31T24:00:00+14:01", null)]
    [InlineData("2026-12-31T24:00:00-14:01", null)]
    [InlineData("9999-12-31T24:00:00Z", null)]
    [InlineData("10000-01-01T00:00:00+02:00", "9999-12-31T22:00:00Z")]
    [InlineData("10000-01-01T02:00:00+02:00", null)]
    [InlineData("9999-12-31T23:59:59.99999999+02:00", "9999-12-31T22:00:00Z")] // the fraction rounds up a second
    [InlineData("2026-12-31T23:59:59.1234567-05:00", "2027-01-01T04:59:59.1234567Z")]
    [InlineData("2026-12-31T25:00:00Z", null)]
    [InlineData("2026-02-30T12:00:00Z", null)]
    [InlineData("2026-12-31T24:00:01Z", null)]
    [InlineData("2026-12-31T24:00:00.5Z", null)]
    public void BcfArchive_Open_ReadsTheEndOfDayAsMidnightOfTheNextDay(string dueDate, string? saved) =>
        AssertDueDateSavedAs(dueDate, saved);

    [Theory]
    [InlineData("2026-12-31T18:30:00.00100025Z", "2026-12-31T18:30:00.0010002Z")] // a midpoint rounds to even
    [InlineData("2026-12-31T18:30:00.00100025000000000001Z", "2026-12-31T18:30:00.0010003Z")]
    [InlineData("9999-12-31T22:00:00.00000005Z", "9999-12-31T22:00:00Z")]
    [InlineData("2026-12-31T18:30:00.00100035Z", "2026-12-31T18:30:00.0010004Z")]
    [InlineData("2026-12-31T18:30:00.00100025001Z", "2026-12-31T18:30:00.0010003Z")]
    [InlineData("10000-01-01T00:00:00.00000005+02:00", "9999-12-31T22:00:00Z")]
    [InlineData("10000-01-01T00:00:00.00000015+02:00", "9999-12-31T22:00:00.0000002Z")]
    [InlineData("-0001-12-31T23:00:00-02:00", "0001-01-01T01:00:00Z")]
    [InlineData("0001-01-01T01:00:00Z", "0001-01-01T01:00:00Z")]
    [InlineData("-0001-12-31T23:00:00Z", null)]
    [InlineData("-0002-12-31T23:00:00-14:00", null)]
    [InlineData("\n 2026-12-31T18:30:00Z \t", "2026-12-31T18:30:00Z")]
    [InlineData("\u00A02026-12-31T18:30:00Z\u00A0", null)]
    public void BcfArchive_Open_ReadsDueDatesAsXmlSchemaDates(string dueDate, string? saved) =>
        AssertDueDateSavedAs(dueDate, saved);

    // Spellings of one instant give the same due date and the same saved text.
    [Theory]
    [InlineData("9999-12-31T22:00:00.00000005Z", "10000-01-01T00:00:00.00000005+02:00")]
    [InlineData("2026-12-31T18:30:00.00100025000000000001Z", "2026-12-31T20:30:00.00100025000000000001+02:00")]
    [InlineData("2026-12-31T18:30:00.00100025Z", "2026-12-31T13:30:00.00100025-05:00")]
    [InlineData("2026-12-31T18:30:00Z", "2026-12-31<!-- -->T18:30:00Z")]
    public void BcfArchive_Open_ReadsEquivalentDueDatesAlike(string first, string second)
    {
        var archive = new BcfArchive("Equivalent");
        archive.AddTopic("Due", "Same instant", "Issue", "Normal").DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        var a = BcfArchive.Open(WithDueDate(archive, first));
        var b = BcfArchive.Open(WithDueDate(archive, second));

        Assert.Equal(Assert.Single(a.Topics).DueDate!.Value.UtcTicks, Assert.Single(b.Topics).DueDate!.Value.UtcTicks);
        Assert.Equal(DueDateText(ReadMarkup(a)), DueDateText(ReadMarkup(b)));
    }

    [Fact]
    public void BcfArchive_Open_KeepsASpaceBetweenCommentsInADueDate()
    {
        var archive = new BcfArchive("Split");
        archive.AddTopic("Due", "Split by comments", "Issue", "Normal").DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        var reopened = BcfArchive.Open(WithDueDate(archive, "2026-12-31<!-- --> <!-- -->T18:30:00Z"));
        Assert.Null(Assert.Single(reopened.Topics).DueDate);
        Assert.DoesNotContain("<DueDate>", ReadMarkup(reopened));
    }

    [Fact]
    public void BcfArchive_Open_LeavesADueDateWithAChildElementUnset()
    {
        var archive = new BcfArchive("Child");
        archive.AddTopic("Due", "Child element", "Issue", "Normal").DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        var reopened = BcfArchive.Open(WithDueDate(archive, "2026-12-31<X/>T18:30:00Z"));
        Assert.Null(Assert.Single(reopened.Topics).DueDate);
        Assert.DoesNotContain("<DueDate>", ReadMarkup(reopened));

        // the same text split only by a comment is a valid date
        Assert.NotNull(Assert.Single(BcfArchive.Open(WithDueDate(archive, "2026-12-31<!-- -->T18:30:00Z")).Topics).DueDate);
    }

    [Fact]
    public void BcfArchive_Open_ReadsAWhitespaceOnlyDescriptionAsEmpty()
    {
        var archive = new BcfArchive("Blank");
        archive.AddTopic("Due", "Blank description", "Issue", "Normal").Description = "placeholder";

        using var saved = new MemoryStream();
        archive.Save(saved);
        using (var zip = new System.IO.Compression.ZipArchive(saved, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.Single(e => e.Name == "markup.bcf");
            string markup;
            using (var reader = new StreamReader(entry.Open())) markup = reader.ReadToEnd();
            markup = markup.Replace("<Description>placeholder</Description>", "<Description>   </Description>", StringComparison.Ordinal);
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write(markup);
        }
        saved.Position = 0;

        var reopened = BcfArchive.Open(saved);
        Assert.Equal(string.Empty, Assert.Single(reopened.Topics).Description);
        Assert.DoesNotContain("<Description>", ReadMarkup(reopened));
    }

    [Theory]
    [InlineData("<Description xml:space=\"preserve\">first<!--a--> <!--b-->last</Description>", null, "first last")]
    [InlineData("<Description>first<!--a--> <!--b-->last</Description>", "preserve", "first last")]
    [InlineData("<Description xml:space=\"default\">first<!--a--> <!--b-->last</Description>", "preserve", "firstlast")]
    [InlineData("<Description>first<!--a--> <!--b-->last</Description>", null, "firstlast")]
    [InlineData("<Description xml:space=\" preserve \">first<!--a--> <!--b-->last</Description>", null, "first last")]
    [InlineData("<Description xml:space=\"&#x9;preserve&#x9;\">first<!--a--> <!--b-->last</Description>", null, "first last")]
    [InlineData("<Description xml:space=\" default \">first<!--a--> <!--b-->last</Description>", "preserve", "firstlast")]
    [InlineData("<Description>first<!--a--> <!--b-->last</Description>", "&#x9;preserve&#x9;", "first last")]
    public void BcfArchive_Open_KeepsWhitespaceUnderXmlSpacePreserve(string description, string? markupSpace, string expected)
    {
        var archive = new BcfArchive("Space");
        archive.AddTopic("Due", "Space", "Issue", "Normal").Description = "placeholder";

        using var saved = new MemoryStream();
        archive.Save(saved);
        using (var zip = new System.IO.Compression.ZipArchive(saved, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.Single(e => e.Name == "markup.bcf");
            string markup;
            using (var reader = new StreamReader(entry.Open())) markup = reader.ReadToEnd();
            markup = markup.Replace("<Description>placeholder</Description>", description, StringComparison.Ordinal);
            if (markupSpace is not null)
                markup = System.Text.RegularExpressions.Regex.Replace(markup, "<Markup(?=[ >])", $"<Markup xml:space=\"{markupSpace}\"");
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write(markup);
        }
        saved.Position = 0;

        Assert.Equal(expected, Assert.Single(BcfArchive.Open(saved).Topics).Description);
    }

    private static string DueDateText(string markup) =>
        System.Text.RegularExpressions.Regex.Match(markup, "<DueDate>([^<]*)</DueDate>").Groups[1].Value;

    private static void AssertDueDateSavedAs(string dueDate, string? saved)
    {
        var archive = new BcfArchive("EndOfDay");
        archive.AddTopic("Due", "End of day", "Issue", "Normal").DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        var reopened = BcfArchive.Open(WithDueDate(archive, dueDate));
        string markup = ReadMarkup(reopened);

        if (saved is null)
        {
            Assert.Null(Assert.Single(reopened.Topics).DueDate);
            Assert.DoesNotContain("<DueDate>", markup);
        }
        else
        {
            Assert.Contains($"<DueDate>{saved}</DueDate>", markup);
        }
    }

    [Fact]
    public void BcfArchive_Open_KeepsTheOffsetOfTheFileAndSavesTheUtcInstant()
    {
        var archive = new BcfArchive("Offsets");
        archive.AddTopic("Due", "Offset kept", "Issue", "Normal").DueDate = new DateTimeOffset(2026, 12, 31, 18, 30, 0, TimeSpan.Zero);

        var reopened = BcfArchive.Open(WithDueDate(archive, "2026-01-01T00:30:00.125+03:00"));

        var due = Assert.Single(reopened.Topics).DueDate!.Value;
        Assert.Equal(TimeSpan.FromHours(3), due.Offset);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 30, 0, 125), due.DateTime);
        Assert.Contains("<DueDate>2025-12-31T21:30:00.125Z</DueDate>", ReadMarkup(reopened));
    }

    private static MemoryStream WithDueDate(BcfArchive archive, string dueDate)
    {
        var edited = new MemoryStream();
        archive.Save(edited);
        using (var zip = new System.IO.Compression.ZipArchive(edited, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.Single(e => e.Name == "markup.bcf");
            string markup;
            using (var reader = new StreamReader(entry.Open())) markup = reader.ReadToEnd();
            markup = System.Text.RegularExpressions.Regex.Replace(markup, "<DueDate>[^<]*</DueDate>", $"<DueDate>{dueDate}</DueDate>");
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write(markup);
        }
        edited.Position = 0;
        return edited;
    }

    private static string ReadMarkup(BcfArchive archive)
    {
        using var ms = new MemoryStream();
        archive.Save(ms);
        ms.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.Entries.Single(e => e.Name == "markup.bcf").Open());
        return reader.ReadToEnd();
    }

    // A written archive with its bcf.version replaced, or removed when version is null
    private static MemoryStream ArchiveWithVersion(string? versionXml, bool versionCompressedWithBZip2 = false)
    {
        var archive = new BcfArchive("Project");
        archive.AddTopic("Duct clash").AddComment("Move the duct.", "Lead");
        var written = new MemoryStream();
        archive.Save(written);

        var result = new MemoryStream();
        using (var source = new System.IO.Compression.ZipArchive(new MemoryStream(written.ToArray()), System.IO.Compression.ZipArchiveMode.Read))
        using (var target = new System.IO.Compression.ZipArchive(result, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                if (entry.FullName == "bcf.version") continue;
                var copy = target.CreateEntry(entry.FullName);
                using var from = entry.Open();
                using var to = copy.Open();
                from.CopyTo(to);
            }

            if (versionXml is not null)
            {
                var level = versionCompressedWithBZip2 ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal;
                using var w = new StreamWriter(target.CreateEntry("bcf.version", level).Open(), new UTF8Encoding(false));
                w.Write(versionXml);
            }
        }

        if (versionCompressedWithBZip2) MarkBZip2(result.GetBuffer().AsSpan(0, (int)result.Length), "bcf.version");
        result.Position = 0;
        return result;
    }

    // Sets the compression method of one stored member to BZip2 (12) in its local and central headers, which the zip
    // reader cannot decode
    private static void MarkBZip2(Span<byte> zip, string name)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        for (int i = 0; i + 46 < zip.Length; i++)
        {
            uint signature = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(zip[i..]);
            int nameAt = signature switch { 0x04034b50 => 30, 0x02014b50 => 46, _ => -1 };
            int methodAt = signature == 0x04034b50 ? 8 : 10;
            if (nameAt < 0 || !zip.Slice(i + nameAt, nameBytes.Length).SequenceEqual(nameBytes)) continue;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(zip[(i + methodAt)..], 12);
        }
    }

    [Theory]
    [InlineData("3.0")]
    [InlineData("1.0")]
    public void Open_RejectsAnArchiveOfAnotherBcfVersion(string version)
    {
        using var stream = ArchiveWithVersion($"<?xml version=\"1.0\"?><Version VersionId=\"{version}\" />");
        var error = Assert.Throws<NotSupportedException>(() => BcfArchive.Open(stream));
        Assert.Contains($"'{version}'", error.Message);
    }

    [Theory]
    [InlineData("<Version VersionId=\"2.0\" />")]
    [InlineData("<Version VersionId=\" 2.1 \" DetailedVersion=\"2.1\" />")]
    [InlineData("<Version />")]
    [InlineData("<Metadata VersionId=\"3.0\" />")]
    [InlineData("<m:Version xmlns:m=\"urn:archive-metadata\" VersionId=\"3.0\" />")]
    [InlineData("<Version xmlns=\"urn:archive-metadata\" VersionId=\"3.0\" />")]
    [InlineData("<Version VersionId=\"3.0\"><unclosed></Version>")]
    [InlineData("not xml")]
    [InlineData(null)]
    public void Open_ReadsVersion2AndArchivesThatNameNoVersion(string? versionXml)
    {
        using var stream = ArchiveWithVersion(versionXml);
        var topic = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal("Duct clash", topic.Title);
        Assert.Equal("Move the duct.", Assert.Single(topic.Comments).Comment);
    }

    [Theory]
    [InlineData("<Version VersionId=\"2.1\"><!--{0}--></Version>")]
    [InlineData("<Version><!--{0}--></Version>")]
    [InlineData("<Metadata VersionId=\"3.0\"><!--{0}--></Metadata>")]
    public void Open_ReadsAnArchiveWhoseVersionMemberIsOverTheLimit(string format)
    {
        using var stream = ArchiveWithVersion(string.Format(System.Globalization.CultureInfo.InvariantCulture, format, new string('a', 70_000)));
        var topic = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal("Move the duct.", Assert.Single(topic.Comments).Comment);
    }

    // The member names 3.0 before it reaches the limit, at the limit or one character past it
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5_000)]
    public void Open_RejectsAnUnsupportedVersionWhoseMemberGoesOnPastTheLimit(int pastLimit)
    {
        const string start = "<Version VersionId=\"3.0\"><!--";
        const string end = "--></Version>";
        string versionXml = start + new string('a', 64 * 1024 - start.Length - end.Length + pastLimit) + end;
        Assert.Equal(64 * 1024 + pastLimit, versionXml.Length);
        using var stream = ArchiveWithVersion(versionXml);
        Assert.Contains("'3.0'", Assert.Throws<NotSupportedException>(() => BcfArchive.Open(stream)).Message);
    }

    // The declaration ends on the last byte within the limit; the bytes read together with the byte past it still count.
    // Seeded random letters keep the deflate output irregular, so a read can straddle the limit.
    [Fact]
    public void Open_RejectsAnUnsupportedVersionThatEndsAtTheLimit()
    {
        const string declaration = "<Version VersionId=\"3.0\" />";
        var random = new Random(0);
        var letters = new char[64 * 1024 - "<!---->".Length - declaration.Length];
        for (int i = 0; i < letters.Length; i++) letters[i] = (char)('A' + random.Next(26));
        string versionXml = "<!--" + new string(letters) + "-->" + declaration + "<!--tail-->";
        Assert.Equal(64 * 1024 + "<!--tail-->".Length, versionXml.Length);
        using var stream = ArchiveWithVersion(versionXml);
        Assert.Contains("'3.0'", Assert.Throws<NotSupportedException>(() => BcfArchive.Open(stream)).Message);
    }

    [Fact]
    public void Open_ShowsAVersionWithLineBreaksOnOneLine()
    {
        using var stream = ArchiveWithVersion("<Version VersionId=\"3.0&#10;preview&#9;x\" />");
        string message = Assert.Throws<NotSupportedException>(() => BcfArchive.Open(stream)).Message;
        Assert.Contains("'3.0\\u000Apreview\\u0009x'", message);
        Assert.DoesNotContain('\n', message);
        Assert.DoesNotContain('\t', message);
    }

    // A stream over the archive that fails when a read starts in the data of one member, as reading that member does
    private sealed class FailingMemberStream(byte[] data, string member) : MemoryStream(data, writable: false)
    {
        private readonly (long Start, long End) _range = MemberData(data, member);

        private static (long, long) MemberData(byte[] zip, string name)
        {
            byte[] nameBytes = Encoding.ASCII.GetBytes(name);
            for (int i = 0; i + 30 < zip.Length; i++)
            {
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) != 0x04034b50) continue;
                int nameLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(i + 26));
                if (!zip.AsSpan(i + 30, nameLength).SequenceEqual(nameBytes)) continue;
                int extraLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(i + 28));
                uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i + 18));
                long start = i + 30 + nameLength + extraLength;
                return (start, start + Math.Max(size, 1));
            }
            throw new InvalidOperationException($"{name} is not in the archive");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Fail();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Fail();
            return base.Read(buffer);
        }

        private void Fail()
        {
            if (Position >= _range.Start && Position < _range.End) throw new IOException($"Cannot read {member}.");
        }
    }

    [Fact]
    public void Open_ReadsAnArchiveWhoseVersionMemberCannotBeRead()
    {
        using var written = ArchiveWithVersion("<Version VersionId=\"3.0\" />");
        using var stream = new FailingMemberStream(written.ToArray(), "bcf.version");
        var topic = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal("Move the duct.", Assert.Single(topic.Comments).Comment);
    }

    [Fact]
    public void Open_StillFailsWhenATopicCannotBeRead()
    {
        using var written = ArchiveWithVersion("<Version VersionId=\"2.1\" />");
        string markup;
        using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(written.ToArray()), System.IO.Compression.ZipArchiveMode.Read))
            markup = archive.Entries.Single(e => e.Name == "markup.bcf").FullName;
        using var stream = new FailingMemberStream(written.ToArray(), markup);
        Assert.Throws<IOException>(() => BcfArchive.Open(stream));
    }

    [Theory]
    [InlineData("Metadata")]
    [InlineData("Version")]
    public void Open_DoesNotHoldALargeVersionMemberInMemory(string rootName)
    {
        static long AllocatedByOpening(string versionXml)
        {
            using var stream = ArchiveWithVersion(versionXml);
            BcfArchive.Open(stream); // the first call also allocates what is set up once
            stream.Position = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            var archive = BcfArchive.Open(stream);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Single(archive.Topics);
            return allocated;
        }

        long small = AllocatedByOpening($"<{rootName} />");
        long large = AllocatedByOpening($"<{rootName}>{string.Concat(Enumerable.Repeat("<a b=\"c\" />", 200_000))}</{rootName}>");
        Assert.InRange(large - small, long.MinValue, 1024 * 1024);
    }

    [Fact]
    public void Open_ReadsAnArchiveWhoseVersionMemberCannotBeDecoded()
    {
        using var stream = ArchiveWithVersion("<Version VersionId=\"3.0\" />", versionCompressedWithBZip2: true);
        var topic = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal("Move the duct.", Assert.Single(topic.Comments).Comment);
    }
}
