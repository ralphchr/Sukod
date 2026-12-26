namespace Sukod.Core;

/// <summary>
/// Remembers the first entry with each file id, in 16 to 32 bytes per file. The upper half of an id is nearly
/// always the same, so the lower halves are kept in one plain table per upper half.
/// </summary>
internal sealed class FileIdMap
{
    private readonly Dictionary<ulong, Table> _tables = [];

    /// <summary>Returns the entry that has this id already, or adds this one and returns it.</summary>
    public int GetOrAdd(UInt128 id, int index)
    {
        var upper = (ulong)(id >> 64);
        if (!_tables.TryGetValue(upper, out var table))
            _tables[upper] = table = new Table();
        return table.GetOrAdd((ulong)id, index);
    }

    /// <summary>The entry that has this id, or 0, the root folder, when no file has it.</summary>
    public int Find(UInt128 id) => _tables.TryGetValue((ulong)(id >> 64), out var table) ? table.IndexOf((ulong)id) : 0;

    private sealed class Table
    {
        private ulong[] _ids = new ulong[16];
        // 0 marks a free slot, which works because entry 0 is the root folder
        private int[] _indexes = new int[16];
        private int _count;

        public int GetOrAdd(ulong id, int index)
        {
            var at = Find(id);
            if (_indexes[at] != 0)
                return _indexes[at];

            (_ids[at], _indexes[at]) = (id, index);
            if (++_count > _ids.Length / 4 * 3)
                Grow();
            return index;
        }

        public int IndexOf(ulong id) => _indexes[Find(id)];

        private int Find(ulong id)
        {
            var mask = _ids.Length - 1;
            var at = (int)((id * 0x9E3779B97F4A7C15) >> 32) & mask;
            while (_indexes[at] != 0 && _ids[at] != id)
                at = (at + 1) & mask;
            return at;
        }

        private void Grow()
        {
            var (ids, indexes) = (_ids, _indexes);
            _ids = new ulong[checked(ids.Length * 2)];
            _indexes = new int[_ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                if (indexes[i] == 0)
                    continue;
                var at = Find(ids[i]);
                (_ids[at], _indexes[at]) = (ids[i], indexes[i]);
            }
        }
    }
}
