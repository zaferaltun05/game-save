using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;

namespace GameSave.Core;

/// <summary>
/// Keeps every content once, named by its SHA-256, as <c>blobs/ab/ab….gz</c>. Nothing is trusted: a blob is checked when it is
/// read, and before a new snapshot relies on one that is already there.
/// </summary>
public sealed class BlobStore
{
    /// <summary>Blobs that were found intact, with size and time at that moment, so that the next backup need not unpack them again.</summary>
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written)> _intact = new();
    private readonly string _root;

    public BlobStore(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        // Left over if the computer was switched off while a blob was written.
        foreach (var file in Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories)) File.Delete(file);
    }

    public sealed record Stored(string Sha256, long Size, long NewBytes, bool IsBlank, bool Healed);

    public string PathOf(string sha256)
    {
        if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigitLower)) throw new ArgumentException("This is not a SHA-256 value.", nameof(sha256));
        return Path.Combine(_root, sha256[..2], $"{sha256}.gz");
    }

    /// <summary>Stores a file. Throws <see cref="BusyProblem"/> if it changes between the two readings.</summary>
    public Stored Store(string path, string name, CancellationToken stop = default)
    {
        string sha;
        long size;
        bool blank;
        using (var source = SaveFolder.OpenShared(path, name))
        {
            (sha, size, blank) = Digest(source, null, stop);
        }
        var target = PathOf(sha);
        var known = File.Exists(target);
        if (known && IsIntact(sha)) return new Stored(sha, size, 0, blank && size > 0, false);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: true))
                using (var source = SaveFolder.OpenShared(path, name))
                {
                    if (Digest(source, gzip, stop).Sha != sha) throw new BusyProblem(name);
                }
                file.Flush(flushToDisk: true); // otherwise a power loss could leave a blob with the right name and no content
            }
            var length = new FileInfo(temporary).Length;
            File.Move(temporary, target, overwrite: true);
            Remember(sha);
            return new Stored(sha, size, length, blank && size > 0, Healed: known);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Copies the content somewhere and throws if it is not exactly what was stored.</summary>
    public void CopyTo(string sha256, Stream target, CancellationToken stop = default)
    {
        var path = PathOf(sha256);
        if (!File.Exists(path)) throw new Problem("blobMissing", ("blob", sha256[..12]));
        try
        {
            using var gzip = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), CompressionMode.Decompress);
            if (Digest(gzip, target, stop).Sha != sha256) throw new InvalidDataException();
        }
        catch (InvalidDataException)
        {
            _intact.TryRemove(sha256, out _);
            throw new Problem("blobDamaged", ("blob", sha256[..12]));
        }
        Remember(sha256);
    }

    public byte[] Read(string sha256)
    {
        using var memory = new MemoryStream();
        CopyTo(sha256, memory);
        return memory.ToArray();
    }

    /// <summary>Checks a blob completely, whatever was known about it before.</summary>
    public bool Verify(string sha256, CancellationToken stop = default)
    {
        try
        {
            CopyTo(sha256, Stream.Null, stop);
            return true;
        }
        catch (Problem)
        {
            return false;
        }
    }

    /// <summary>Like <see cref="Verify"/>, but trusts an earlier check if the file was not touched since.</summary>
    public bool IsIntact(string sha256)
    {
        var info = new FileInfo(PathOf(sha256));
        return (_intact.TryGetValue(sha256, out var seen) && seen == (info.Length, info.LastWriteTimeUtc)) || Verify(sha256);
    }

    private void Remember(string sha256)
    {
        var info = new FileInfo(PathOf(sha256));
        if (info.Exists) _intact[sha256] = (info.Length, info.LastWriteTimeUtc);
    }

    public (int Count, long Bytes) Usage()
    {
        var files = new DirectoryInfo(_root).EnumerateFiles("*.gz", SearchOption.AllDirectories).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    public void Delete(string sha256)
    {
        _intact.TryRemove(sha256, out _);
        File.Delete(PathOf(sha256));
    }

    /// <summary>Deletes everything that no snapshot needs.</summary>
    public int Collect(IReadOnlySet<string> needed)
    {
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(_root, "*.gz", SearchOption.AllDirectories))
        {
            var sha = Path.GetFileNameWithoutExtension(file);
            if (needed.Contains(sha)) continue;
            _intact.TryRemove(sha, out _);
            File.Delete(file);
            deleted += 1;
        }
        return deleted;
    }

    /// <summary>Reads to the end, copies if wanted, and tells hash, length and whether there were only zero bytes.</summary>
    internal static (string Sha, long Size, bool Blank) Digest(Stream source, Stream? copy, CancellationToken stop)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            var (size, blank) = (0L, true);
            for (int n; (n = source.Read(buffer)) > 0; size += n)
            {
                stop.ThrowIfCancellationRequested();
                var piece = buffer.AsSpan(0, n);
                hash.AppendData(piece);
                copy?.Write(piece);
                blank = blank && !piece.ContainsAnyExcept((byte)0);
            }
            return (Convert.ToHexStringLower(hash.GetHashAndReset()), size, blank);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
