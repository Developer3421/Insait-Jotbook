namespace Smallnotebooks.Auth;

public sealed class AuthOptions
{
    public int MaxFailedAccessAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int CookieDays { get; set; } = 14;
    public int AbsoluteCookieDays { get; set; } = 30;
}
