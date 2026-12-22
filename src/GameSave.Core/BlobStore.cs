using System.IO.Compression;
using System.Security.Cryptography;

namespace GameSave.Core;

public sealed class BlobStore
{
    public string BlobsRoot { get; }

    public BlobStore(string blobsRoot)
    {
        BlobsRoot = Path.GetFullPath(blobsRoot);
        Directory.CreateDirectory(BlobsRoot);
    }

    public string GetBlobPath(string sha256Hex)
    {
        ValidateSha256(sha256Hex);
        var normalized = sha256Hex.ToLowerInvariant();
        return Path.Combine(BlobsRoot, normalized[..2], $"{normalized}.gz");
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    public static string ComputeBytesSha256(byte[] data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    public (string Sha256, long StoredBytes, bool WasDeduplicated) StoreFile(string sourcePath)
    {
        var rawBytes = File.ReadAllBytes(sourcePath);
        var sha = ComputeBytesSha256(rawBytes);
        var blobPath = GetBlobPath(sha);

        if (File.Exists(blobPath))
        {
            return (sha, 0, true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(blobPath)!);
        var tmpPath = $"{blobPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = File.Create(tmpPath))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            {
                gz.Write(rawBytes, 0, rawBytes.Length);
            }
            var storedLen = new FileInfo(tmpPath).Length;
            File.Move(tmpPath, blobPath, overwrite: true);
            return (sha, storedLen, false);
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    public byte[] ReadBlobVerified(string expectedSha256)
    {
        var blobPath = GetBlobPath(expectedSha256);
        if (!File.Exists(blobPath))
            throw new InvalidDataException($"Missing vault blob for SHA-256 {expectedSha256}.");

        using var fs = File.OpenRead(blobPath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var raw = ms.ToArray();
        var actual = ComputeBytesSha256(raw);
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Blob integrity mismatch: expected {expectedSha256}, computed {actual}.");
        }
        return raw;
    }

    public bool VerifyBlob(string expectedSha256)
    {
        try
        {
            _ = ReadBlobVerified(expectedSha256);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public IntegrityAuditResult AuditAllBlobs()
    {
        var corrupt = new List<string>();
        var checkedCount = 0;

        if (Directory.Exists(BlobsRoot))
        {
            foreach (var file in Directory.EnumerateFiles(BlobsRoot, "*.gz", SearchOption.AllDirectories))
            {
                var expected = Path.GetFileNameWithoutExtension(file);
                checkedCount++;
                if (!VerifyBlob(expected))
                {
                    corrupt.Add(expected);
                }
            }
        }

        return new IntegrityAuditResult(
            Id: $"audit-{Guid.NewGuid():N}"[..14],
            RunUtc: DateTime.UtcNow.ToString("O"),
            BlobsChecked: checkedCount,
            BlobsCorrupt: corrupt.Count,
            CorruptHashes: corrupt);
    }

    public (int BlobCount, long TotalStoredBytes) GetStorageUsage()
    {
        if (!Directory.Exists(BlobsRoot)) return (0, 0);
        var count = 0;
        long bytes = 0;
        foreach (var f in Directory.EnumerateFiles(BlobsRoot, "*.gz", SearchOption.AllDirectories))
        {
            count++;
            bytes += new FileInfo(f).Length;
        }
        return (count, bytes);
    }

    public int GarbageCollect(HashSet<string> referencedHashes)
    {
        if (!Directory.Exists(BlobsRoot)) return 0;
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(BlobsRoot, "*.gz", SearchOption.AllDirectories))
        {
            var hash = Path.GetFileNameWithoutExtension(file);
            if (!referencedHashes.Contains(hash))
            {
                File.Delete(file);
                deleted++;
            }
        }
        return deleted;
    }

    public byte[] ExportSnapshotAsZip(IReadOnlyList<SnapshotFileEntry> files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var f in files)
            {
                var data = ReadBlobVerified(f.ContentSha256);
                var entry = zip.CreateEntry(f.RelativePath.Replace('\\', '/'), CompressionLevel.Optimal);
                using var es = entry.Open();
                es.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static void ValidateSha256(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 64 || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException($"Invalid SHA-256 hash: {hex}", nameof(hex));
    }
}
