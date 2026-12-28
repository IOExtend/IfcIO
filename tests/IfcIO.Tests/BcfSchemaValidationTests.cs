using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using IfcIO.Bcf;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

// The archive the exporter writes validates against the buildingSMART BCF 2.1 schemas, and the markup refers only
// to files the archive holds.
public class BcfSchemaValidationTests
{
    private static XmlSchemaSet Schema(string name)
    {
        using var stream = typeof(BcfSchemaValidationTests).Assembly.GetManifestResourceStream($"IfcIO.Tests.Schemas.Bcf21.{name}");
        Assert.NotNull(stream);
        using var reader = XmlReader.Create(stream);
        var schemas = new XmlSchemaSet();
        schemas.Add(null, reader);
        schemas.Compile();
        return schemas;
    }

    private static List<string> Validate(ZipArchive archive)
    {
        var errors = new List<string>();
        foreach (var entry in archive.Entries)
        {
            string? schema = entry.Name switch
            {
                "bcf.version" => "version.xsd",
                "markup.bcf" => "markup.xsd",
                _ when entry.Name.EndsWith(".bcfv", StringComparison.Ordinal) => "visinfo.xsd",
                _ => null,
            };
            if (schema is null) continue;
            var settings = new XmlReaderSettings
            {
                ValidationType = ValidationType.Schema,
                Schemas = Schema(schema),
                ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings,
            };
            settings.ValidationEventHandler += (_, e) => errors.Add($"{entry.FullName}: {e.Message}");
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, settings);
            // Reading the whole member is what runs the validation; the handler collects the errors
            while (reader.Read())
                continue;
        }
        return errors;
    }

    private static BcfTopic Topic(bool defaultVisibility, bool selection, bool exceptions, bool camera, bool snapshots)
    {
        var topic = new BcfTopic("Clash between wall and duct", "Duct passes through the wall", "Clash", "High")
        {
            AssignedTo = "mep@example.com",
            DueDate = new DateTimeOffset(2027, 1, 15, 12, 0, 0, TimeSpan.Zero),
        };
        for (int i = 0; i < 2; i++)
        {
            var viewpoint = new BcfViewpoint { DefaultVisibility = defaultVisibility };
            if (camera)
            {
                viewpoint.CameraPosition = new IfcVector3(10, 5, 3);
                viewpoint.CameraDirection = new IfcVector3(-1, 0, 0);
                viewpoint.CameraUpVector = new IfcVector3(0, 0, 1);
                viewpoint.FieldOfView = 50;
            }
            if (selection) viewpoint.SelectedElementGuids.Add("2O2Fr$t4X7Zf8NOew3FLOH");
            if (exceptions)
            {
                viewpoint.HiddenElementGuids.Add("2O2Fr$t4X7Zf8NOew3FLOI");
                viewpoint.VisibleElementGuids.Add("2O2Fr$t4X7Zf8NOew3FLOJ");
            }
            if (snapshots)
            {
                viewpoint.SnapshotData = [0x89, 0x50, 0x4E, 0x47, (byte)i];
                viewpoint.SnapshotFileName = "chosen-by-caller.png";
            }
            topic.Viewpoints.Add(viewpoint);
        }
        topic.AddComment("Reroute the duct", "coordinator", topic.Viewpoints[0].ViewpointGuid);
        topic.AddComment("Agreed", "architect");
        return topic;
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, false, true)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, false, true, false)]
    public void Write_ProducesFilesTheBcf21SchemasAccept(bool defaultVisibility, bool selection, bool exceptions, bool camera, bool snapshots)
    {
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [Topic(defaultVisibility, selection, exceptions, camera, snapshots), new BcfTopic("Bare topic")]);
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var errors = Validate(archive);
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.Equal("2.1", XDocument.Load(archive.GetEntry("bcf.version")!.Open()).Root!.Element("DetailedVersion")?.Value);

        var names = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        foreach (var markup in archive.Entries.Where(e => e.Name == "markup.bcf"))
        {
            string folder = markup.FullName[..markup.FullName.IndexOf('/', StringComparison.Ordinal)];
            var root = XDocument.Load(markup.Open()).Root!;
            Assert.Equal(XNamespace.None, root.Name.Namespace);
            foreach (var reference in root.Elements("Viewpoints").SelectMany(v => v.Elements()).Where(e => e.Name.LocalName is "Viewpoint" or "Snapshot"))
                Assert.Contains($"{folder}/{reference.Value}", names);
        }
    }

    [Fact]
    public void WriteAndRead_KeepTheViewpointsAndSnapshot()
    {
        var topic = Topic(defaultVisibility: false, selection: true, exceptions: true, camera: true, snapshots: true);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;

        var read = Assert.Single(BcfZipExporter.Read(stream));
        Assert.Equal(2, read.Viewpoints.Count);
        var first = read.Viewpoints.Single(v => v.ViewpointGuid == topic.Viewpoints[0].ViewpointGuid);
        Assert.False(first.DefaultVisibility);
        Assert.Equal(["2O2Fr$t4X7Zf8NOew3FLOH"], first.SelectedElementGuids);
        Assert.Equal(["2O2Fr$t4X7Zf8NOew3FLOJ"], first.VisibleElementGuids);
        Assert.Equal(new IfcVector3(10, 5, 3), first.CameraPosition);
        Assert.Equal(50, first.FieldOfView);
        Assert.Equal("snapshot.png", first.SnapshotFileName);
        Assert.Equal(2, read.Comments.Count);
    }

    [Fact]
    public void Write_KeepsSnapshotLinksWhenAnOverlappingWriteReordersTheSameViews()
    {
        var topic = Topic(true, false, false, false, true);
        var reversed = new BcfTopic("Reversed");
        reversed.Viewpoints.AddRange(topic.Viewpoints.AsEnumerable().Reverse());
        using var other = new MemoryStream();
        using var stream = new OnMemberWriteStream($"{topic.TopicGuid:D}/viewpoint.bcfv",
            () => BcfZipExporter.Write(other, [reversed]));

        BcfZipExporter.Write(stream, [topic]);

        Assert.True(stream.Triggered);
        AssertSnapshotLinks(stream, topic);
        AssertSnapshotLinks(other, reversed);
        Assert.All(topic.Viewpoints, v => Assert.Equal("chosen-by-caller.png", v.SnapshotFileName));
    }

    [Fact]
    public void Write_UsesCompatibilityNameForFirstNonemptySnapshot()
    {
        var topic = Topic(true, false, false, false, true);
        topic.Viewpoints[0].SnapshotData = [];
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);

        AssertSnapshotLinks(stream, topic);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenAndSave_PreserveSnapshotBytesByViewpointGuid(bool onlySecondHasSnapshot)
    {
        var topic = Topic(true, false, false, false, true);
        if (onlySecondHasSnapshot) topic.Viewpoints[0].SnapshotData = null;
        var original = new BcfArchive();
        original.Topics.Add(topic);
        using var initial = new MemoryStream();
        original.Save(initial);
        initial.Position = 0;

        var reopened = BcfArchive.Open(initial);
        var loaded = Assert.Single(reopened.Topics);
        foreach (var expected in topic.Viewpoints)
        {
            var actual = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid);
            Assert.Equal(expected.SnapshotData, actual.SnapshotData);
        }

        using var saved = new MemoryStream();
        reopened.Save(saved);
        AssertSnapshotLinks(saved, topic);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(false, true, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, null)]
    [InlineData(true, false, "viewpoint.bcfv")]
    [InlineData(true, false, "primary.bcfv")]
    [InlineData(true, false, null, "Snapshot.PNG")]
    [InlineData(true, false, null, "snapshot.png", "Snapshot.PNG")]
    [InlineData(true, false, null, "Snapshot.PNG", "SNAPSHOT.png")]
    public void OpenAndSave_PreserveAnUnclaimedLegacySnapshot(bool keepSecondReference, bool leaveBrokenReference,
        string? movePrimaryCameraToEnd, string snapshotName = "snapshot.png", string? competingName = null)
    {
        var topic = Topic(true, false, false, false, true);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            string markupName = $"{topic.TopicGuid:D}/markup.bcf";
            var entry = zip.GetEntry(markupName)!;
            XDocument markup;
            using (var member = entry.Open()) markup = XDocument.Load(member);
            var references = markup.Root!.Elements("Viewpoints").ToArray();
            if (leaveBrokenReference) references[0].Element("Snapshot")!.Value = "missing.png";
            else references[0].Element("Snapshot")!.Remove();
            if (!keepSecondReference) references[1].Element("Snapshot")!.Remove();
            if (snapshotName != "snapshot.png")
            {
                zip.GetEntry($"{topic.TopicGuid:D}/snapshot.png")!.Delete();
                using var replacement = zip.CreateEntry($"{topic.TopicGuid:D}/{snapshotName}").Open();
                replacement.Write(topic.Viewpoints[0].SnapshotData!);
            }
            if (competingName is not null)
            {
                using var competing = zip.CreateEntry($"{topic.TopicGuid:D}/{competingName}").Open();
                competing.Write(topic.Viewpoints[1].SnapshotData!);
            }
            if (movePrimaryCameraToEnd is not null)
            {
                string cameraName = $"{topic.TopicGuid:D}/viewpoint.bcfv";
                var camera = zip.GetEntry(cameraName)!;
                XDocument cameraXml;
                using (var member = camera.Open()) cameraXml = XDocument.Load(member);
                camera.Delete();
                references[0].Element("Viewpoint")!.Value = movePrimaryCameraToEnd;
                using var replacement = zip.CreateEntry($"{topic.TopicGuid:D}/{movePrimaryCameraToEnd}").Open();
                cameraXml.Save(replacement);
            }
            entry.Delete();
            using var updated = zip.CreateEntry(markupName).Open();
            markup.Save(updated);
        }
        stream.Position = 0;

        if (movePrimaryCameraToEnd is not null || snapshotName != "snapshot.png" || competingName is not null)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (movePrimaryCameraToEnd is not null)
                Assert.Equal(movePrimaryCameraToEnd, zip.Entries.Last(e => e.Name.EndsWith(".bcfv", StringComparison.Ordinal)).Name);
            Assert.Empty(Validate(zip));
        }
        stream.Position = 0;

        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        if ((keepSecondReference && leaveBrokenReference) || (snapshotName != "snapshot.png" && competingName is not null))
            topic.Viewpoints[0].SnapshotData = null;
        if (!keepSecondReference) topic.Viewpoints[1].SnapshotData = null;
        foreach (var expected in topic.Viewpoints)
            Assert.Equal(expected.SnapshotData, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid).SnapshotData);

        using var saved = new MemoryStream();
        reopened.Save(saved);
        AssertSnapshotLinks(saved, loaded);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void OpenAndSave_KeepReadableTopicWhenALinkedSnapshotIsCorrupt(bool corruptSnapshot, bool linkOnlyToPrimary, bool truncate = false)
    {
        var topic = Topic(true, false, false, true, true);
        var first = topic.Viewpoints[0];
        var second = topic.Viewpoints[1];
        if (truncate) second.SnapshotData = LargeImage();
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        string linkedImage = $"snapshot_{second.ViewpointGuid:D}.png";
        if (linkOnlyToPrimary)
        {
            // Explicitly link the primary camera to the other image, leaving snapshot.png unclaimed.
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true);
            string markupName = $"{topic.TopicGuid:D}/markup.bcf";
            var entry = zip.GetEntry(markupName)!;
            XDocument markup;
            using (var member = entry.Open()) markup = XDocument.Load(member);
            var references = markup.Root!.Elements("Viewpoints").ToArray();
            references[0].Element("Snapshot")!.Value = linkedImage;
            references[1].Element("Snapshot")!.Remove();
            entry.Delete();
            using var updated = zip.CreateEntry(markupName).Open();
            markup.Save(updated);
        }
        if (corruptSnapshot) DamageMember(stream, $"{topic.TopicGuid:D}/{linkedImage}", truncate);
        stream.Position = 0;
        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        Assert.Equal(topic.TopicGuid, loaded.TopicGuid);
        Assert.Equal(topic.Comments.Select(c => c.Comment), loaded.Comments.Select(c => c.Comment));
        Assert.Equal(2, loaded.Viewpoints.Count);
        var firstRead = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == first.ViewpointGuid);
        Assert.Equal(linkOnlyToPrimary && !corruptSnapshot ? second.SnapshotData : first.SnapshotData, firstRead.SnapshotData);
        Assert.Equal(linkOnlyToPrimary && !corruptSnapshot ? linkedImage : "snapshot.png", firstRead.SnapshotFileName);
        var secondRead = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == second.ViewpointGuid);
        Assert.Equal(second.CameraPosition, secondRead.CameraPosition);
        Assert.Equal(corruptSnapshot || linkOnlyToPrimary ? null : second.SnapshotData, secondRead.SnapshotData);
        if (corruptSnapshot || linkOnlyToPrimary) Assert.Null(secondRead.SnapshotFileName);
        using var saved = new MemoryStream();
        reopened.Save(saved);
        AssertSnapshotLinks(saved, loaded);
    }

    [Fact]
    public void OpenAndSave_KeepAnUnclaimedSnapshotWhenOnlyThePrimaryLinkIsCorrupt()
    {
        var topic = Topic(true, false, false, true, true);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            EditMember(zip, $"{topic.TopicGuid:D}/markup.bcf",
                markup => markup.Root!.Elements("Viewpoints").First().Element("Snapshot")!.Value = "primary.png");
            using var image = zip.CreateEntry($"{topic.TopicGuid:D}/primary.png").Open();
            image.Write(LargeImage());
        }
        DamageMember(stream, $"{topic.TopicGuid:D}/primary.png", truncate: true);
        stream.Position = 0;

        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        foreach (var expected in topic.Viewpoints)
            Assert.Equal(expected.SnapshotData, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid).SnapshotData);
        using var saved = new MemoryStream();
        reopened.Save(saved);
        AssertSnapshotLinks(saved, topic);
    }

    // BCF 2.0 declares no Guid on a viewpoint file, and some 2.1 files leave it out; the markup reference gives it
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenAndSave_MatchViewpointFilesWithoutAGuidByTheirMarkupReference(bool guidOfFirstIsTaken)
    {
        var topic = Topic(true, false, false, true, true);
        var first = topic.Viewpoints[0];
        var second = topic.Viewpoints[1];
        second.CameraPosition = new IfcVector3(20, 6, 4);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (string member in zip.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".bcfv", StringComparison.Ordinal)).ToArray())
                EditMember(zip, member, view => view.Root!.SetAttributeValue("Guid",
                    guidOfFirstIsTaken && !member.EndsWith("/viewpoint.bcfv", StringComparison.Ordinal) ? first.ViewpointGuid : null));
        }
        stream.Position = 0;

        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        using var saved = new MemoryStream();
        reopened.Save(saved);
        if (guidOfFirstIsTaken)
        {
            Assert.Equal(second.CameraPosition, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == first.ViewpointGuid).CameraPosition);
            return;
        }
        saved.Position = 0;
        foreach (var topicRead in new[] { loaded, Assert.Single(BcfArchive.Open(saved).Topics) })
        {
            Assert.Equal(2, topicRead.Viewpoints.Count);
            foreach (var expected in topic.Viewpoints)
            {
                var actual = Assert.Single(topicRead.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid);
                Assert.Equal(expected.CameraPosition, actual.CameraPosition);
                Assert.Equal(expected.SnapshotData, actual.SnapshotData);
            }
        }
    }

    // BCF 2.0 leaves the Guid out of the viewpoint file, so case-differing member names must match their exact reference
    [Fact]
    public void OpenAndSave_MatchCaseDifferingViewpointFilesWithoutAGuidByTheirExactReference()
    {
        var topic = Topic(true, false, false, true, true);
        var first = topic.Viewpoints[0];
        var second = topic.Viewpoints[1];
        second.CameraPosition = new IfcVector3(20, 6, 4);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        string folder = topic.TopicGuid.ToString("D");
        string firstMember = $"{folder}/viewpoint.bcfv";
        string secondMember = $"{folder}/Viewpoint.bcfv";
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            string secondOld = $"{folder}/viewpoint_{second.ViewpointGuid:D}.bcfv";
            XDocument secondXml;
            using (var member = zip.GetEntry(secondOld)!.Open()) secondXml = XDocument.Load(member);
            secondXml.Root!.SetAttributeValue("Guid", null);
            zip.GetEntry(secondOld)!.Delete();
            using (var renamed = zip.CreateEntry(secondMember).Open()) secondXml.Save(renamed);
            EditMember(zip, firstMember, view => view.Root!.SetAttributeValue("Guid", null));
            EditMember(zip, $"{folder}/markup.bcf", markup => markup.Root!.Elements("Viewpoints")
                .Single(v => v.Attribute("Guid")!.Value == second.ViewpointGuid.ToString("D"))
                .Element("Viewpoint")!.Value = "Viewpoint.bcfv");
        }
        stream.Position = 0;

        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        using var saved = new MemoryStream();
        reopened.Save(saved);
        saved.Position = 0;
        foreach (var topicRead in new[] { loaded, Assert.Single(BcfArchive.Open(saved).Topics) })
        {
            Assert.Equal(2, topicRead.Viewpoints.Count);
            foreach (var expected in topic.Viewpoints)
            {
                var actual = Assert.Single(topicRead.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid);
                Assert.Equal(expected.CameraPosition, actual.CameraPosition);
                Assert.Equal(expected.SnapshotData, actual.SnapshotData);
            }
        }
    }

    [Fact]
    public void OpenAndSave_MatchAViewpointFileByAUniqueCaseInsensitiveReference()
    {
        var topic = Topic(true, false, false, true, false);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        string folder = topic.TopicGuid.ToString("D");
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (string member in zip.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".bcfv", StringComparison.Ordinal)).ToArray())
                EditMember(zip, member, view => view.Root!.SetAttributeValue("Guid", null));
            EditMember(zip, $"{folder}/markup.bcf", markup =>
            {
                foreach (var reference in markup.Root!.Elements("Viewpoints"))
                    reference.Element("Viewpoint")!.Value = reference.Element("Viewpoint")!.Value.ToUpperInvariant();
            });
        }
        stream.Position = 0;

        var loaded = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal(2, loaded.Viewpoints.Count);
        foreach (var expected in topic.Viewpoints)
        {
            var actual = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid);
            Assert.Equal(expected.CameraPosition, actual.CameraPosition);
        }
    }

    // Neither file is named exactly, and ignoring case the name fits both of them: the references link neither
    [Fact]
    public void Open_IgnoresAViewpointReferenceThatTwoFilesMatchOnlyByCase()
    {
        var topic = Topic(true, false, false, true, true);
        var second = topic.Viewpoints[1];
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        string folder = topic.TopicGuid.ToString("D");
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            string secondOld = $"{folder}/viewpoint_{second.ViewpointGuid:D}.bcfv";
            XDocument secondXml;
            using (var member = zip.GetEntry(secondOld)!.Open()) secondXml = XDocument.Load(member);
            secondXml.Root!.SetAttributeValue("Guid", null);
            zip.GetEntry(secondOld)!.Delete();
            using (var renamed = zip.CreateEntry($"{folder}/Viewpoint.bcfv").Open()) secondXml.Save(renamed);
            EditMember(zip, $"{folder}/viewpoint.bcfv", view => view.Root!.SetAttributeValue("Guid", null));
            EditMember(zip, $"{folder}/markup.bcf", markup =>
            {
                foreach (var reference in markup.Root!.Elements("Viewpoints"))
                    reference.Element("Viewpoint")!.Value = "VIEWPOINT.BCFV";
            });
        }
        stream.Position = 0;

        var loaded = Assert.Single(BcfArchive.Open(stream).Topics);
        // The two files keep GUIDs of their own, and each reference stays a view of its snapshot alone
        Assert.Equal(4, loaded.Viewpoints.Count);
        foreach (var expected in topic.Viewpoints)
        {
            var actual = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid);
            Assert.Null(actual.CameraPosition);
            Assert.Equal(expected.SnapshotData, actual.SnapshotData);
        }
    }

    // Random bytes do not compress, so half of the member still decodes to a nonempty prefix
    private static byte[] LargeImage()
    {
        var image = new byte[12_000];
        new Random(1).NextBytes(image);
        return image;
    }

    private static void EditMember(ZipArchive zip, string name, Action<XDocument> edit)
    {
        var entry = zip.GetEntry(name)!;
        XDocument document;
        using (var member = entry.Open()) document = XDocument.Load(member);
        edit(document);
        entry.Delete();
        using var updated = zip.CreateEntry(name).Open();
        document.Save(updated);
    }

    private static void DamageMember(MemoryStream stream, string member, bool truncate)
    {
        var data = stream.GetBuffer().AsSpan(0, (int)stream.Length);
        var name = Encoding.UTF8.GetBytes(member);
        if (truncate)
        {
            // The member name last appears in the central directory. Halve the compressed size it gives.
            int entryOffset = data.LastIndexOf(name) - 46;
            Assert.True(data.Slice(entryOffset, 4).SequenceEqual("PK\u0001\u0002"u8));
            var size = data.Slice(entryOffset + 20, 4);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(size) / 2);
            return;
        }
        // The member name first appears in its local header. Break only the DEFLATE payload.
        int nameOffset = data.IndexOf(name);
        Assert.True(nameOffset >= 30);
        Assert.True(data.Slice(nameOffset - 30, 4).SequenceEqual("PK\u0003\u0004"u8));
        Assert.Equal(8, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[(nameOffset - 22)..]));
        int extraLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[(nameOffset - 2)..]);
        data[nameOffset + name.Length + extraLength] = 0x07; // Reserved DEFLATE block type.
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-60.0)]
    [InlineData(180.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Save_RejectsUnrepresentableFieldOfViewBeforeTouchingOutput(double fieldOfView)
    {
        var topic = Topic(true, false, false, true, false);
        topic.Viewpoints[1].FieldOfView = fieldOfView;
        AssertRejectedBeforeWriting(topic, "FieldOfView");
    }

    [Fact]
    public void Save_RejectsNonfiniteCameraCoordinatesBeforeTouchingOutput()
    {
        var topic = Topic(true, false, false, true, false);
        topic.Viewpoints[1].CameraDirection = new IfcVector3(0, double.NegativeInfinity, 0);
        AssertRejectedBeforeWriting(topic, "CameraDirection");
    }

    [Theory]
    [InlineData("selection", "2O2Fr$t4X7Zf8NOew3FLO")]
    [InlineData("hidden", "2O2Fr!t4X7Zf8NOew3FLOH")]
    [InlineData("visible", "")]
    public void Save_RejectsUnrepresentableComponentGuidBeforeTouchingOutput(string list, string id)
    {
        var topic = Topic(list != "visible", false, false, false, false);
        var view = topic.Viewpoints[1];
        var ids = list switch
        {
            "selection" => view.SelectedElementGuids,
            "hidden" => view.HiddenElementGuids,
            _ => view.VisibleElementGuids,
        };
        ids.Add(id);
        AssertRejectedBeforeWriting(topic, "IfcGuid");
    }

    [Theory]
    [InlineData(45)]
    [InlineData(60)]
    [InlineData(50.12345)]
    public void Write_PreservesRepresentableFieldOfView(double fieldOfView)
    {
        var topic = Topic(true, true, true, true, false);
        topic.Viewpoints[1].FieldOfView = fieldOfView;
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Empty(Validate(zip));
        stream.Position = 0;
        var loaded = Assert.Single(BcfArchive.Open(stream).Topics);
        Assert.Equal(fieldOfView, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == topic.Viewpoints[1].ViewpointGuid).FieldOfView);
    }

    // Other programs write angles outside the 45 to 60 degrees of the 2.1 schema, whose documentation tells to expect them
    [Theory]
    [InlineData(29.39495760413827)]
    [InlineData(60.058803523029333)]
    [InlineData(70)]
    [InlineData(179.9)]
    public void SaveOpenSave_KeepsAFieldOfViewOutsideTheSchemaLimit(double fieldOfView)
    {
        var topic = Topic(true, true, true, true, false);
        topic.Viewpoints[1].FieldOfView = fieldOfView;
        using var first = new MemoryStream();
        BcfZipExporter.Write(first, [topic]);
        first.Position = 0;
        using var second = new MemoryStream();
        BcfZipExporter.Write(second, BcfArchive.Open(first).Topics);
        second.Position = 0;
        using (var zip = new ZipArchive(second, ZipArchiveMode.Read, leaveOpen: true))
            Assert.All(Validate(zip), error => Assert.Contains("FieldOfView", error, StringComparison.Ordinal));
        second.Position = 0;
        var loaded = Assert.Single(BcfArchive.Open(second).Topics);
        Assert.Equal(fieldOfView, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == topic.Viewpoints[1].ViewpointGuid).FieldOfView);
    }

    // A coordinate that is finite is written to round-trip precision, so it reads back finite and the archive saves again
    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(-double.MaxValue)]
    [InlineData(1e307)]
    [InlineData(0.1234567891)]
    public void SaveOpenSave_KeepsAFiniteCameraCoordinate(double coordinate)
    {
        var topic = Topic(true, false, false, true, false);
        topic.Viewpoints[1].CameraPosition = new IfcVector3(coordinate, 5, 3);
        using var first = new MemoryStream();
        BcfZipExporter.Write(first, [topic]);
        first.Position = 0;
        var loaded = Assert.Single(BcfArchive.Open(first).Topics);
        var view = Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == topic.Viewpoints[1].ViewpointGuid);
        Assert.Equal(coordinate, view.CameraPosition!.Value.X);
        using var second = new MemoryStream();
        BcfZipExporter.Write(second, [loaded]);
        second.Position = 0;
        using var zip = new ZipArchive(second, ZipArchiveMode.Read);
        Assert.Empty(Validate(zip));
    }

    // Markup links viewpoints and snapshots by GUID, so a topic cannot hold two viewpoints with one GUID
    [Fact]
    public void Save_RejectsAViewpointGuidUsedTwiceInATopicBeforeTouchingOutput()
    {
        var topic = Topic(true, false, false, false, true);
        topic.Viewpoints[1].ViewpointGuid = topic.Viewpoints[0].ViewpointGuid;
        AssertRejectedBeforeWriting(topic, "used by more than one viewpoint");
    }

    // BCF 2.1 makes the viewpoint file optional: a reference with only a snapshot keeps its image and GUID
    [Fact]
    public void OpenAndSave_KeepASnapshotOnlyViewpoint()
    {
        var topic = Topic(true, false, false, false, true);
        using var stream = new MemoryStream();
        BcfZipExporter.Write(stream, [topic]);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            string folder = topic.TopicGuid.ToString("D");
            string markupName = $"{folder}/markup.bcf";
            var entry = zip.GetEntry(markupName)!;
            XDocument markup;
            using (var member = entry.Open()) markup = XDocument.Load(member);
            var reference = markup.Root!.Elements("Viewpoints").First(v => v.Attribute("Guid")!.Value == topic.Viewpoints[0].ViewpointGuid.ToString("D"));
            string viewpointFile = reference.Element("Viewpoint")!.Value;
            reference.Element("Viewpoint")!.Remove();
            zip.GetEntry($"{folder}/{viewpointFile}")!.Delete();
            entry.Delete();
            using var updated = zip.CreateEntry(markupName).Open();
            markup.Save(updated);
        }
        stream.Position = 0;

        var reopened = BcfArchive.Open(stream);
        var loaded = Assert.Single(reopened.Topics);
        foreach (var expected in topic.Viewpoints)
            Assert.Equal(expected.SnapshotData, Assert.Single(loaded.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid).SnapshotData);
        using var saved = new MemoryStream();
        reopened.Save(saved);
        saved.Position = 0;
        var again = Assert.Single(BcfArchive.Open(saved).Topics);
        foreach (var expected in topic.Viewpoints)
            Assert.Equal(expected.SnapshotData, Assert.Single(again.Viewpoints, v => v.ViewpointGuid == expected.ViewpointGuid).SnapshotData);
    }

    // A report keeps every issue; an element id that BCF cannot write is named in the topic, without a viewpoint
    [Fact]
    public void SaveBcf_KeepsReportTopicsWhoseElementIdCannotBeLinked()
    {
        var report = new IfcIO.Validation.Ids.IfcIdsValidationReport();
        report.Failures.Add(new IfcIO.Validation.Ids.IfcIdsFailure { SpecificationName = "Valid", ElementGuid = "2O2Fr$t4X7Zf8NOew3FLOH", Message = "Missing name" });
        report.Failures.Add(new IfcIO.Validation.Ids.IfcIdsFailure { SpecificationName = "Short", ElementGuid = "short", Message = "Missing name" });
        string path = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.bcfzip");
        try
        {
            report.SaveBcf(path);
            var topics = BcfZipExporter.Open(path);
            Assert.Equal(2, topics.Count);
            Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", Assert.Single(Assert.Single(topics, t => t.Title.Contains("Valid")).Viewpoints).SelectedElementGuids.Single());
            var shortTopic = Assert.Single(topics, t => t.Title.Contains("Short"));
            Assert.Empty(shortTopic.Viewpoints);
            Assert.Contains("short", shortTopic.Description, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("short", false)]
    [InlineData("4O2Fr$t4X7Zf8NOew3FLOH", false)]
    [InlineData("3O2Fr$t4X7Zf8NOew3FLOH", true)]
    public void ExportValidationBcf_LinksOnlyDecodableGlobalIds(string id, bool canLink)
    {
        var model = IfcModel.Create("Validation Model");
        var space = model.AddSpace("Invalid Room", grossFloorArea: 25.0, height: -2.0);
        space.GlobalId = id;
        string path = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.bcfzip");
        try
        {
            model.ExportValidationBcf(path);
            var topic = Assert.Single(BcfZipExporter.Open(path), t => t.Title.Contains("IFC_SPACE_HEIGHT"));
            Assert.Equal(canLink, Core.IfcGuid.Parse(id).HasValue);
            if (canLink)
                Assert.Equal(id, Assert.Single(Assert.Single(topic.Viewpoints).SelectedElementGuids));
            else
            {
                Assert.Empty(topic.Viewpoints);
                Assert.Contains($"'{id}'", topic.Description, StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertRejectedBeforeWriting(BcfTopic invalid, string field)
    {
        BcfTopic[] topics = [new BcfTopic("Valid first topic"), invalid];
        using var stream = new MemoryStream();
        var streamError = Assert.Throws<InvalidDataException>(() => BcfZipExporter.Write(stream, topics));
        Assert.Contains(field, streamError.Message);
        Assert.Equal(0, stream.Length);

        string path = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.bcfzip");
        byte[] sentinel = [1, 2, 3];
        try
        {
            var fileError = Assert.Throws<InvalidDataException>(() => BcfZipExporter.Save(path, topics));
            Assert.Contains(field, fileError.Message);
            Assert.False(File.Exists(path));
            File.WriteAllBytes(path, sentinel);
            Assert.Throws<InvalidDataException>(() => BcfZipExporter.Save(path, topics));
            Assert.Equal(sentinel, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertSnapshotLinks(Stream stream, BcfTopic topic)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        string folder = topic.TopicGuid.ToString("D");
        using var markup = zip.GetEntry($"{folder}/markup.bcf")!.Open();
        var references = XDocument.Load(markup).Root!.Elements("Viewpoints")
            .ToDictionary(v => Guid.Parse(v.Attribute("Guid")!.Value));
        bool firstImage = true;
        foreach (var view in topic.Viewpoints)
        {
            string? name = (string?)references[view.ViewpointGuid].Element("Snapshot");
            if (view.SnapshotData is not { Length: > 0 } expected)
            {
                Assert.Null(name);
                continue;
            }
            Assert.Equal(firstImage ? "snapshot.png" : $"snapshot_{view.ViewpointGuid:D}.png", name);
            firstImage = false;
            var entry = zip.GetEntry($"{folder}/{name}");
            Assert.NotNull(entry);
            using var payload = entry.Open();
            using var bytes = new MemoryStream();
            payload.CopyTo(bytes);
            Assert.Equal(expected, bytes.ToArray());
        }
    }

    // Run the second save after the first has written markup but before it writes any snapshot.
    private sealed class OnMemberWriteStream(string member, Action callback) : MemoryStream
    {
        private readonly byte[] _name = Encoding.UTF8.GetBytes(member);
        public bool Triggered { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Trigger(buffer.AsSpan(offset, count));
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Trigger(buffer);
            base.Write(buffer);
        }

        private void Trigger(ReadOnlySpan<byte> buffer)
        {
            if (Triggered || !buffer.SequenceEqual(_name)) return;
            Triggered = true;
            callback();
        }
    }
}
