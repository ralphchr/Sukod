namespace Sukod.Core;

/// <summary>
/// Remembers file ids with 11 to 21 bytes each, about a third of a HashSet. The upper half of an id is
/// nearly always the same, so the lower halves are kept in one plain table per upper half.
/// </summary>
internal sealed class FileIdSet
{
    private readonly Dictionary<ulong, Table> _tables = [];

    /// <summary>False when the id was added before.</summary>
    public bool Add(UInt128 id)
    {
        var upper = (ulong)(id >> 64);
        if (!_tables.TryGetValue(upper, out var table))
            _tables[upper] = table = new Table();
        return table.Add((ulong)id);
    }

    private sealed class Table
    {
        private ulong[] _slots = new ulong[16];
        private int _count;
        // zero marks a free slot, so the id zero needs its own place
        private bool _hasZero;

        public bool Add(ulong id)
        {
            if (id == 0)
                return !_hasZero && (_hasZero = true);
            if (!Insert(_slots, id))
                return false;
            if (++_count > _slots.Length / 4 * 3)
            {
                var larger = new ulong[checked(_slots.Length * 2)];
                foreach (var old in _slots)
                {
                    if (old != 0)
                        Insert(larger, old);
                }

                _slots = larger;
            }

            return true;
        }

        private static bool Insert(ulong[] slots, ulong id)
        {
            var mask = slots.Length - 1;
            var at = (int)((id * 0x9E3779B97F4A7C15) >> 32) & mask;
            while (slots[at] != 0)
            {
                if (slots[at] == id)
                    return false;
                at = (at + 1) & mask;
            }

            slots[at] = id;
            return true;
        }
    }
}
