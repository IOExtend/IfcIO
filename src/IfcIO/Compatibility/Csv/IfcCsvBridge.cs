using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using IfcIO.Patch;

namespace IfcIO.Model;

/// <summary>
/// Provides high-speed CSV tabular export and roundtrip property import for IFC models,
/// conforming to the IfcOpenShell `ifccsv` specification.
/// </summary>
public static class IfcCsvBridge
{
    /// <summary>
    /// Exports elements and selected property set parameters to a CSV spreadsheet file.
    /// </summary>
    public static void ExportFile(
        IfcModel model,
        string path,
        IEnumerable<string> propertyNames,
        string delimiter = ";")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(path);

        using var writer = new StreamWriter(path, false, Encoding.UTF8);
        Export(model, writer, propertyNames, delimiter);
    }

    /// <summary>
    /// Exports elements and selected property set parameters to a CSV <see cref="TextWriter"/>.
    /// </summary>
    public static void Export(
        IfcModel model,
        TextWriter writer,
        IEnumerable<string> propertyNames,
        string delimiter = ";")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(writer);

        var props = propertyNames?.ToList() ?? [];

        // 1. Header row
        var header = new List<string> { "Id", "GlobalId", "Type", "Name", "Storey" };
        header.AddRange(props);
        writer.WriteLine(string.Join(delimiter, header.Select(h => EscapeCsv(h, delimiter))));

        // 2. Data rows
        foreach (var storey in model.Storeys)
        {
            foreach (var elem in storey.Elements)
            {
                var row = new List<string>
                {
                    elem.Id.ToString(CultureInfo.InvariantCulture),
                    elem.GlobalId ?? string.Empty,
                    elem.IfcType,
                    elem.Name ?? string.Empty,
                    storey.Name,
                };

                foreach (var propKey in props)
                {
                    row.Add(GetPropertyValue(elem, propKey));
                }

                writer.WriteLine(string.Join(delimiter, row.Select(v => EscapeCsv(v, delimiter))));
            }
        }
    }

    /// <summary>
    /// Imports tabular CSV properties into matching model elements by GlobalId or Id.
    /// Adds or updates property values inside matching or custom property sets.
    /// </summary>
    /// <returns>A tuple containing the number of updated elements and the total number of updated properties.</returns>
    public static (int ElementsUpdated, int PropertiesUpdated) ImportFile(
        IfcModel model,
        string path,
        string delimiter = ";")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(path);

        using var reader = new StreamReader(path, Encoding.UTF8);
        return Import(model, reader, delimiter);
    }

    /// <summary>
    /// Imports tabular CSV properties from a <see cref="TextReader"/> into matching model elements.
    /// A quoted field may hold line breaks and the delimiter. Readers that supply only lines are limited to
    /// single-line records. The whole input is read before the model is changed.
    /// </summary>
    /// <exception cref="FormatException">
    /// The header has no 'GlobalId' or 'Id' column, or the character-based reader encounters an unclosed quoted
    /// field or text after the closing quote of a multiline field. The model is not changed.
    /// </exception>
    public static (int ElementsUpdated, int PropertiesUpdated) Import(
        IfcModel model,
        TextReader reader,
        string delimiter = ";")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(reader);

        using var records = ReadRecords(reader, delimiter).GetEnumerator();
        if (!records.MoveNext() || records.Current.Count == 0) return (0, 0);

        var headers = records.Current;
        int idCol = headers.FindIndex(h => h.Equals("Id", StringComparison.OrdinalIgnoreCase));
        int guidCol = headers.FindIndex(h => h.Equals("GlobalId", StringComparison.OrdinalIgnoreCase));

        if (idCol == -1 && guidCol == -1)
        {
            throw new FormatException("CSV header must contain either 'GlobalId' or 'Id' column for element identification.");
        }

        // Map column indices to property targets
        var propCols = new List<(int ColIndex, string? PsetName, string PropName)>();
        for (int i = 0; i < headers.Count; i++)
        {
            if (i == idCol || i == guidCol) continue;
            string colName = headers[i];
            if (colName.Equals("Type", StringComparison.OrdinalIgnoreCase) ||
                colName.Equals("Storey", StringComparison.OrdinalIgnoreCase) ||
                colName.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Reserved metadata columns
            }

            string prop = colName;
            string? pset = null;
            if (colName.Contains('.'))
            {
                var s = colName.Split('.', 2);
                pset = s[0].Trim();
                prop = s[1].Trim();
            }

            propCols.Add((i, pset, prop));
        }

        // Index elements for rapid lookup
        var elementsByGuid = new Dictionary<string, IfcElement>(StringComparer.OrdinalIgnoreCase);
        var elementsById = new Dictionary<int, IfcElement>();
        foreach (var e in model.AllElements)
        {
            if (!string.IsNullOrEmpty(e.GlobalId)) elementsByGuid[e.GlobalId] = e;
            elementsById[e.Id] = e;
        }

        // Only the first and the last value of each cell target are kept, so repeated rows do not add to memory.
        var stagedByCell = new Dictionary<(IfcElement Element, int Column), StagedUpdate>(CellComparer.Instance);
        var stagedUpdates = new List<StagedUpdate>(); // In the order of the first write
        int elementsUpdated = 0;
        int propsUpdated = 0;

        while (records.MoveNext())
        {
            var fields = records.Current;
            if (fields.Count == 0) continue; // Blank line

            IfcElement? targetElem = null;
            if (guidCol >= 0 && guidCol < fields.Count && !string.IsNullOrEmpty(fields[guidCol]))
            {
                elementsByGuid.TryGetValue(fields[guidCol], out targetElem);
            }

            if (targetElem is null && idCol >= 0 && idCol < fields.Count && int.TryParse(fields[idCol], out int elemId))
            {
                elementsById.TryGetValue(elemId, out targetElem);
            }

            if (targetElem is null) continue;

            bool elemModified = false;
            foreach (var (colIdx, psetName, propName) in propCols)
            {
                if (colIdx >= fields.Count) continue;
                string rawVal = fields[colIdx].Trim();
                if (string.IsNullOrEmpty(rawVal)) continue;

                object typedVal = ParseTypedValue(rawVal);
                elemModified = true;
                propsUpdated++;

                if (!stagedByCell.TryGetValue((targetElem, colIdx), out var update))
                {
                    update = new StagedUpdate(targetElem, psetName, propName, typedVal);
                    stagedByCell.Add((targetElem, colIdx), update);
                    stagedUpdates.Add(update);
                }
                update.LastValue = typedVal;
                update.LastWrite = propsUpdated;
            }

            if (elemModified) elementsUpdated++;
        }

        // Apply only after the whole input was read without error. The first values create the missing sets and
        // properties in the order and with the types that writing every row would give. The last values follow in
        // row order, including when multiple columns target the same property.
        var sharedSets = IfcPatch.FindSharedPropertySets(model);
        foreach (var update in stagedUpdates)
        {
            SetElementProperty(update.Element, update.PsetName, update.PropName, update.FirstValue, sharedSets);
        }
        foreach (var update in stagedUpdates.OrderBy(u => u.LastWrite))
        {
            SetElementProperty(update.Element, update.PsetName, update.PropName, update.LastValue, sharedSets);
        }

        return (elementsUpdated, propsUpdated);
    }

    private sealed class CellComparer : IEqualityComparer<(IfcElement Element, int Column)>
    {
        public static CellComparer Instance { get; } = new();

        public bool Equals((IfcElement Element, int Column) x, (IfcElement Element, int Column) y) =>
            ReferenceEquals(x.Element, y.Element) && x.Column == y.Column;

        public int GetHashCode((IfcElement Element, int Column) cell) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(cell.Element), cell.Column);
    }

    private sealed class StagedUpdate(IfcElement element, string? psetName, string propName, object firstValue)
    {
        public IfcElement Element { get; } = element;
        public string? PsetName { get; } = psetName;
        public string PropName { get; } = propName;
        public object FirstValue { get; } = firstValue;
        public object LastValue { get; set; } = firstValue;
        public int LastWrite { get; set; }
    }

    private static string GetPropertyValue(IfcElement element, string propKey)
    {
        string propName = propKey;
        string? psetName = null;
        if (propKey.Contains('.'))
        {
            var s = propKey.Split('.', 2);
            psetName = s[0].Trim();
            propName = s[1].Trim();
        }

        foreach (var pset in element.PropertySets)
        {
            if (!string.IsNullOrEmpty(psetName) && !pset.Name.Equals(psetName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? strVal = pset.GetValue(propName);
            if (strVal is not null) return strVal;
        }

        foreach (var qto in element.QuantitySets)
        {
            if (!string.IsNullOrEmpty(psetName) && !qto.Name.Equals(psetName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var q = qto.Quantities.FirstOrDefault(x => x.Name.Equals(propName, StringComparison.OrdinalIgnoreCase));
            if (q is not null)
            {
                double qVal = q switch
                {
                    IfcQuantityLength l => l.LengthValue,
                    IfcQuantityArea a => a.AreaValue,
                    IfcQuantityVolume v => v.VolumeValue,
                    IfcQuantityCount c => c.CountValue,
                    IfcQuantityWeight w => w.WeightValue,
                    _ => 0.0
                };
                return qVal.ToString("G", CultureInfo.InvariantCulture);
            }
        }

        return string.Empty;
    }

    private static void SetElementProperty(IfcElement element, string? psetName, string propName, object value,
        HashSet<IfcPropertySet> sharedSets)
    {
        var pset = IfcPatch.PropertySetForEdit(element, psetName ?? "Pset_Custom", sharedSets);

        int index = pset.Properties.FindIndex(p => p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || pset.Properties[index] is not IfcPropertySingleValue prop)
        {
            var created = value switch
            {
                int intVal => IfcPropertySingleValue.FromInt(propName, intVal),
                double dVal => IfcPropertySingleValue.FromReal(propName, dVal),
                bool bVal => IfcPropertySingleValue.FromBool(propName, bVal),
                _ => IfcPropertySingleValue.FromText(propName, value.ToString() ?? string.Empty),
            };
            // A CSV cell holds one value: a property of another kind with this name is replaced in place
            if (index < 0) pset.Properties.Add(created);
            else
            {
                created.Name = pset.Properties[index].Name;
                created.Description = pset.Properties[index].Description;
                pset.Properties[index] = created;
            }
        }
        else
        {
            // Other elements may hold the same property object, so only this set gets the edited copy
            var edited = (IfcPropertySingleValue)prop.Clone();
            edited.Value = value switch
            {
                bool b => b ? ".T." : ".F.",
                int i => i.ToString(CultureInfo.InvariantCulture),
                double d => d.ToString("G15", CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty
            };
            pset.Properties[index] = edited;
        }
    }

    private static object ParseTypedValue(string raw)
    {
        if (bool.TryParse(raw, out bool b)) return b;
        if (raw.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
        if (raw.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return i;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;

        return raw;
    }

    private static string EscapeCsv(string value, string delimiter)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        // Searching value + delimiter also finds a delimiter such as "||" that starts at the end of the value.
        if (value.Contains(';') || value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            || (!string.IsNullOrEmpty(delimiter)
                && (value + delimiter).IndexOf(delimiter, StringComparison.Ordinal) < value.Length))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }

    // Reads the input record by record; a blank line gives a record without fields. A line break ends
    // a record only outside quotes. A quote opens a quoted field only at the start of a field (white space may
    // precede it). Anywhere else it is an ordinary character, so that it cannot swallow the following rows.
    private static IEnumerable<List<string>> ReadRecords(TextReader reader, string delimiter)
    {
        var input = new CharReader(reader);
        if (input.Peek() < 0)
        {
            // TextReader's default character reads also report EOF for adapters that override only ReadLine.
            while (reader.ReadLine() is { } physicalLine)
            {
                yield return string.IsNullOrWhiteSpace(physicalLine) ? [] : ParseLegacyLine(physicalLine, delimiter);
            }
            yield break;
        }

        var fields = new List<string>();
        var cur = new StringBuilder();
        bool insideQuotes = false;
        bool atFieldStart = true;
        bool closedMultiLine = false; // The current field had a quoted part with a line break
        bool quoteHadLineBreak = false;
        bool lastWasCr = false;
        int line = 1;
        int quoteStartLine = 0;
        bool recordHasChars = false;
        bool recordIsWhiteSpace = true;

        void AdvanceLine(char c)
        {
            if (c == '\r')
            {
                line++;
                lastWasCr = true;
            }
            else if (c == '\n')
            {
                if (!lastWasCr) line++;
                lastWasCr = false;
            }
            else
            {
                lastWasCr = false;
            }
        }

        void MarkRecordChar(char c)
        {
            recordHasChars = true;
            if (!char.IsWhiteSpace(c)) recordIsWhiteSpace = false;
        }

        void EndField()
        {
            fields.Add(cur.ToString());
            cur.Clear();
            atFieldStart = true;
            closedMultiLine = false;
        }

        while (true)
        {
            int next = input.Peek();
            if (next < 0) break;
            char c = (char)next;

            if (insideQuotes)
            {
                input.Read();
                MarkRecordChar(c);
                if (c != '"')
                {
                    if (c is '\r' or '\n') quoteHadLineBreak = true;
                    cur.Append(c);
                }
                else if (input.Peek() == '"')
                {
                    input.Read();
                    MarkRecordChar('"');
                    cur.Append('"');
                }
                else
                {
                    insideQuotes = false;
                    closedMultiLine = quoteHadLineBreak;
                }
                AdvanceLine(c);
                continue;
            }

            if (c == '"' && atFieldStart)
            {
                input.Read();
                MarkRecordChar(c);
                insideQuotes = true;
                atFieldStart = false;
                quoteHadLineBreak = false;
                quoteStartLine = line;
                AdvanceLine(c);
                continue;
            }

            if (delimiter.Length > 0 && c == delimiter[0] && DelimiterAt(input, delimiter))
            {
                EndField();
                foreach (char d in delimiter)
                {
                    input.Read();
                    MarkRecordChar(d);
                    AdvanceLine(d);
                }
                continue;
            }

            if (c is '\r' or '\n')
            {
                input.Read();
                AdvanceLine(c);
                if (c == '\r' && input.NextIsLineFeed())
                {
                    input.Read();
                    AdvanceLine('\n');
                }
                EndField();
                List<string> record = recordIsWhiteSpace ? [] : fields;
                fields = new List<string>();
                recordHasChars = false;
                recordIsWhiteSpace = true;
                yield return record;
                input.ReadAhead = true; // The caller asks for more only after it has accepted the header
                continue;
            }

            input.Read();
            MarkRecordChar(c);
            bool isWhiteSpace = char.IsWhiteSpace(c);
            if (closedMultiLine && !isWhiteSpace)
            {
                // Most likely a quote is missing and the field has taken in the following rows.
                throw QuotedFieldError(quoteStartLine, "has a line break and text after its closing quote");
            }
            atFieldStart &= isWhiteSpace;
            cur.Append(c);
            AdvanceLine(c);
        }

        if (insideQuotes) throw QuotedFieldError(quoteStartLine, "is never closed");
        if (recordHasChars)
        {
            EndField();
            List<string> record = recordIsWhiteSpace ? [] : fields;
            yield return record;
        }
    }

    // A line-only reader cannot supply the original line breaks. Keep the legacy per-line quote rules.
    private static List<string> ParseLegacyLine(string line, string delimiter)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool insideQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (insideQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    insideQuotes = !insideQuotes;
                }
            }
            else if (!insideQuotes && delimiter.Length > 0 && line.AsSpan(i).StartsWith(delimiter, StringComparison.Ordinal))
            {
                fields.Add(field.ToString());
                field.Clear();
                i += delimiter.Length - 1;
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }

    private static bool DelimiterAt(CharReader input, string delimiter)
    {
        for (int i = 0; i < delimiter.Length; i++)
        {
            if (input.Peek(i) != delimiter[i]) return false;
        }
        return true;
    }

    private static FormatException QuotedFieldError(int line, string problem)
    {
        return new FormatException($"The CSV quoted field that starts on line {line} {problem}.");
    }

    private sealed class CharReader(TextReader reader)
    {
        private char[] _buffer = new char[4096];
        private int _pos;
        private int _len;

        // Off for the header: if the import stops there, the caller's reader has to be left right after it.
        public bool ReadAhead { get; set; }

        public int Peek(int offset = 0)
        {
            while (_len - _pos <= offset)
            {
                if (_pos > 0)
                {
                    Array.Copy(_buffer, _pos, _buffer, 0, _len - _pos);
                    _len -= _pos;
                    _pos = 0;
                }
                if (_len == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
                int read = reader.Read(_buffer, _len, ReadAhead ? _buffer.Length - _len : 1);
                if (read == 0) return -1;
                _len += read;
            }
            return _buffer[_pos + offset];
        }

        // Without read-ahead, the character after a CR stays in the caller's reader unless it is the LF.
        public bool NextIsLineFeed() => (ReadAhead || _pos < _len ? Peek() : reader.Peek()) == '\n';

        public int Read()
        {
            int c = Peek();
            if (c >= 0) _pos++;
            return c;
        }
    }
}
