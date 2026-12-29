using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using CompactSharp.Core.Compression;

namespace CompactSharp.Core.Analysis;

/// <summary>
/// Persists a cache of files that were previously attempted with WOF compression and yielded no
/// space savings (e.g. <see cref="WofOperationStatus.NotBeneficial"/>), keyed by path and
/// algorithm and validated against file size and last-write timestamp so modified files are
/// automatically retried.
/// </summary>
public sealed class IncompressibleCache
{
    private const uint Magic = 0x43495343; // "CSIC"
    private const int FormatVersion = 1;

    private readonly string _filePath;
    private readonly ConcurrentDictionary<CacheKey, CacheValue> _entries = new(CacheKeyComparer.Instance);
    private readonly Lock _saveLock = new();
    private int _dirty;

    public IncompressibleCache(string? filePath = null)
    {
        _filePath = filePath ?? GetDefaultPath();
    }

    public int Count => _entries.Count;

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CompactSharp",
        "incompressible-cache.bin");

    /// <summary>Loads the cache from disk, or returns an empty cache if missing or unreadable.</summary>
    public static IncompressibleCache LoadDefault()
    {
        var cache = new IncompressibleCache();
        cache.Load();
        return cache;
    }

    /// <summary>
    /// Returns true if <paramref name="fullPath"/> was previously recorded as incompressible for
    /// <paramref name="algorithm"/> with the exact same size and last-write timestamp.
    /// Stale entries (whose size or timestamp changed) are removed automatically.
    /// </summary>
    public bool Contains(string fullPath, long logicalSize, long lastWriteUtcTicks, CompressionAlgorithm algorithm)
    {
        var key = new CacheKey(fullPath, algorithm);
        if (!_entries.TryGetValue(key, out CacheValue value))
        {
            return false;
        }

        if (value.LogicalSize == logicalSize && value.LastWriteUtcTicks == lastWriteUtcTicks)
        {
            return true;
        }

        if (_entries.TryRemove(key, out _))
        {
            Interlocked.Exchange(ref _dirty, 1);
        }

        return false;
    }

    /// <summary>Records a file as incompressible for <paramref name="algorithm"/>.</summary>
    public void Record(string fullPath, long logicalSize, long lastWriteUtcTicks, CompressionAlgorithm algorithm)
    {
        var key = new CacheKey(fullPath, algorithm);
        var value = new CacheValue(logicalSize, lastWriteUtcTicks);

        if (_entries.TryGetValue(key, out CacheValue existing) && existing == value)
        {
            return;
        }

        _entries[key] = value;
        Interlocked.Exchange(ref _dirty, 1);
    }

    /// <summary>Removes any cached entry for <paramref name="fullPath"/> and <paramref name="algorithm"/>.</summary>
    public void Remove(string fullPath, CompressionAlgorithm algorithm)
    {
        if (_entries.TryRemove(new CacheKey(fullPath, algorithm), out _))
        {
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    /// <summary>Clears all cached entries.</summary>
    public void Clear()
    {
        if (!_entries.IsEmpty)
        {
            _entries.Clear();
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    /// <summary>Loads entries from disk, replacing any in-memory state. Best-effort on corruption.</summary>
    public void Load()
    {
        _entries.Clear();
        Interlocked.Exchange(ref _dirty, 0);

        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);

            if (stream.Length < 12 || reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion)
            {
                return;
            }

            const long minEntryBytes = 1 + 1 + 8 + 8; // 7-bit length + algorithm + size + ticks
            int count = reader.ReadInt32();
            long remaining = stream.Length - stream.Position;
            if (count < 0 || count > remaining / minEntryBytes)
            {
                Debug.WriteLine($"IncompressibleCache: invalid entry count ({count}) for {remaining} remaining bytes in '{_filePath}'.");
                return;
            }

            for (int i = 0; i < count; i++)
            {
                string path = reader.ReadString();
                var algorithm = (CompressionAlgorithm)reader.ReadByte();
                long size = reader.ReadInt64();
                long ticks = reader.ReadInt64();

                if (!Enum.IsDefined(algorithm))
                {
                    Debug.WriteLine($"IncompressibleCache: invalid algorithm value ({(byte)algorithm}) in '{_filePath}'.");
                    _entries.Clear();
                    return;
                }

                _entries[new CacheKey(path, algorithm)] = new CacheValue(size, ticks);
            }
        }
        catch (Exception ex)
        {
            // Corrupt or unreadable cache — start clean rather than failing an operation.
            Debug.WriteLine($"IncompressibleCache: failed to load '{_filePath}': {ex.Message}");
            _entries.Clear();
        }
    }

    /// <summary>Persists pending changes atomically to disk if anything changed.</summary>
    public void Save()
    {
        lock (_saveLock)
        {
            if (Interlocked.Exchange(ref _dirty, 0) == 0)
            {
                return;
            }

            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                KeyValuePair<CacheKey, CacheValue>[] snapshot = [.. _entries];
                string tempPath = _filePath + ".tmp";

                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(Magic);
                    writer.Write(FormatVersion);
                    writer.Write(snapshot.Length);

                    foreach ((CacheKey key, CacheValue value) in snapshot)
                    {
                        writer.Write(key.FullPath);
                        writer.Write((byte)key.Algorithm);
                        writer.Write(value.LogicalSize);
                        writer.Write(value.LastWriteUtcTicks);
                    }
                }

                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Best-effort; never let a cache write crash the app.
                Debug.WriteLine($"IncompressibleCache: failed to save '{_filePath}': {ex.Message}");
                Interlocked.Exchange(ref _dirty, 1);
            }
        }
    }

    private readonly record struct CacheKey(string FullPath, CompressionAlgorithm Algorithm);

    private readonly record struct CacheValue(long LogicalSize, long LastWriteUtcTicks);

    private sealed class CacheKeyComparer : IEqualityComparer<CacheKey>
    {
        public static readonly CacheKeyComparer Instance = new();

        public bool Equals(CacheKey x, CacheKey y) =>
            x.Algorithm == y.Algorithm &&
            string.Equals(x.FullPath, y.FullPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode([DisallowNull] CacheKey obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FullPath), obj.Algorithm);
    }
}
