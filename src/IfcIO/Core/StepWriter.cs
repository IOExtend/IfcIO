using System.Globalization;
using System.Text;

namespace IfcIO.Core;

/// <summary>
/// Low-level IFC STEP physical file writer (ISO 10303-21).
/// Manages entity IDs, argument formatting, Unicode character escaping, and file structure.
/// </summary>
public sealed class StepWriter
{
    private int _nextId = 1;
    private readonly List<(int Id, string Type, string Args)> _entities = new(4096);

    // Model objects already written to this file, so that one shared by several entities is written once
    internal Dictionary<object, int> WrittenObjects { get; } = new(ReferenceEqualityComparer.Instance);

    // Property enumerations written so far by name, with the attributes after the name, as their names are unique in a file
    internal Dictionary<string, List<(string Attributes, int Id)>> WrittenEnumerations { get; } = new(StringComparer.Ordinal);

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
    /// the two- and four-byte Unicode forms.
    /// </summary>
    public static string? Unescape(string escaped) => Unescape(escaped.AsSpan(), requireValidEscapes: false);

    internal static bool HasValidStringEscapes(ReadOnlySpan<char> content) =>
        content.IndexOf('\\') < 0 || Unescape(content, requireValidEscapes: true) is not null;

    // The reader tolerates malformed escapes for inspection; preserving a typed literal verbatim does not.
    private static string? Unescape(ReadOnlySpan<char> escaped, bool requireValidEscapes)
    {
        if (escaped.IsEmpty) return string.Empty;

        var sb = new StringBuilder(escaped.Length);
        Encoding page = Encoding.Latin1;
        Span<byte> pageByte = stackalloc byte[1];
        Span<char> pageChar = stackalloc char[1];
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
                    var encoding = suffix[2] == 'A' ? Encoding.Latin1
                        : CodePagesEncodingProvider.Instance.GetEncoding(28591 + suffix[2] - 'A',
                            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                    if (encoding is not null) page = encoding;
                    else if (requireValidEscapes) return null;
                    else sb.Append(suffix[..4]);
                    i += 3;
                }
                else if (suffix.StartsWith("\\S\\", StringComparison.Ordinal) && suffix.Length >= 4
                    && suffix[3] is >= ' ' and <= '~')
                {
                    pageByte[0] = (byte)(suffix[3] + 128);
                    try
                    {
                        int read = page.GetChars(pageByte, pageChar);
                        sb.Append(pageChar[..read]);
                    }
                    catch (DecoderFallbackException)
                    {
                        if (requireValidEscapes) return null;
                        sb.Append(suffix[..4]);
                    }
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
                    int end = suffix[4..].IndexOf('\\');
                    if (end >= 0 && suffix[(end + 4)..].StartsWith("\\X0\\", StringComparison.Ordinal))
                    {
                        int length = end + 8;
                        int checkpoint = sb.Length;
                        if (!AppendExtended(suffix.Slice(4, end), suffix[2] == '2' ? 4 : 8, sb, requireValidEscapes))
                        {
                            if (requireValidEscapes) return null;
                            sb.Length = checkpoint;
                            sb.Append(suffix[..length]);
                        }
                        i += length - 1;
                    }
                    else
                    {
                        if (requireValidEscapes) return null;
                        sb.Append(c);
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

    private static bool AppendExtended(ReadOnlySpan<char> hex, int digits, StringBuilder output, bool requireScalars = false)
    {
        if (hex.IsEmpty || hex.Length % digits != 0) return false;
        Span<char> scalar = stackalloc char[2];
        bool highPending = false;
        for (int i = 0; i < hex.Length; i += digits)
        {
            if (!int.TryParse(hex.Slice(i, digits), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out int value)) return false;
            if (digits == 4)
            {
                // Some STEP writers, IfcIO up to 0.13 among them, use X2 for UTF-16 surrogate pairs. A typed literal is
                // kept only when every surrogate is part of such a pair.
                if (requireScalars && highPending != char.IsLowSurrogate((char)value)) return false;
                highPending = char.IsHighSurrogate((char)value);
                output.Append((char)value);
            }
            else if (Rune.TryCreate(value, out Rune rune))
            {
                int written = rune.EncodeToUtf16(scalar);
                output.Append(scalar[..written]);
            }
            else return false;
        }
        return !(requireScalars && highPending);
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
