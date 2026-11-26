namespace Smallnotebooks.Auth;

// Converts plain PASSWORD values to Identity hashes at startup and creates
// lockout records. Legacy SHA-256 hashes are upgraded on the next login.
public sealed class CredentialSeeder : IHostedService
{
    private readonly Accounts _accounts;
    private readonly CredentialStore _credentials;
    private readonly ILogger<CredentialSeeder> _log;

    public CredentialSeeder(
        Accounts accounts,
        CredentialStore credentials,
        ILogger<CredentialSeeder> log)
    {
        _accounts = accounts;
        _credentials = credentials;
        _log = log;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var account in _accounts.Users)
        {
            try
            {
                _credentials.Ensure(account);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not prepare credentials for account {AccountId}.", account.Id);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
