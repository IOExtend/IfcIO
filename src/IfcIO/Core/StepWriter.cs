using System.Globalization;
using System.Text;
using IfcIO.Model;

namespace IfcIO.Core;

/// <summary>
/// The ISO 8859 revisions that a STEP implementation level selects for the \P page directives.
/// </summary>
internal enum Iso8859Revision
{
    /// <summary>Current tables, used by implementation level 4;1 and by unknown or missing levels.</summary>
    Current,

    /// <summary>ISO 10303-21:2002 levels 3;1 and 3;2: Hebrew from ISO/IEC 8859-8:1999, Greek from ISO 8859-7:1987.</summary>
    Edition2002,

    /// <summary>Levels 1;1, 1;2, 2;1 and 2;2: Hebrew from the 1988 table, Greek from ISO 8859-7:1987.</summary>
    Earlier,

    /// <summary>Legacy .NET code page mappings for standalone strings with no file header.</summary>
    Standalone,
}

/// <summary>
/// Low-level IFC STEP physical file writer (ISO 10303-21).
/// Manages entity IDs, argument formatting, Unicode character escaping, and file structure.
/// </summary>
public sealed class StepWriter
{
    private int _nextId = 1;
    private readonly List<(int Id, string Type, string Args)> _entities;
    internal bool HasFullSchemaClassification { get; set; }

    // Model objects already written to this file, so that one shared by several entities is written once
    internal Dictionary<object, int> WrittenObjects { get; } = new(ReferenceEqualityComparer.Instance);
    // The height of a reusable property subtree also constrains placements reached through a different parent.
    internal Dictionary<object, (int Id, int Height)> WrittenProperties { get; } = new(ReferenceEqualityComparer.Instance);
    internal HashSet<IfcProperty>? VisitedIfc2x3ComplexChildren { get; set; }
    internal int RepeatedIfc2x3ComplexChildVisits { get; set; }

    // Property enumerations written so far by name, with the attributes after the name, as their names are unique in a file
    internal Dictionary<string, (string Attributes, int Id)> WrittenEnumerations { get; } = new(StringComparer.Ordinal);
    internal Dictionary<(string Stem, int Digits), EnumerationSuffixSearch> EnumerationSuffixes { get; } = [];
    // Each enumeration that a property referred to, so that further references do not work through its values again
    internal Dictionary<IfcPropertyEnumeration, PreparedEnumeration> PreparedEnumerations { get; } = new(ReferenceEqualityComparer.Instance);
    // Where warnings about the values of this file go. A writer that only compares definitions has none.
    internal List<string>? SaveWarnings { get; init; }
    // The written enumerations that a warning already names
    internal HashSet<int> WarnedEnumerations { get; } = [];
    // Validation in the output schema is shared by all values using the same copied unit and measure kind.
    internal Dictionary<(ImportedPropertyUnit Unit, string? Kind), bool> CheckedPropertyUnits { get; } = [];

    public StepWriter() : this(4096) { }

    internal StepWriter(int capacity) => _entities = new(capacity);

    public int NextId() => _nextId++;

    /// <summary>Adds an entity and returns its assigned #ID.</summary>
    public int Add(string type, string args)
    {
        int id = _nextId++;
        _entities.Add((id, type, args));
        return id;
    }

    /// <summary>Adds an entity with a pre-assigned ID.</summary>
    public void AddWithId(int id, string type, string args)
    {
        _entities.Add((id, type, args));
        if (id >= _nextId)
        {
            _nextId = id + 1;
        }
    }

    public int EntityCount => _entities.Count;


    public (int Id, string Type, string Args) EntityAt(int index) => _entities[index];

    internal bool ContainsEntity(string type) => _entities.Exists(entity => entity.Type == type);

    public void ReplaceArgs(int index, string args)
    {
        var (id, type, _) = _entities[index];
        _entities[index] = (id, type, args);
    }

