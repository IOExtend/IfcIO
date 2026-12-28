using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using IfcIO.Geometry;

namespace IfcIO.Bcf;

/// <summary>
/// Reads and writes buildingSMART BIM Collaboration Format (BCF 2.1) zip archives (.bcfzip).
/// </summary>
public static class BcfZipExporter
{
    private static readonly XmlWriterSettings XmlSettings = new()
    {
        Indent = true,
        Encoding = new UTF8Encoding(false),
        OmitXmlDeclaration = false,
    };

    /// <summary>
    /// Writes a collection of BCF topics as a BCF 2.1 (.bcfzip) file to disk.
    /// </summary>
    /// <exception cref="InvalidDataException">A viewpoint contains a camera or component ID that cannot be exported.</exception>
    public static void Save(string path, IEnumerable<BcfTopic> topics, string? projectName = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(topics);

        var topicList = topics.ToList();
        ValidateViewpoints(topicList);

        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var fs = File.Create(path);
        WriteArchive(fs, topicList, projectName);
    }

    /// <summary>
    /// Writes a collection of BCF topics into a stream as a BCF 2.1 (.bcfzip) zip archive.
    /// </summary>
    /// <exception cref="InvalidDataException">A viewpoint contains a camera or component ID that cannot be exported.</exception>
    public static void Write(Stream stream, IEnumerable<BcfTopic> topics, string? projectName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(topics);

        var topicList = topics.ToList();
        ValidateViewpoints(topicList);
        WriteArchive(stream, topicList, projectName);
    }

    private static void ValidateViewpoints(List<BcfTopic> topics)
    {
        foreach (var topic in topics)
        {
            // Markup links each viewpoint and its snapshot by GUID, so two viewpoints of a topic cannot share one
            var guids = new HashSet<Guid>();
            foreach (var vp in topic.Viewpoints)
            {
                if (!guids.Add(vp.ViewpointGuid))
                    throw new InvalidDataException($"BCF 2.1 topic {topic.TopicGuid:D}: viewpoint GUID {vp.ViewpointGuid:D} is used by more than one viewpoint.");
                if (vp.CameraPosition is { } position)
                {
                    // The BCF 2.1 schema still names 45 to 60 degrees, but says that the limit goes and that programs
                    // should expect other values. BCF 3.0 allows every angle that a perspective view can have.
                    if (vp.FieldOfView is { } angle && !(angle > 0 && angle < 180))
                        throw new InvalidDataException($"BCF 2.1 viewpoint {vp.ViewpointGuid:D}: FieldOfView must be greater than 0 and less than 180 degrees.");
                    ValidateCameraVector(position, "CameraViewPoint", vp.ViewpointGuid);
                    if (vp.CameraDirection is { } direction)
                        ValidateCameraVector(direction, "CameraDirection", vp.ViewpointGuid);
                    if (vp.CameraUpVector is { } up)
                        ValidateCameraVector(up, "CameraUpVector", vp.ViewpointGuid);
                }

                ValidateComponentIds(vp.SelectedElementGuids, "selection", vp.ViewpointGuid);
                ValidateComponentIds(vp.DefaultVisibility ? vp.HiddenElementGuids : vp.VisibleElementGuids,
                    "visibility exceptions", vp.ViewpointGuid);
            }
        }
    }

    private static void ValidateCameraVector(IfcVector3 vector, string field, Guid viewpointGuid)
    {
        if (!IsFinite(vector))
            throw new InvalidDataException($"BCF 2.1 viewpoint {viewpointGuid:D}: {field} must contain finite coordinates.");
    }

    private static bool IsFinite(IfcVector3 vector) =>
        double.IsFinite(vector.X) && double.IsFinite(vector.Y) && double.IsFinite(vector.Z);

    internal static BcfViewpoint CreateReportViewpoint(IfcVector3 target, IfcVector3 offset)
    {
        var viewpoint = new BcfViewpoint();
        var eye = target + offset;
        // An unframeable result still has a viewpoint for its component selection.
        if (!IsFinite(eye)) return viewpoint;
        var direction = (target - eye).Normalized();
        if (!IsFinite(direction) || direction == IfcVector3.Zero) return viewpoint;
        viewpoint.CameraPosition = eye;
        viewpoint.CameraDirection = direction;
        // Rounding can erase both horizontal eye offsets, leaving a vertical direction.
        viewpoint.CameraUpVector = direction.X == 0 && direction.Y == 0 ? IfcVector3.UnitY : IfcVector3.UnitZ;
        viewpoint.FieldOfView = 60;
        return viewpoint;
    }

