using System.Numerics;
using Robust.Shared.Physics;

namespace Content.Client._Moonlight.Light;

/// <summary>
/// Shares extruded hulls between casters with identical geometry, including across Z-level views.
/// Only copied geometry is retained; entities, components and their mutable point arrays are not.
/// </summary>
internal sealed class MoonlightSunShadowHullCache
{
    private const int DefaultCapacity = 128;

    private readonly Dictionary<int, Entry> _entries;
    private readonly Entry?[] _slots;
    private readonly Vector2[] _extruded = new Vector2[PhysicsConstants.MaxPolygonVertices * 2];
    private int _nextSlot;

    internal int Count => _entries.Count;

    public MoonlightSunShadowHullCache(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _entries = new Dictionary<int, Entry>(capacity);
        _slots = new Entry[capacity];
    }

    /// <summary>
    /// Returns geometry valid until the next cache call. Sun direction and rotation are exact;
    /// checking every point also detects in-place edits to a caster's Points array.
    /// </summary>
    public ReadOnlyMemory<Vector2> GetHull(ReadOnlySpan<Vector2> points, Angle rotation, Vector2 direction)
    {
        var hash = new HashCode();
        hash.Add(rotation);
        hash.Add(direction);
        hash.Add(points.Length);
        foreach (var point in points)
            hash.Add(point);
        var key = hash.ToHashCode();

        Entry entry;
        if (_entries.TryGetValue(key, out var cached))
        {
            if (cached.Rotation == rotation && cached.Direction == direction &&
                points.SequenceEqual(cached.Points.AsSpan(0, cached.PointCount)))
            {
                return cached.Hull.AsMemory(0, cached.HullCount);
            }

            // Hash collisions replace the entry after comparing the complete geometry. They can
            // reduce cache hits, but must never reuse an unrelated hull.
            entry = cached;
        }
        else
        {
            var slot = _slots[_nextSlot];
            if (slot == null)
                _slots[_nextSlot] = slot = new Entry();
            else
                _entries.Remove(slot.Key);

            entry = slot;
            _nextSlot = (_nextSlot + 1) % _slots.Length;
            _entries[key] = entry;
        }

        entry.Key = key;
        entry.Rotation = rotation;
        entry.Direction = direction;
        entry.PointCount = points.Length;
        points.CopyTo(entry.Points);

        for (var i = 0; i < points.Length; i++)
        {
            _extruded[i] = rotation.RotateVec(points[i]);
            _extruded[points.Length + i] = _extruded[i] + direction;
        }

        // The engine API allocates on a cache miss; repeated casters and Z-level views reuse this copy.
        var hull = PhysicsHull.ComputePoints(_extruded, points.Length * 2);
        hull.CopyTo(entry.Hull);
        entry.HullCount = hull.Length;
        return entry.Hull.AsMemory(0, entry.HullCount);
    }

    private sealed class Entry
    {
        public int Key;
        public Angle Rotation;
        public Vector2 Direction;
        public int PointCount;
        public int HullCount;
        public readonly Vector2[] Points = new Vector2[PhysicsConstants.MaxPolygonVertices];
        public readonly Vector2[] Hull = new Vector2[PhysicsConstants.MaxPolygonVertices];
    }
}
