using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Smallnotebooks.Data;

namespace Smallnotebooks.Auth;

public sealed class CredentialDoc
{
    public string Id { get; set; } = "";
    public string? PasswordHash { get; set; }
    public string? LegacySha256 { get; set; }
    public string SecurityStamp { get; set; } = "";
    public int AccessFailedCount { get; set; }
    public long LockoutEnd { get; set; }
    public long Updated { get; set; }
}

public enum PasswordCheckResult
{
    Success,
    Failed,
    LockedOut,
    NoCredential
}

// Password hashes (ASP.NET Core Identity PasswordHasher) and lockout state,
// keyed by the account id from accounts/*.env.
public sealed class CredentialStore
{
    private const int MaxPasswordLength = 1024;

    private readonly LiteDb _db;
    private readonly IPasswordHasher<AppUser> _hasher;
    private readonly AuthOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, AppUser> _verifiedSources = new(StringComparer.Ordinal);
    private readonly AppUser _dummyUser = new() { Id = "__dummy", UserName = "__dummy", DisplayName = "__dummy" };
    private readonly string _dummyHash;

    public CredentialStore(LiteDb db, IPasswordHasher<AppUser> hasher, IOptions<AuthOptions> options)
    {
        _db = db;
        _hasher = hasher;
        _options = options.Value;
        _dummyHash = _hasher.HashPassword(_dummyUser, Guid.NewGuid().ToString("N"));
    }

    public CredentialDoc? Get(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : _db.Credentials.FindById(id);

    public CredentialDoc Ensure(AppUser user)
    {
        lock (_gate)
            return EnsureLocked(user);
    }

    public PasswordCheckResult Verify(AppUser user, string? password)
    {
        lock (_gate)
        {
            var doc = EnsureLocked(user);
            var now = NowMs();
            if (doc.LockoutEnd > now)
                return PasswordCheckResult.LockedOut;

            if (string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
                return FailLocked(doc, now);

            if (!string.IsNullOrEmpty(doc.PasswordHash))
            {
                PasswordVerificationResult result;
                try
                {
                    result = _hasher.VerifyHashedPassword(user, doc.PasswordHash, password);
                }
                catch (FormatException)
                {
                    result = PasswordVerificationResult.Failed;
                }

                if (result != PasswordVerificationResult.Failed)
                {
                    var changed = false;
                    if (result == PasswordVerificationResult.SuccessRehashNeeded)
                    {
                        doc.PasswordHash = _hasher.HashPassword(user, password);
                        changed = true;
                    }
                    return SucceedLocked(doc, changed);
                }

                return FailLocked(doc, now);
            }

            if (!string.IsNullOrEmpty(doc.LegacySha256) && LegacySha256.Verify(doc.LegacySha256, password))
            {
                doc.PasswordHash = _hasher.HashPassword(user, password);
                doc.LegacySha256 = null;
                doc.SecurityStamp = NewStamp();
                return SucceedLocked(doc, true);
            }

            if (string.IsNullOrEmpty(doc.LegacySha256))
            {
                // Same cost as a normal failed verification, so unknown/credential-less
                // accounts do not answer noticeably faster.
                _hasher.VerifyHashedPassword(_dummyUser, _dummyHash, password);
                return PasswordCheckResult.NoCredential;
            }

            return FailLocked(doc, now);
        }
    }

    public void Burn(string? password)
    {
        if (password is null || password.Length > MaxPasswordLength)
            return;

        try
        {
            _hasher.VerifyHashedPassword(_dummyUser, _dummyHash, password);
        }
        catch (FormatException)
        {
        }
    }

    private CredentialDoc EnsureLocked(AppUser user)
    {
        var doc = _db.Credentials.FindById(user.Id);
        var created = doc is null;
        if (doc is null)
            doc = new CredentialDoc { Id = user.Id, SecurityStamp = NewStamp(), Updated = NowMs() };

        var changed = created || string.IsNullOrEmpty(doc.SecurityStamp);
        if (string.IsNullOrEmpty(doc.SecurityStamp))
            doc.SecurityStamp = NewStamp();

        if (!string.IsNullOrEmpty(user.PasswordPlain))
        {
            // AppUser instances are replaced only when accounts/*.env changes, so
            // reference equality tells us whether PASSWORD needs re-verification.
            var sourceChanged = !ReferenceEquals(_verifiedSources.GetValueOrDefault(user.Id), user);
            var existingHash = doc.PasswordHash;
            var rehash = created || string.IsNullOrEmpty(existingHash);

            if (!rehash && sourceChanged)
            {
                PasswordVerificationResult result;
                try
                {
                    result = _hasher.VerifyHashedPassword(user, existingHash!, user.PasswordPlain);
                }
                catch (FormatException)
                {
                    result = PasswordVerificationResult.Failed;
                }

                if (result == PasswordVerificationResult.Failed)
                {
                    // PASSWORD in the env file was changed.
                    rehash = true;
                    doc.AccessFailedCount = 0;
                    doc.LockoutEnd = 0;
                    doc.SecurityStamp = NewStamp();
                }
            }

            if (rehash)
            {
                doc.PasswordHash = _hasher.HashPassword(user, user.PasswordPlain);
                doc.LegacySha256 = null;
                changed = true;
            }

            _verifiedSources[user.Id] = user;
        }
        else if (!string.IsNullOrEmpty(user.LegacySha256) && string.IsNullOrEmpty(doc.PasswordHash))
        {
            if (!string.Equals(doc.LegacySha256, user.LegacySha256, StringComparison.OrdinalIgnoreCase))
            {
                doc.LegacySha256 = user.LegacySha256;
                changed = true;
            }
        }

        if (changed)
        {
            doc.Updated = NowMs();
            _db.Credentials.Upsert(doc);
        }

        return doc;
    }

    private PasswordCheckResult SucceedLocked(CredentialDoc doc, bool changed)
    {
        if (doc.AccessFailedCount != 0 || doc.LockoutEnd != 0)
            changed = true;

        doc.AccessFailedCount = 0;
        doc.LockoutEnd = 0;

        if (changed)
        {
            doc.Updated = NowMs();
            _db.Credentials.Upsert(doc);
        }

        return PasswordCheckResult.Success;
    }

    private PasswordCheckResult FailLocked(CredentialDoc doc, long now)
    {
        doc.AccessFailedCount++;
        if (doc.AccessFailedCount >= _options.MaxFailedAccessAttempts)
        {
            doc.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(_options.LockoutMinutes).ToUnixTimeMilliseconds();
            doc.AccessFailedCount = 0;
        }

        doc.Updated = now;
        _db.Credentials.Upsert(doc);
        return doc.LockoutEnd > now ? PasswordCheckResult.LockedOut : PasswordCheckResult.Failed;
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N");
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