    /// <summary>Writes the complete IFC STEP file to a <see cref="TextWriter"/>.</summary>
    public void WriteTo(
        TextWriter w,
        string fileName,
        string schema = "IFC2X3",
        string description = "ViewDefinition [CoordinationView_V2.0]",
        string application = "IfcIO",
        string organization = "IOExtend")
    {
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        w.WriteLine("ISO-10303-21;");
        w.WriteLine("HEADER;");
        w.WriteLine($"FILE_DESCRIPTION(('{Escape(description)}'),'2;1');");
        w.WriteLine($"FILE_NAME('{Escape(fileName)}','{now}',('{Escape(organization)}'),('{Escape(organization)}'),'{Escape(application)}','IfcIO','');");
        w.WriteLine($"FILE_SCHEMA(('{Escape(schema)}'));");
        w.WriteLine("ENDSEC;");
        w.WriteLine("DATA;");

        for (int i = 0; i < _entities.Count; i++)
        {
            var (id, type, args) = _entities[i];
            w.Write('#');
            w.Write(id);
            w.Write('=');
            w.Write(type);
            w.Write('(');
            w.Write(args);
            w.WriteLine(");");
        }

        w.WriteLine("ENDSEC;");
        w.WriteLine("END-ISO-10303-21;");
    }

    public static string Ref(int id) => $"#{id}";

    public const string Null = "$";

    public static string Number(int v) => v.ToString(CultureInfo.InvariantCulture);

    public static string Number(int? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "$";

    public static string Str(string? s) => s is null ? "$" : $"'{Escape(s)}'";

    public static string Enum(string v) => $".{v}.";

    public static string List(params string[] items) => $"({string.Join(",", items)})";

    public static string List(IEnumerable<string> items) => $"({string.Join(",", items)})";

    public static string Real(double v)
    {
        string text = v.ToString("0.######", CultureInfo.InvariantCulture);
        return text.Contains('.') ? text : text + ".";
    }

    public static string RealExact(double v) => FormatStepReal(v.ToString("G15", CultureInfo.InvariantCulture));

    internal static string RealRoundTrip(double v) => FormatStepReal(v.ToString("R", CultureInfo.InvariantCulture));

    // A shortest round-trip spelling can change the decimal magnitude of a subnormal (e.g. epsilon becomes 5.E-324).
    internal static string RealQuantity(double v) => double.IsSubnormal(v)
        ? FormatStepReal(v.ToString("G17", CultureInfo.InvariantCulture)) : RealRoundTrip(v);

    private static string FormatStepReal(string text)
    {
        if (text.Contains('.')) return text;
        int exponent = text.IndexOf('E');
        return exponent < 0 ? text + "." : text.Insert(exponent, ".");
    }

    /// <summary>
    /// Escapes string according to ISO 10303-21 STEP rules:
    /// - Extended Unicode characters (e.g. Cyrillic) encoded as \X2\HHHH...\X0\
    /// - Characters outside the Basic Multilingual Plane (e.g. emoji) encoded as \X4\HHHHHHHH...\X0\
    /// - Isolated surrogates, which are not ISO 10646 characters, written as U+FFFD
    /// - Latin-1 control characters encoded as \X\HH
    /// - Single quotes escaped as ''
    /// - Backslashes escaped as \\
    /// </summary>
    public static string Escape(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(s.Length * 2);
        // The open \X2\ or \X4\ run, or null.
        string? run = null;

        void Open(string directive)
        {
            if (run == directive) return;
            if (run != null) sb.Append("\\X0\\");
            sb.Append(directive);
            run = directive;
        }

        void Close()
        {
            if (run == null) return;
            sb.Append("\\X0\\");
            run = null;
        }

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            // \X2\ holds 16-bit characters, so a surrogate pair there reads as two invalid characters in other readers;
            // \X4\ holds the whole code point.
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                Open("\\X4\\");
                sb.Append(char.ConvertToUtf32(c, s[++i]).ToString("X8", CultureInfo.InvariantCulture));
                continue;
            }
            // An isolated surrogate does not represent an ISO 10646 character; write U+FFFD in its place.
            if (char.IsSurrogate(c)) c = '\uFFFD';
            if (c < 0x100 && (c > 0x7E || c < 0x20))
            {
                Close();
                sb.Append("\\X\\").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else if (c > 0x7E || c < 0x20)
            {
                Open("\\X2\\");
                sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                Close();
                if (c == '\\') sb.Append("\\\\");
                else if (c == '\'') sb.Append("''");
                else sb.Append(c);
            }
        }

        Close();
        return sb.ToString();
    }

