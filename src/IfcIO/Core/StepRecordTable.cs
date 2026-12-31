using System.Runtime.InteropServices;
using System.Text;

namespace IfcIO.Core;

/// <summary>
/// The numbered entities of a file that is only imported. A large file has millions of short records, which take
/// several times their text as objects, so the text is kept as bytes and an entity is created each time it is read.
/// </summary>
internal sealed class StepRecordTable
{
    private const int ChunkBits = 16;
    private const int LengthBits = 11;
    private const int MaxTextLength = (1 << LengthBits) - 1;

    // Position is the text's offset in the chunks and its length, or -1 for a record in _whole
    private readonly record struct Record(int Id, int Type, long Position);

    private readonly List<Record> _records = [];
    private readonly Dictionary<int, int> _indexById = [];
    private readonly Dictionary<int, StepEntity> _whole = [];
    private readonly List<string> _types = [];
    private readonly Dictionary<string, int> _typeIds = new(StringComparer.Ordinal);
    private readonly List<byte[]> _chunks = [];
    private readonly Dictionary<string, List<int>> _indicesByType = new(StringComparer.OrdinalIgnoreCase);
    private int _chunkUsed = 1 << ChunkBits;
    private Iso8859Revision? _revision;

    internal int Count => _records.Count;
    internal IEnumerable<string> TypeNames => _indicesByType.Keys;

    // A repeated ID replaces the earlier record in its place, as in a dictionary
    internal void Add(int id, string type, ReadOnlySpan<char> text, Iso8859Revision revision)
    {
        if (!_typeIds.TryGetValue(type, out int typeId))
        {
            _typeIds.Add(type, typeId = _types.Count);
            _types.Add(type);
        }

        _revision ??= revision;
        ref int index = ref CollectionsMarshal.GetValueRefOrAddDefault(_indexById, id, out bool repeated);
        long position = -1;
        // A long text is not worth decoding at each access
        if (text.Length <= MaxTextLength && revision == _revision && !text.ContainsAnyExceptInRange('\0', '\u00FF'))
        {
            // A repeated ID whose new text fits in its old bytes overwrites them, so superseded text is not kept
            long old = repeated ? _records[index].Position : -1;
            position = old >= 0 && (int)(old & MaxTextLength) >= text.Length ? Overwrite(old, text) : Append(text);
        }

        if (repeated)
            _records[index] = new Record(id, typeId, position);
        else
        {
            index = _records.Count;
            _records.Add(new Record(id, typeId, position));
        }

        if (position < 0)
            _whole[id] = new StepEntity { Id = id, Type = type, RawArgs = text.ToString(), Revision = revision };
        else if (repeated)
            _whole.Remove(id);
    }

    internal void IndexTypes()
    {
        for (int i = 0; i < _records.Count; i++)
        {
            string type = _types[_records[i].Type];
            if (!_indicesByType.TryGetValue(type, out var indices))
                _indicesByType.Add(type, indices = []);
            indices.Add(i);
        }
    }

    internal StepEntity? Find(int id) => _indexById.TryGetValue(id, out int index) ? Read(index) : null;

    /// <summary>The type of the entity with the given ID, without decoding its record's arguments.</summary>
    internal string? FindType(int id) => _indexById.TryGetValue(id, out int index) ? _types[_records[index].Type] : null;

    internal IEnumerable<StepEntity> OfType(string type) =>
        _indicesByType.TryGetValue(type, out var indices) ? indices.Select(Read) : [];

    /// <summary>The entities whose type is accepted, in the order of the file.</summary>
    internal IEnumerable<StepEntity> Where(Func<string, bool> acceptsType)
    {
        bool[] accepted = _types.Select(acceptsType).ToArray();
        for (int i = 0; i < _records.Count; i++)
            if (accepted[_records[i].Type]) yield return Read(i);
    }

    private long Append(ReadOnlySpan<char> text)
    {
        if (_chunkUsed + text.Length >= 1 << ChunkBits) // a full chunk would leave no position for an empty text
        {
            _chunks.Add(new byte[1 << ChunkBits]);
            _chunkUsed = 0;
        }

        long offset = ((long)(_chunks.Count - 1) << ChunkBits) + _chunkUsed;
        _chunkUsed += text.Length;
        return Overwrite(offset << LengthBits, text);
    }

    // Writes the text at the offset of a position that has room for it, and returns the position with the text's length
    private long Overwrite(long position, ReadOnlySpan<char> text)
    {
        long offset = position >> LengthBits;
        Encoding.Latin1.GetBytes(text, _chunks[(int)(offset >> ChunkBits)].AsSpan((int)(offset & ((1 << ChunkBits) - 1))));
        return (position & ~(long)MaxTextLength) | (long)text.Length;
    }

    private StepEntity Read(int index)
    {
        var record = _records[index];
        if (record.Position < 0) return _whole[record.Id];

        long offset = record.Position >> LengthBits;
        var text = _chunks[(int)(offset >> ChunkBits)].AsSpan((int)(offset & ((1 << ChunkBits) - 1)), (int)(record.Position & MaxTextLength));
        return new StepEntity
        {
            Id = record.Id,
            Type = _types[record.Type],
            RawArgs = Encoding.Latin1.GetString(text),
            Revision = _revision!.Value,
        };
    }
}
