using AspNetCoreRateLimit;
using Microsoft.Extensions.Options;

namespace Smallnotebooks.Auth;

// Rate limits must be keyed on the trusted client IP only. The default
// configuration can also read a client-supplied client-id header, which is
// unsafe for a public login endpoint.
public sealed class IpOnlyRateLimitConfiguration : RateLimitConfiguration
{
    public IpOnlyRateLimitConfiguration(
        IOptions<IpRateLimitOptions> ipOptions,
        IOptions<ClientRateLimitOptions> clientOptions)
        : base(ipOptions, clientOptions)
    {
    }

    public override void RegisterResolvers()
    {
        var realIpHeader = GetRealIp();
        if (!string.IsNullOrEmpty(realIpHeader))
            IpResolvers.Add(new IpHeaderResolveContributor(realIpHeader));

        IpResolvers.Add(new IpConnectionResolveContributor());
    }
}
