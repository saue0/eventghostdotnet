using EventGhostDotNet.Plugins.Shared;
using System.Security.Cryptography;
using System.Text;

namespace EventGhostDotNet.Plugins.Bluelink;

internal sealed class BluelinkSecretStore
{
    private static readonly byte[] Entropy =
        "EventGhostDotNet.Bluelink.v1"u8.ToArray();
    private readonly ProtectedJsonStore<BluelinkSecrets> _store;
    private readonly ProtectedJsonStore<BluelinkRateLimit> _rateLimits;

    public BluelinkSecretStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EventGhostDotNet", "secrets", "bluelink"))
    {
    }

    internal BluelinkSecretStore(string directory)
    {
        _store = new ProtectedJsonStore<BluelinkSecrets>(directory, Entropy);
        _rateLimits = new ProtectedJsonStore<BluelinkRateLimit>(Path.Combine(directory, "rate-limits"), Entropy);
    }

    public Task<BluelinkSecrets?> ReadAsync(string instanceId) => _store.ReadAsync(instanceId);

    public Task<BluelinkSecrets?> UpdateAsync(
        string instanceId, Func<BluelinkSecrets?, BluelinkSecrets?> update) =>
        _store.UpdateAsync(instanceId, update);

    public Task<BluelinkRateLimit?> ReadRateLimitAsync(string authority) =>
        _rateLimits.ReadAsync(RateLimitKey(authority));

    public Task<BluelinkRateLimit?> UpdateRateLimitAsync(string authority, DateTimeOffset retryAt) =>
        _rateLimits.UpdateAsync(RateLimitKey(authority), existing =>
            existing is not null && existing.RetryAt > retryAt ? existing : new BluelinkRateLimit(retryAt));

    private static string RateLimitKey(string authority) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(authority.ToLowerInvariant())));
}

internal sealed record BluelinkRateLimit(DateTimeOffset RetryAt);