    /// <summary>
    /// Unescapes an ISO 10303-21 STEP string, including ISO 8859 page directives and
    /// the two- and four-byte Unicode forms. Standalone decoding uses the legacy .NET page mappings.
    /// </summary>
    public static string? Unescape(string escaped) => Unescape(escaped.AsSpan(), requireValidEscapes: false, Iso8859Revision.Standalone);

    internal static bool HasValidStringEscapes(ReadOnlySpan<char> content, Iso8859Revision revision) =>
        content.IndexOf('\\') < 0 || Unescape(content, requireValidEscapes: true, revision) is not null;

    // The reader tolerates malformed escapes for inspection; preserving a typed literal verbatim does not.
    internal static string? Unescape(ReadOnlySpan<char> escaped, bool requireValidEscapes, Iso8859Revision revision)
    {
        if (escaped.IsEmpty) return string.Empty;

        var sb = new StringBuilder(escaped.Length);
        char page = 'A';
        for (int i = 0; i < escaped.Length; i++)
        {
            char c = escaped[i];
            if (c == '\'')
            {
                if (i + 1 < escaped.Length && escaped[i + 1] == '\'')
                {
                    sb.Append('\'');
                    i++;
                }
                else
                {
                    if (requireValidEscapes) return null;
                    sb.Append('\'');
                }
            }
            else if (c == '\\')
            {
                ReadOnlySpan<char> suffix = escaped[i..];
                if (suffix.StartsWith("\\\\", StringComparison.Ordinal))
                {
                    sb.Append('\\');
                    i++;
                }
                else if (suffix.StartsWith("\\N\\", StringComparison.Ordinal)
                    || suffix.StartsWith("\\F\\", StringComparison.Ordinal))
                {
                    i += 2;
                }
                else if (suffix.Length >= 4 && suffix[1] == 'P' && suffix[2] is >= 'A' and <= 'I' && suffix[3] == '\\')
                {
                    page = suffix[2];
                    i += 3;
                }
                else if (suffix.StartsWith("\\S\\", StringComparison.Ordinal) && suffix.Length >= 4
                    && suffix[3] is >= ' ' and <= '~')
                {
                    if (Iso8859Character(page, (byte)(suffix[3] + 128), revision) is char shifted) sb.Append(shifted);
                    else if (requireValidEscapes) return null;
                    else sb.Append(suffix[..4]);
                    i += 3;
                }
                else if (suffix.StartsWith("\\X\\", StringComparison.Ordinal))
                {
                    if (i + 5 <= escaped.Length &&
                        byte.TryParse(escaped.Slice(i + 3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte latin1))
                    {
                        sb.Append((char)latin1);
                        i += 4;
                    }
                    else
                    {
                        if (requireValidEscapes) return null;
                        sb.Append(c);
                    }
                }
                else if (suffix.Length >= 4 && suffix[1] == 'X' && suffix[2] is '2' or '4' && suffix[3] == '\\')
                {
                    int checkpoint = sb.Length;
                    if (ReadExtended(suffix, requireValidEscapes, sb, out int length))
                        i += length - 1;
                    else
                    {
                        if (requireValidEscapes) return null;
                        sb.Length = checkpoint;
                        if (length > 0)
                        {
                            sb.Append(suffix[..length]);
                            i += length - 1;
                        }
                        else sb.Append(c);
                    }
                }
                else
                {
                    if (requireValidEscapes) return null;
                    sb.Append(c);
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    // The runtime's code pages for ISO 8859 parts 1 to 9, which \PA\ to \PI\ select
    private static readonly Encoding[] Iso8859CodePages =
        [Encoding.Latin1, .. Enumerable.Range(28592, 8).Select(static id => CodePagesEncodingProvider.Instance.GetEncoding(id)!)];

    // The runtime's code pages follow the earlier editions of ISO 8859 parts 7 and 8, and give
    // unassigned bytes private-use characters. Each revision selects its own mappings per page:
    // the 1987 Greek table is corrected for A1 and A2 in every revision, the 1999 Hebrew table applies
    // from 3;1, and only 4;1 adds the newer Greek bytes.
    internal static char? Iso8859Character(char page, byte value, Iso8859Revision revision)
    {
        switch (revision, page, value)
        {
            case (not Iso8859Revision.Standalone, 'G', 0xA1): return '\u2018';
            case (not Iso8859Revision.Standalone, 'G', 0xA2): return '\u2019';
        }
        if (revision == Iso8859Revision.Current)
        {
            switch (page, value)
            {
                case ('G', 0xA4): return '\u20AC';
                case ('G', 0xA5): return '\u20AF';
                case ('G', 0xAA): return '\u037A';
                case ('H', 0xAF): return '\u00AF';
                case ('H', 0xFD): return '\u200E';
                case ('H', 0xFE): return '\u200F';
            }
        }
        else if (revision == Iso8859Revision.Edition2002 && page == 'H')
        {
            switch (value)
            {
                case 0xAF: return '\u00AF';
                case 0xFD: return '\u200E';
                case 0xFE: return '\u200F';
            }
        }
        Span<char> decoded = stackalloc char[1];
        Iso8859CodePages[page - 'A'].GetChars([value], decoded);
        return decoded[0] is >= '\uE000' and <= '\uF8FF' ? null : decoded[0];
    }

    // Read an X2 or X4 directive, including its X0 terminator. A null output validates without appending;
    // length also identifies a terminated but invalid run so tolerant decoding can keep it as written.
    internal static bool ReadExtended(ReadOnlySpan<char> directive, bool requireValidScalars, StringBuilder? output, out int length)
    {
        length = 0;
        int digits = directive[2] == '2' ? 4 : 8;
        int count = 0, value = 0;
        bool hasGroup = false, valid = true, highPending = false;
        Span<char> scalar = stackalloc char[2];
        for (int i = 4; i < directive.Length; i++)
        {
            char digit = directive[i];
            if (digit == '\\')
            {
                var suffix = directive[i..];
                if (suffix.StartsWith(@"\N\", StringComparison.Ordinal) || suffix.StartsWith(@"\F\", StringComparison.Ordinal))
                {
                    i += 2;
                    continue;
                }
                if (!suffix.StartsWith(@"\X0\", StringComparison.Ordinal)) return false;
                length = i + 4;
                return valid && hasGroup && count == 0 && !highPending;
            }
            if (!valid) continue;
            if (!char.IsAsciiHexDigit(digit)) { valid = false; continue; }
            value = unchecked((value << 4) | (char.IsAsciiDigit(digit) ? digit - '0' : (digit | 0x20) - 'a' + 10));
            if (++count != digits) continue;
            hasGroup = true;
            if (digits == 4)
            {
                // Some STEP writers, IfcIO up to 0.13 among them, use X2 for UTF-16 surrogate pairs.
                char unit = (char)value;
                if (requireValidScalars)
                {
                    valid = highPending == char.IsLowSurrogate(unit);
                    highPending = char.IsHighSurrogate(unit);
                }
                output?.Append(unit);
            }
            else if (Rune.TryCreate(value, out Rune rune))
            {
                if (output is not null)
                    output.Append(scalar[..rune.EncodeToUtf16(scalar)]);
            }
            else valid = false;
            count = value = 0;
        }
        return false;
    }

    // A raw STEP attribute without the spaces and print control directives (\N\, \F\) that separate it from its
    // neighbours: they are token separators outside a string literal
    internal static ReadOnlySpan<char> TrimSeparators(ReadOnlySpan<char> raw)
    {
        while (true)
        {
            var trimmed = raw.Trim();
            if (trimmed.StartsWith("\\N\\", StringComparison.Ordinal) || trimmed.StartsWith("\\F\\", StringComparison.Ordinal))
                trimmed = trimmed[3..];
            else if (trimmed.EndsWith("\\N\\", StringComparison.Ordinal) || trimmed.EndsWith("\\F\\", StringComparison.Ordinal))
                trimmed = trimmed[..^3];
            if (trimmed.Length == raw.Length) return raw;
            raw = trimmed;
        }
    }
}
