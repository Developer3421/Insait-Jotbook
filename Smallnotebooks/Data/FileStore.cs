using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Smallnotebooks.Auth;

namespace Smallnotebooks.Data;

public sealed class UploadTooLargeException : Exception { }

public sealed class UploadNotImageException : Exception { }

public sealed class QuotaExceededException : Exception
{
    public long Used { get; }
    public long Quota { get; }

    public QuotaExceededException(long used, long quota)
    {
        Used = used;
        Quota = quota;
    }
}

public sealed record StoredFile(FileDoc Doc, string Path)
{
    public string Url => FileStore.UrlFor(Doc.Id);
}

// Content-addressed image store. Metadata lives in LiteDB, bytes live on disk
// under DataDir/files/<user>/<hash-prefix>/<sha256>.<ext>. Files are scoped
// per user, written atomically (temp file + move) and deduplicated by SHA-256.
public sealed class FileStore
{
    public const string UrlPrefix = "/api/files/";

    private readonly LiteDb _db;
    private readonly string _root;
    private readonly string _temp;
    private readonly long _maxBytes;
    private readonly int _graceHours;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public long MaxUploadBytes => _maxBytes;

    public FileStore(LiteDb db, DataPaths paths, IConfiguration config)
    {
        _db = db;

        _root = paths.Files;
        _temp = paths.Temp;
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_temp);

        _maxBytes = Math.Clamp(
            config.GetValue<long?>("Storage:MaxUploadBytes") ?? 8L * 1024 * 1024,
            64L * 1024,
            32L * 1024 * 1024);
        _graceHours = Math.Clamp(config.GetValue<int?>("Storage:OrphanGraceHours") ?? 24, 1, 24 * 30);
    }

    public static string UrlFor(string id) => UrlPrefix + id;

    public async Task<StoredFile> SaveAsync(AppUser user, Stream input, CancellationToken ct = default)
    {
        var temp = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".part");
        long total = 0;
        string hash;

        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                await using var output = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                {
                    total += read;
                    if (total > _maxBytes) throw new UploadTooLargeException();

                    hasher.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        if (total == 0)
        {
            TryDelete(temp);
            throw new UploadNotImageException();
        }

        var sniff = Sniff(temp);
        if (sniff is null)
        {
            TryDelete(temp);
            throw new UploadNotImageException();
        }

        var (ext, mime) = sniff.Value;

        await _gate.WaitAsync(ct);
        try
        {
            var existing = _db.Files.FindOne(f => f.UserId == user.Id && f.Hash == hash && f.Ext == ext);
            if (existing is not null)
            {
                var existingPath = PathFor(existing.UserId, existing.Hash, existing.Ext);
                if (File.Exists(existingPath))
                {
                    TryDelete(temp);
                    return new StoredFile(existing, existingPath);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(existingPath)!);
                File.Move(temp, existingPath, true);
                return new StoredFile(existing, existingPath);
            }

            var used = _db.Usage(user.Id);
            if (used + total > user.QuotaBytes)
            {
                TryDelete(temp);
                throw new QuotaExceededException(used, user.QuotaBytes);
            }

            var doc = new FileDoc
            {
                Id = Guid.NewGuid().ToString("N"),
                UserId = user.Id,
                Hash = hash,
                Ext = ext,
                Mime = mime,
                Size = total,
                Created = Now()
            };

            var path = PathFor(doc.UserId, doc.Hash, doc.Ext);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(temp, path, true);

            try
            {
                _db.Files.Insert(doc);
            }
            catch
            {
                TryDelete(path);
                throw;
            }

            return new StoredFile(doc, path);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> SaveDataUrlAsync(AppUser user, string dataUrl, CancellationToken ct = default)
    {
        const string marker = ";base64,";
        var idx = dataUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(dataUrl[(idx + marker.Length)..]);
        }
        catch (FormatException)
        {
            return null;
        }

        if (bytes.Length == 0 || bytes.Length > _maxBytes) return null;

        using var input = new MemoryStream(bytes, writable: false);
        var saved = await SaveAsync(user, input, ct);
        return saved.Url;
    }

    public StoredFile? Find(AppUser user, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;

        var doc = _db.Files.FindById(id);
        if (doc is null || doc.UserId != user.Id) return null;

        var path = PathFor(doc.UserId, doc.Hash, doc.Ext);
        return File.Exists(path) ? new StoredFile(doc, path) : null;
    }

    // Removes blobs that are no longer referenced by any notebook, plus files
    // left on disk after a crash. A grace period protects fresh uploads that
    // have not been attached to a saved notebook yet.
    public async Task GcAsync(CancellationToken ct = default)
    {
        await Task.Yield();

        var cutoff = DateTimeOffset.UtcNow.AddHours(-_graceHours).ToUnixTimeMilliseconds();
        var notebooks = _db.Notebooks.FindAll().ToList();
        var refs = notebooks
            .GroupBy(n => n.UserId ?? "")
            .ToDictionary(
                g => g.Key,
                g => g.SelectMany(n => NotebookContent.FileIds(n.Json)).ToHashSet(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        var keptPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var doc in _db.Files.FindAll().ToList())
        {
            ct.ThrowIfCancellationRequested();

            var path = PathFor(doc.UserId, doc.Hash, doc.Ext);
            var referenced = refs.TryGetValue(doc.UserId, out var ids) && ids.Contains(doc.Id);
            if (doc.Created > cutoff || referenced)
            {
                if (File.Exists(path)) keptPaths.Add(path);
                continue;
            }

            TryDelete(path);
            _db.Files.Delete(doc.Id);
        }

        var maxAge = DateTime.UtcNow.AddHours(-_graceHours);

        if (Directory.Exists(_temp))
        {
            foreach (var path in Directory.EnumerateFiles(_temp, "*.part"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < maxAge) TryDelete(path);
                }
                catch (IOException)
                {
                }
            }
        }

        if (!Directory.Exists(_root)) return;

        foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (keptPaths.Contains(path)) continue;

            try
            {
                if (File.GetLastWriteTimeUtc(path) < maxAge) TryDelete(path);
            }
            catch (IOException)
            {
                // A concurrent reader/upload can hold the file briefly; retry next sweep.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private string PathFor(string userId, string hash, string ext)
    {
        var safeUser = SafeSegment(userId);
        return Path.Combine(_root, safeUser, hash[..2], hash + ext);
    }

    private static string SafeSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '_');
        return sb.Length == 0 ? "user" : sb.ToString();
    }

    private static (string Ext, string Mime)? Sniff(string path)
    {
        Span<byte> header = stackalloc byte[16];
        int read;
        using (var fs = File.OpenRead(path)) read = fs.Read(header);

        if (read >= 8
            && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
            && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            return (".png", "image/png");

        if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return (".jpg", "image/jpeg");

        if (read >= 12
            && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F'
            && header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
            return (".webp", "image/webp");

        return null;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // The file is still open; the next GC pass will retry.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
