using System.IO.Compression;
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
                viewpoint.SnapshotData = [0x89, 0x50, 0x4E, 0x47];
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
        Assert.Equal("snapshot.png", topic.Viewpoints[0].SnapshotFileName);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], read.Viewpoints[0].SnapshotData);
        Assert.Equal(2, read.Comments.Count);
    }
}
