using System.Security.Cryptography;
using System.Text;

namespace Smallnotebooks.Auth;

// Account definition loaded from a *.env file in /accounts.
public sealed class AppUser
{
    public string Id { get; init; } = "";
    public string UserName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? PasswordPlain { get; init; }
    public string? LegacySha256 { get; init; }
    public long QuotaBytes { get; init; }
}

// Reads accounts/*.env and watches them for changes (plain PASSWORD or PASSWORD_SHA256).
public sealed class Accounts : IDisposable
{
    private const long Gb = 1024L * 1024L * 1024L;
    private const long DefaultQuotaGb = 2;
    private static readonly Dictionary<string, long> QuotaByRole = new(StringComparer.OrdinalIgnoreCase)
    {
        ["creator"] = 20,
        ["mom"] = 20,
        ["demo"] = 2
    };
    private readonly string _dir;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private volatile AccountSet _set;
    private string _signature;
    private string? _lastSeen;
    private bool _disposed;

    public Accounts(string contentRoot)
    {
        _dir = Path.Combine(contentRoot, "accounts");
        _set = new AccountSet(ReadUsers(_dir));
        _signature = Signature(_dir);
        _lastSeen = _signature;
        _timer = new Timer(_ => ReloadIfChanged(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public static Accounts Load(string contentRoot) => new(contentRoot);

    public IReadOnlyList<AppUser> Users => _set.Users;
    public AppUser? Creator => Users.FirstOrDefault(u => u.Id == "creator") ?? Users.FirstOrDefault();

    public AppUser? Find(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName)) return null;
        var needle = userName.Trim();
        return Users.FirstOrDefault(u =>
            string.Equals(u.UserName, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(u.DisplayName, needle, StringComparison.OrdinalIgnoreCase));
    }

    public AppUser? FindById(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : Users.FirstOrDefault(u => u.Id == id);

    private void ReloadIfChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;

            string signature;
            try { signature = Signature(_dir); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            if (signature == _signature)
            {
                _lastSeen = signature;
                return;
            }

            // Wait until the new content is stable for one poll, so a half-written file is not parsed.
            if (signature != _lastSeen)
            {
                _lastSeen = signature;
                return;
            }

            try
            {
                var users = ReadUsers(_dir);
                _set = new AccountSet(users);
                _signature = signature;
            }
            catch (IOException) { /* editor still writing; retry on the next tick */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static List<AppUser> ReadUsers(string dir)
    {
        var users = new List<AppUser>();
        if (!Directory.Exists(dir)) return users;
        foreach (var file in Directory.EnumerateFiles(dir, "*.env").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var values = ParseFile(file);
            var role = Path.GetFileNameWithoutExtension(file);
            var userName = values.GetValueOrDefault("USERNAME", "").Trim();
            if (string.IsNullOrWhiteSpace(userName))
                continue; // template file, not configured yet

            var plain = values.GetValueOrDefault("PASSWORD", "");
            var legacy = NormalizeSha256(values.GetValueOrDefault("PASSWORD_SHA256", values.GetValueOrDefault("PASSWORD_HASH", "")));

            var id = values.GetValueOrDefault("ID", userName).Trim();
            if (string.IsNullOrWhiteSpace(id)) id = userName;
            if (_containsId(users, id)) id = id + "-" + Path.GetFileNameWithoutExtension(file);

            var quotaGb = QuotaByRole.TryGetValue(role, out var roleGb) ? roleGb : DefaultQuotaGb;
            var display = values.GetValueOrDefault("DISPLAY_NAME", userName).Trim();

            users.Add(new AppUser
            {
                Id = id.ToLowerInvariant(),
                UserName = userName,
                DisplayName = string.IsNullOrWhiteSpace(display) ? userName : display,
                PasswordPlain = string.IsNullOrWhiteSpace(plain) ? null : plain,
                LegacySha256 = string.IsNullOrWhiteSpace(plain) && IsSha256(legacy) ? legacy : null,
                QuotaBytes = (long)(quotaGb * Gb)
            });
        }
        return users;
    }

    private static string Signature(string dir)
    {
        if (!Directory.Exists(dir)) return string.Empty;

        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(dir, "*.env").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            sb.Append(Path.GetFileName(file)).Append('|').Append(File.ReadAllText(file)).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static bool _containsId(List<AppUser> users, string id) =>
        users.Any(u => string.Equals(u.Id, id, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, string> ParseFile(string file)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim().Trim('"');
            result[key] = value;
        }
        return result;
    }

    private static string NormalizeSha256(string value)
    {
        value = (value ?? "").Trim();
        if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            value = value[7..].Trim();
        return value.ToLowerInvariant();
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);

    public void Dispose()
    {
        _timer.Dispose();
        lock (_gate) _disposed = true;
    }

    private sealed class AccountSet
    {
        public AccountSet(IReadOnlyList<AppUser> users) => Users = users;
        public IReadOnlyList<AppUser> Users { get; }
    }
}