    // An IfcGuid as BCF 2.1 writes a component's IfcGuid: 22 characters of the IFC base-64 alphabet
    internal static bool IsBcfComponentId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) =>
        id is { Length: 22 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$');

    // The BCF schema only checks the spelling. A generated link must fit in a 128-bit IFC GlobalId.
    internal static bool CanLinkGlobalId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) =>
        IsBcfComponentId(id) && id[0] is >= '0' and <= '3';

    private static void ValidateComponentIds(List<string> ids, string field, Guid viewpointGuid)
    {
        foreach (var id in ids)
        {
            if (!IsBcfComponentId(id))
                throw new InvalidDataException($"BCF 2.1 viewpoint {viewpointGuid:D}: each IfcGuid in {field} must be 22 characters from 0-9, A-Z, a-z, _ or $.");
        }
    }

    private readonly record struct ViewpointMembers(BcfViewpoint Viewpoint, string ViewpointName,
        string? SnapshotName, byte[]? SnapshotData);

    private static void WriteTopicMarkup(XmlWriter xml, BcfTopic topic, string projectName, ViewpointMembers[] viewpoints)
    {
        WriteMarkupXml(xml, topic, projectName);
        // Viewpoints follow the comments in Markup, outside Topic.
        foreach (var members in viewpoints)
        {
            xml.WriteStartElement("Viewpoints");
            xml.WriteAttributeString("Guid", members.Viewpoint.ViewpointGuid.ToString("D"));
            xml.WriteElementString("Viewpoint", members.ViewpointName);
            if (members.SnapshotName is { } name)
            {
                xml.WriteElementString("Snapshot", name);
            }
            xml.WriteEndElement();
        }

        xml.WriteEndElement(); // Markup
        xml.WriteEndDocument();
    }

    private static void WriteArchive(Stream stream, List<BcfTopic> topicList, string? projectName)
    {
        projectName = string.IsNullOrWhiteSpace(projectName) ? "IfcIO Coordination" : projectName;

        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        // 1. Root bcf.version
        var versionEntry = archive.CreateEntry("bcf.version", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(versionEntry.Open(), new UTF8Encoding(false)))
        {
            writer.WriteLine("""<?xml version="1.0" encoding="UTF-8"?>""");
            // BCF 2.1 gives DetailedVersion as an element, not an attribute
            writer.WriteLine("""<Version VersionId="2.1"><DetailedVersion>2.1</DetailedVersion></Version>""");
        }

        // 2. Per-topic folders
        foreach (var topic in topicList)
        {
            string topicFolder = topic.TopicGuid.ToString("D");

            // Keep member names and payload references local to this export.
            var viewpoints = new ViewpointMembers[topic.Viewpoints.Count];
            bool hasSnapshot = false;
            for (int vIdx = 0; vIdx < topic.Viewpoints.Count; vIdx++)
            {
                var vp = topic.Viewpoints[vIdx];
                string viewpointName = vIdx == 0 ? "viewpoint.bcfv" : $"viewpoint_{vp.ViewpointGuid:D}.bcfv";
                var snapshot = vp.SnapshotData;
                string? snapshotName = null;
                if (snapshot is { Length: > 0 })
                {
                    snapshotName = hasSnapshot ? $"snapshot_{vp.ViewpointGuid:D}.png" : "snapshot.png";
                    hasSnapshot = true;
                }
                viewpoints[vIdx] = new(vp, viewpointName, snapshotName, snapshot);
            }

            // Write markup.bcf
            var markupEntry = archive.CreateEntry($"{topicFolder}/markup.bcf", CompressionLevel.Optimal);
            using (var s = markupEntry.Open())
            using (var xml = XmlWriter.Create(s, XmlSettings))
            {
                WriteTopicMarkup(xml, topic, projectName, viewpoints);
            }

            // Write viewpoint files
            foreach (var members in viewpoints)
            {
                var vpEntry = archive.CreateEntry($"{topicFolder}/{members.ViewpointName}", CompressionLevel.Optimal);
                using (var s = vpEntry.Open())
                using (var xml = XmlWriter.Create(s, XmlSettings))
                {
                    WriteViewpointXml(xml, members.Viewpoint);
                }

                // Write snapshot if provided
                if (members.SnapshotName is { } name && members.SnapshotData is { } data)
                {
                    var snapEntry = archive.CreateEntry($"{topicFolder}/{name}", CompressionLevel.Optimal);
                    using var snapStream = snapEntry.Open();
                    snapStream.Write(data);
                }
            }
        }
    }

    /// <summary>
    /// Reads BCF topics from a BCF 2.1 (.bcfzip) file on disk.
    /// </summary>
    public static List<BcfTopic> Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var fs = File.OpenRead(path);
        return Read(fs);
    }

    /// <summary>
    /// Reads BCF topics from a BCF 2.1 (.bcfzip) zip archive stream.
    /// </summary>
    public static List<BcfTopic> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var result = new List<BcfTopic>();

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        RejectUnsupportedVersion(archive);

        // Group entries by topic folder
        var topicFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            int slash = entry.FullName.IndexOf('/');
            if (slash > 0)
            {
                topicFolders.Add(entry.FullName[..slash]);
            }
        }

        foreach (var folder in topicFolders)
        {
            var markupEntry = archive.GetEntry($"{folder}/markup.bcf");
            if (markupEntry is null) continue;

            using var s = markupEntry.Open();
            // Whitespace-only text is kept for the dates, so that a value split by comments is checked as written;
            // ChildValue leaves it out of every other field, as loading without the option did.
            var doc = XDocument.Load(s, LoadOptions.PreserveWhitespace);
            var topicElem = doc.FindDescendants("Topic").FirstOrDefault();
            if (topicElem is null) continue;

            string guidStr = (string?)topicElem.Attribute("Guid") ?? folder;
            _ = Guid.TryParse(guidStr, out var topicGuid);

            var topic = new BcfTopic
            {
                TopicGuid = topicGuid != Guid.Empty ? topicGuid : Guid.NewGuid(),
                TopicType = (string?)topicElem.Attribute("TopicType") ?? "Issue",
                TopicStatus = (string?)topicElem.Attribute("TopicStatus") ?? "Open",
                Title = topicElem.ChildValue("Title") ?? "Untitled Topic",
                Priority = topicElem.ChildValue("Priority") ?? "Normal",
                Description = topicElem.ChildValue("Description"),
                CreationAuthor = topicElem.ChildValue("CreationAuthor") ?? "IfcIO",
                AssignedTo = topicElem.ChildValue("AssignedTo"),
            };

            if (TryParseBcfDate(topicElem.ChildDateText("CreationDate"), out var cDate))
            {
                topic.CreationDate = cDate;
            }
            if (TryParseBcfDate(topicElem.ChildDateText("DueDate"), out var dueDate, exactFraction: true))
            {
                topic.DueDate = dueDate;
            }

            // Comments
            var comments = doc.Root?.Elements().Where(e => e.Name.LocalName.Equals("Comment", StringComparison.OrdinalIgnoreCase)) ?? [];
            foreach (var cElem in comments)
            {
                string cGuidStr = (string?)cElem.Attribute("Guid") ?? Guid.NewGuid().ToString();
                _ = Guid.TryParse(cGuidStr, out var cGuid);

                var comment = new BcfComment
                {
                    CommentGuid = cGuid,
                    Author = cElem.ChildValue("Author") ?? string.Empty,
                    Comment = cElem.ChildValue("Comment") ?? string.Empty,
                };
                if (TryParseBcfDate(cElem.ChildDateText("Date"), out var dt))
                {
                    comment.Date = dt;
                }
                topic.Comments.Add(comment);
            }

            // Viewpoint files
            var viewpointMembers = new Dictionary<string, BcfViewpoint>(StringComparer.Ordinal);
            var withoutGuid = new HashSet<BcfViewpoint>();
            string compatibilitySnapshotName = $"{folder}/snapshot.png";
            var compatibilitySnapshot = archive.GetEntry(compatibilitySnapshotName);
            ZipArchiveEntry? caseInsensitiveSnapshot = null;
            bool ambiguousSnapshot = false;
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.StartsWith($"{folder}/", StringComparison.OrdinalIgnoreCase) &&
                    entry.FullName.EndsWith(".bcfv", StringComparison.OrdinalIgnoreCase))
                {
                    using var vpStream = entry.Open();
                    var vpDoc = XDocument.Load(vpStream);
                    var vp = ParseViewpointXml(vpDoc);
                    if (vp is not null)
                    {
                        topic.Viewpoints.Add(vp);
                        viewpointMembers.TryAdd(entry.FullName, vp);
                        if (!Guid.TryParse((string?)vpDoc.Root!.Attribute("Guid"), out _)) withoutGuid.Add(vp);
                    }
                }
                else if (compatibilitySnapshot is null && !ambiguousSnapshot &&
                    entry.FullName.Equals(compatibilitySnapshotName, StringComparison.OrdinalIgnoreCase))
                {
                    ambiguousSnapshot = caseInsensitiveSnapshot is not null;
                    caseInsensitiveSnapshot = ambiguousSnapshot ? null : entry;
                }
            }

            ReadSnapshots(archive, folder, doc.Root!, topic.Viewpoints, viewpointMembers, withoutGuid,
                compatibilitySnapshot ?? caseInsensitiveSnapshot);

            result.Add(topic);
        }

        return result;
    }

    /// <summary>The <c>VersionId</c> values of <c>bcf.version</c> whose markup this reader reads.</summary>
    private static readonly string[] SupportedVersions = ["2.0", "2.1"];

    // A real bcf.version holds a few hundred characters; the limits keep a large one from being read into memory: the
    // member's bytes, and the characters of expanded DTD entities. DTDs are parsed as they are in markup.
    private const int VersionMemberLimit = 64 * 1024;

    private static readonly XmlReaderSettings VersionXmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Parse,
        MaxCharactersFromEntities = VersionMemberLimit,
    };

    // BCF 3.0 keeps the comments under the topic and moves the project and extension data to files of their own, so
    // reading it as 2.1 dropped them without a word. An archive without bcf.version, or with one that does not declare a
    // version (no unqualified Version root element, or a member that cannot be read or decoded or is over the limit), is
    // read as 2.1 as before. 2.0 markup is read as far as it matches 2.1. A member over the limit after it has named an
    // unsupported version still names it.
    private static void RejectUnsupportedVersion(ZipArchive archive)
    {
        var entry = archive.GetEntry("bcf.version");
        if (entry is null) return;

        string? versionId = null;
        try
        {
            using var s = new VersionMemberStream(entry.Open());
            using var xml = XmlReader.Create(s, VersionXmlSettings);
            if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != "Version" || xml.NamespaceURI.Length != 0) return;
            versionId = xml.GetAttribute("VersionId")?.Trim();
            while (xml.Read()) { } // a member that turns out to be malformed declares nothing
        }
        catch (VersionMemberTooLargeException) when (IsUnsupported(versionId))
        {
            throw Unsupported(versionId!);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or VersionMemberTooLargeException)
        {
            // The reader never needed this member before: a damaged or unreadable one, a compression method that cannot
            // be read, or one over the limit before it names a version leaves the archive to be read as 2.1, and the
            // topics still report their own errors
            return;
        }

        if (IsUnsupported(versionId)) throw Unsupported(versionId!);
    }

    private static bool IsUnsupported(string? versionId) =>
        !string.IsNullOrEmpty(versionId) && !SupportedVersions.Contains(versionId, StringComparer.Ordinal);

    // The identifier as the message shows it: at most 16 characters, with control characters escaped so that the message
    // stays on one line; the comparison uses the identifier as written
    private static NotSupportedException Unsupported(string versionId)
    {
        var shown = new StringBuilder();
        foreach (char c in versionId.Length > 16 ? versionId[..16] : versionId)
        {
            if (char.IsControl(c)) shown.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else shown.Append(c);
        }
        if (versionId.Length > 16) shown.Append("...");
        return new NotSupportedException($"BCF version '{shown}' is not supported; IfcIO reads BCF 2.1 archives, and 2.0 ones as far as they match 2.1.");
    }

    private sealed class VersionMemberTooLargeException : Exception
    {
    }

    // Reads up to the limit and then probes for one more byte, which no real bcf.version reaches; the bytes within the
    // limit are always returned to the reader, even when they are read in the same call as the byte that goes past it
    private sealed class VersionMemberStream(Stream inner) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_read < VersionMemberLimit)
            {
                int n = inner.Read(buffer[..(int)Math.Min(buffer.Length, VersionMemberLimit - _read)]);
                _read += n;
                return n;
            }

            // At the limit: any further byte makes the member too large
            if (buffer.IsEmpty) return 0;
            Span<byte> probe = stackalloc byte[1];
            if (inner.Read(probe) > 0) throw new VersionMemberTooLargeException();
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static void WriteMarkupXml(XmlWriter xml, BcfTopic topic, string projectName)
    {
        xml.WriteStartDocument();
        // The BCF 2.1 schemas declare their elements in no namespace
        xml.WriteStartElement("Markup");
        xml.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");

        xml.WriteStartElement("Header");
        xml.WriteStartElement("File");
        xml.WriteElementString("Filename", projectName);
        xml.WriteElementString("Date", BcfDate(topic.CreationDate));
        xml.WriteEndElement(); // File
        xml.WriteEndElement(); // Header

        xml.WriteStartElement("Topic");
        xml.WriteAttributeString("Guid", topic.TopicGuid.ToString("D"));
        xml.WriteAttributeString("TopicType", topic.TopicType);
        xml.WriteAttributeString("TopicStatus", topic.TopicStatus);

        xml.WriteElementString("Title", topic.Title);
        if (!string.IsNullOrEmpty(topic.Priority)) xml.WriteElementString("Priority", topic.Priority);
        // BCF 2.1 Topic order: ... CreationDate, CreationAuthor, ModifiedDate, ModifiedAuthor, DueDate, AssignedTo,
        // Stage, Description, ...
        xml.WriteElementString("CreationDate", BcfDate(topic.CreationDate));
        xml.WriteElementString("CreationAuthor", topic.CreationAuthor);
        if (topic.DueDate.HasValue) xml.WriteElementString("DueDate", BcfDate(topic.DueDate.Value));
        if (!string.IsNullOrEmpty(topic.AssignedTo)) xml.WriteElementString("AssignedTo", topic.AssignedTo);
        if (!string.IsNullOrEmpty(topic.Description)) xml.WriteElementString("Description", topic.Description);

        xml.WriteEndElement(); // Topic

        if (topic.Comments.Count > 0)
        {
            foreach (var comment in topic.Comments)
            {
                xml.WriteStartElement("Comment");
                xml.WriteAttributeString("Guid", comment.CommentGuid.ToString("D"));
                xml.WriteElementString("Date", BcfDate(comment.Date));
                xml.WriteElementString("Author", comment.Author);
                xml.WriteElementString("Comment", comment.Comment);
                if (comment.ViewpointGuid.HasValue)
                {
                    xml.WriteStartElement("Viewpoint");
                    xml.WriteAttributeString("Guid", comment.ViewpointGuid.Value.ToString("D"));
                    xml.WriteEndElement();
                }
                xml.WriteEndElement(); // Comment
            }
        }

        // Leave Markup open for the caller to append the viewpoint references.
    }

    private static void ReadSnapshots(ZipArchive archive, string folder, XElement markup, List<BcfViewpoint> viewpoints,
        Dictionary<string, BcfViewpoint> viewpointMembers, HashSet<BcfViewpoint> withoutGuid, ZipArchiveEntry? fallback)
    {
        var references = markup.Elements().Where(e => e.Name.LocalName.Equals("Viewpoints", StringComparison.OrdinalIgnoreCase));
        var parsed = viewpoints.Select(v => v.ViewpointGuid).ToHashSet();
        // A second index, built once, so that a name without an exact match does not scan every member. Names that
        // differ only by case map to null there: such a name identifies no single member.
        var membersIgnoringCase = new Dictionary<string, BcfViewpoint?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (memberName, viewpoint) in viewpointMembers)
        {
            if (!membersIgnoringCase.TryAdd(memberName, viewpoint)) membersIgnoringCase[memberName] = null;
        }

        // Exact member names first, then the case-insensitive index
        BcfViewpoint? Member(string file) =>
            viewpointMembers.GetValueOrDefault($"{folder}/{file}") ?? membersIgnoringCase.GetValueOrDefault($"{folder}/{file}");

        // A reference to a snapshot alone names no viewpoint file
        BcfViewpoint? ReferencedMember(XElement reference) =>
            reference.ChildValue("Viewpoint") is { Length: > 0 } file ? Member(file) : null;

        // BCF 2.0 declares no Guid on a viewpoint file, and some 2.1 files leave it out: the reference to the file gives it
        if (withoutGuid.Count > 0)
        {
            foreach (var reference in references)
            {
                if (ReferencedMember(reference) is { } named &&
                    withoutGuid.Contains(named) &&
                    Guid.TryParse((string?)reference.Attribute("Guid"), out var guid) &&
                    !parsed.Contains(guid))
                {
                    named.ViewpointGuid = guid;
                    withoutGuid.Remove(named);
                    parsed.Add(guid);
                }
            }
        }
        var legacyViewpoint = Member("viewpoint.bcfv")
            ?? references.Select(ReferencedMember).FirstOrDefault(viewpoint => viewpoint is not null)
            ?? (viewpoints.Count == 1 ? viewpoints[0] : null);
        bool legacyViewpointHasSnapshotReference = false;
        var snapshots = new Dictionary<Guid, ZipArchiveEntry>();
        foreach (var reference in references)
        {
            if (!Guid.TryParse((string?)reference.Attribute("Guid"), out var guid) ||
                reference.ChildValue("Snapshot") is not { Length: > 0 } name)
            {
                continue;
            }
            if (guid == legacyViewpoint?.ViewpointGuid) legacyViewpointHasSnapshotReference = true;
            if (name.AsSpan().IndexOfAny('/', '\\') >= 0) continue;
            if (archive.GetEntry($"{folder}/{name}") is { Length: > 0 } entry && snapshots.TryAdd(guid, entry) && !parsed.Contains(guid))
            {
                // BCF 2.1 makes the viewpoint file optional: a reference with a snapshot alone is a viewpoint too
                viewpoints.Add(new BcfViewpoint { ViewpointGuid = guid });
                parsed.Add(guid);
            }
        }

        bool readLinkedSnapshot = false;
        foreach (var viewpoint in viewpoints.Where(v => snapshots.ContainsKey(v.ViewpointGuid)))
        {
            if (ReadSnapshot(viewpoint, snapshots[viewpoint.ViewpointGuid]))
                readLinkedSnapshot = true;
            else if (viewpoint == legacyViewpoint)
                legacyViewpointHasSnapshotReference = false; // Its own image is there but damaged, so the fallback may replace it
        }
        if (legacyViewpoint is null) return;

        // An unclaimed topic snapshot belongs to the compatibility viewpoint unless it declares its own image.
        // When no links resolve, retain the older fallback for archives with missing or broken references.
        if (!readLinkedSnapshot)
        {
            string snapshotPrefix = $"{folder}/snapshot";
            string compatibilityName = $"{snapshotPrefix}.png";
            fallback ??= archive.Entries.FirstOrDefault(e =>
                e.FullName.StartsWith(snapshotPrefix, StringComparison.OrdinalIgnoreCase) &&
                e.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                !e.FullName.Equals(compatibilityName, StringComparison.OrdinalIgnoreCase));
        }
        else if (legacyViewpointHasSnapshotReference || (fallback is not null && snapshots.ContainsValue(fallback)))
        {
            return;
        }
        if (fallback is not null) ReadSnapshot(legacyViewpoint, fallback);
    }

    private static bool ReadSnapshot(BcfViewpoint viewpoint, ZipArchiveEntry entry)
    {
        using var bytes = new MemoryStream();
        try
        {
            using var stream = entry.Open();
            stream.CopyTo(bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // A broken optional image must not discard the topic or any other viewpoint data.
            return false;
        }
        // A truncated member can end early without an exception
        if (bytes.Length == 0 || bytes.Length != entry.Length) return false;
        viewpoint.SnapshotData = bytes.ToArray();
        viewpoint.SnapshotFileName = Path.GetFileName(entry.FullName);
        return true;
    }

    private static void WriteViewpointXml(XmlWriter xml, BcfViewpoint vp)
    {
        xml.WriteStartDocument();
        xml.WriteStartElement("VisualizationInfo");
        xml.WriteAttributeString("Guid", vp.ViewpointGuid.ToString("D"));

        // BCF 2.1 order: Components before the camera; in Components, Selection before the required Visibility
        if (vp.SelectedElementGuids.Count > 0 || vp.HiddenElementGuids.Count > 0 || vp.VisibleElementGuids.Count > 0 || !vp.DefaultVisibility)
        {
            xml.WriteStartElement("Components");
            if (vp.SelectedElementGuids.Count > 0)
            {
                xml.WriteStartElement("Selection");
                foreach (var guid in vp.SelectedElementGuids)
                {
                    xml.WriteStartElement("Component");
                    xml.WriteAttributeString("IfcGuid", guid);
                    xml.WriteEndElement();
                }
                xml.WriteEndElement(); // Selection
            }

            xml.WriteStartElement("Visibility");
            xml.WriteAttributeString("DefaultVisibility", vp.DefaultVisibility ? "true" : "false");
            var exceptions = vp.DefaultVisibility ? vp.HiddenElementGuids : vp.VisibleElementGuids;
            if (exceptions.Count > 0)
            {
                xml.WriteStartElement("Exceptions");
                foreach (var guid in exceptions)
                {
                    xml.WriteStartElement("Component");
                    xml.WriteAttributeString("IfcGuid", guid);
                    xml.WriteEndElement();
                }
                xml.WriteEndElement(); // Exceptions
            }
            xml.WriteEndElement(); // Visibility
            xml.WriteEndElement(); // Components
        }

        if (vp.CameraPosition.HasValue)
        {
            xml.WriteStartElement("PerspectiveCamera");
            // Coordinates are written to round-trip precision, so a finite one reads back as the same finite value
            var pos = vp.CameraPosition.Value;
            var dir = vp.CameraDirection ?? new IfcVector3(0, 1, 0);
            var up = vp.CameraUpVector ?? new IfcVector3(0, 0, 1);

            xml.WriteStartElement("CameraViewPoint");
            xml.WriteElementString("X", XmlConvert.ToString(pos.X));
            xml.WriteElementString("Y", XmlConvert.ToString(pos.Y));
            xml.WriteElementString("Z", XmlConvert.ToString(pos.Z));
            xml.WriteEndElement();

            xml.WriteStartElement("CameraDirection");
            xml.WriteElementString("X", XmlConvert.ToString(dir.X));
            xml.WriteElementString("Y", XmlConvert.ToString(dir.Y));
            xml.WriteElementString("Z", XmlConvert.ToString(dir.Z));
            xml.WriteEndElement();

            xml.WriteStartElement("CameraUpVector");
            xml.WriteElementString("X", XmlConvert.ToString(up.X));
            xml.WriteElementString("Y", XmlConvert.ToString(up.Y));
            xml.WriteElementString("Z", XmlConvert.ToString(up.Z));
            xml.WriteEndElement();

            xml.WriteElementString("FieldOfView", XmlConvert.ToString(vp.FieldOfView ?? 60.0));
            xml.WriteEndElement(); // PerspectiveCamera
        }


        xml.WriteEndElement(); // VisualizationInfo
        xml.WriteEndDocument();
    }

    private static BcfViewpoint? ParseViewpointXml(XDocument doc)
    {
        var root = doc.Root;
        if (root is null) return null;

        var vp = new BcfViewpoint();
        string guidStr = (string?)root.Attribute("Guid") ?? Guid.NewGuid().ToString();
        if (Guid.TryParse(guidStr, out var vpGuid))
        {
            vp.ViewpointGuid = vpGuid;
        }

        var cam = root.FindDescendants("PerspectiveCamera").FirstOrDefault();
        if (cam is not null)
        {
            var pElem = cam.FindChild("CameraViewPoint");
            if (pElem is not null &&
                double.TryParse(pElem.ChildValue("X"), NumberStyles.Float, CultureInfo.InvariantCulture, out double px) &&
                double.TryParse(pElem.ChildValue("Y"), NumberStyles.Float, CultureInfo.InvariantCulture, out double py) &&
                double.TryParse(pElem.ChildValue("Z"), NumberStyles.Float, CultureInfo.InvariantCulture, out double pz))
            {
                vp.CameraPosition = new IfcVector3(px, py, pz);
            }

            var dElem = cam.FindChild("CameraDirection");
            if (dElem is not null &&
                double.TryParse(dElem.ChildValue("X"), NumberStyles.Float, CultureInfo.InvariantCulture, out double dx) &&
                double.TryParse(dElem.ChildValue("Y"), NumberStyles.Float, CultureInfo.InvariantCulture, out double dy) &&
                double.TryParse(dElem.ChildValue("Z"), NumberStyles.Float, CultureInfo.InvariantCulture, out double dz))
            {
                vp.CameraDirection = new IfcVector3(dx, dy, dz);
            }

            var uElem = cam.FindChild("CameraUpVector");
            if (uElem is not null &&
                double.TryParse(uElem.ChildValue("X"), NumberStyles.Float, CultureInfo.InvariantCulture, out double ux) &&
                double.TryParse(uElem.ChildValue("Y"), NumberStyles.Float, CultureInfo.InvariantCulture, out double uy) &&
                double.TryParse(uElem.ChildValue("Z"), NumberStyles.Float, CultureInfo.InvariantCulture, out double uz))
            {
                vp.CameraUpVector = new IfcVector3(ux, uy, uz);
            }

            if (double.TryParse(cam.ChildValue("FieldOfView"), NumberStyles.Float, CultureInfo.InvariantCulture, out double fov))
            {
                vp.FieldOfView = fov;
            }
        }

        var vis = root.FindDescendants("Visibility").FirstOrDefault();
        if (vis is not null)
        {
            string? defVis = (string?)vis.Attribute("DefaultVisibility");
            if (bool.TryParse(defVis, out bool dv))
            {
                vp.DefaultVisibility = dv;
            }
            var ex = vis.FindChild("Exceptions");
            if (ex is not null)
            {
                foreach (var c in ex.FindDescendants("Component"))
                {
                    string? g = (string?)c.Attribute("IfcGuid");
                    if (!string.IsNullOrEmpty(g))
                    {
                        if (vp.DefaultVisibility) vp.HiddenElementGuids.Add(g);
                        else vp.VisibleElementGuids.Add(g);
                    }
                }
            }
        }

        foreach (var c in root.FindDescendants("Selection").SelectMany(s => s.FindDescendants("Component")))
        {
            string? ifcGuid = (string?)c.Attribute("IfcGuid");
            if (!string.IsNullOrEmpty(ifcGuid))
            {
                vp.SelectedElementGuids.Add(ifcGuid);
            }
        }

        return vp;
    }

    private static XElement? FindChild(this XContainer parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<XElement> FindDescendants(this XContainer parent, string localName) =>
        parent.Descendants().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    // The element's text without whitespace-only text nodes, which a load without PreserveWhitespace drops
    private static string? ChildValue(this XContainer parent, string localName) =>
        parent.FindChild(localName) is { } element
            ? string.Concat(element.DescendantNodes().OfType<XText>()
                .Where(t => t is XCData || t.Value.AsSpan().TrimStart(" \t\r\n").Length > 0 || PreservesSpace(t.Parent))
                .Select(t => t.Value))
            : null;

    // Whether the nearest xml:space on the element or an ancestor is "preserve", under which whitespace-only text is
    // kept, as a load without PreserveWhitespace keeps it
    private static bool PreservesSpace(XElement? element)
    {
        for (; element is not null; element = element.Parent)
        {
            if (element.Attribute(XNamespace.Xml + "space") is { } space)
                return space.Value.AsSpan().Trim(" \t\r\n") is "preserve"; // XML whitespace around it is allowed
        }
        return false;
    }

    // A date's text as written, all of it; null when the element holds child elements, which xs:dateTime does not allow
    private static string? ChildDateText(this XContainer parent, string localName) =>
        parent.FindChild(localName) is { } element && !element.HasElements
            ? string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value))
            : null;

    // "Z" in a .NET format string is a literal letter: convert to UTC first, or a date with an offset (as other tools
    // write them) would keep its local clock time under a UTC label and move by the offset on every save.
    // Fractional seconds are kept when present; "F" drops them, and the point, when they are zero.
    private static string BcfDate(DateTimeOffset date) =>
        date.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", CultureInfo.InvariantCulture);

    // An xs:dateTime: a full date and time, an optional fraction and an optional offset (none means UTC). The text is
    // checked against the xs:dateTime lexical form first, because DateTimeOffset.TryParse alone accepts a bare time
    // and fills in today's date. An ordinary date is then read by DateTimeOffset.TryParse as before. It rejects
    // 24:00:00 (the end of a day, midnight of the next one) and range-checks the local clock time before the offset,
    // so for those dates the instant is computed in ticks and only it is range-checked. With exactFraction every date
    // takes the tick path, whose decimal rounding does not depend on the spelling; the due date, which was not read
    // back before, uses it, while creation and comment dates keep the rounding they always had.
    private static bool TryParseBcfDate(string? text, out DateTimeOffset date, bool exactFraction = false)
    {
        date = default;
        if (text is null) return false;
        // Only XML Schema whitespace is collapsed; string.Trim would also take a no-break space
        string trimmed = text.Trim(' ', '\t', '\r', '\n');
        var match = BcfDateText.Match(trimmed);
        if (!match.Success) return false;

        // The local date may be 10000-01-01 when a positive offset brings the instant back into DateTime's range,
        // or -0001-12-31 (1 BCE, the day before 0001-01-01 in XML Schema 1.0) when a negative one does
        long dayTicks;
        string dateText = match.Groups["date"].Value;
        if (dateText == "10000-01-01")
            dayTicks = DateTime.MaxValue.Ticks + 1;
        else if (dateText == "-0001-12-31")
            dayTicks = -TimeSpan.TicksPerDay;
        else if (dateText.Length == 10 && DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                     DateTimeStyles.None, out var day))
            dayTicks = day.Ticks;
        else
            return false;
        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        int second = int.Parse(match.Groups["second"].Value, CultureInfo.InvariantCulture);
        string fraction = match.Groups["fraction"].Value;
        if (hour > 24 || minute > 59 || second > 59) return false;
        if (hour == 24 && (minute != 0 || second != 0 || fraction.Trim('0').Length > 0)) return false;

        if (!exactFraction && hour < 24 && dateText.Length == 10 &&
            DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date))
        {
            return true;
        }

        // Ticks of the fraction, rounded at the eighth digit half to even like DateTime parsing; a carry adds a second
        long fractionTicks = 0;
        for (int i = 0; i < 7; i++)
            fractionTicks = fractionTicks * 10 + (i < fraction.Length ? fraction[i] - '0' : 0);
        if (fraction.Length > 7 && (fraction[7] > '5' ||
                                    (fraction[7] == '5' && (fraction.AsSpan(8).TrimEnd('0').Length > 0 || fractionTicks % 2 == 1))))
        {
            fractionTicks++;
        }

        TimeSpan offset = TimeSpan.Zero;
        string offsetText = match.Groups["offset"].Value;
        if (offsetText.Length > 1)
        {
            int offsetHours = int.Parse(offsetText.AsSpan(1, 2), CultureInfo.InvariantCulture);
            int offsetMinutes = int.Parse(offsetText.AsSpan(4, 2), CultureInfo.InvariantCulture);
            if (offsetMinutes > 59) return false;
            offset = new TimeSpan(offsetHours, offsetMinutes, 0);
            if (offset > TimeSpan.FromHours(14)) return false; // xs:dateTime offsets reach ±14:00
            if (offsetText[0] == '-') offset = -offset;
        }

        long utcTicks = dayTicks + hour * TimeSpan.TicksPerHour + minute * TimeSpan.TicksPerMinute
            + second * TimeSpan.TicksPerSecond + fractionTicks - offset.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            return false;
        // Keep the file's offset, as the reader always has, unless the local clock time falls outside DateTime's
        // range; BcfDate writes the UTC instant either way.
        long localTicks = utcTicks + offset.Ticks;
        date = localTicks >= DateTime.MinValue.Ticks && localTicks <= DateTime.MaxValue.Ticks
            ? new DateTimeOffset(localTicks, offset)
            : new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    private static readonly System.Text.RegularExpressions.Regex BcfDateText = new(
        @"^(?<date>-0001-12-31|[0-9]{4,5}-[0-9]{2}-[0-9]{2})T(?<hour>[0-9]{2}):(?<minute>[0-9]{2}):(?<second>[0-9]{2})(?:\.(?<fraction>[0-9]+))?(?<offset>Z|[+-][0-9]{2}:[0-9]{2})?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.ExplicitCapture);
}
