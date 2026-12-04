using System.Text.Json;

namespace EventGhostDotNet.Plugins.Bluelink;

internal sealed record BluelinkSettings(
    string Name,
    string BaseUrl,
    string ClientId,
    string Offset,
    int TimeoutSeconds);

internal sealed record BluelinkSecrets(
    string Username,
    string Password,
    string ClientSecret,
    string DeviceId,
    string? AccessToken = null,
    string? RefreshToken = null,
    DateTimeOffset? ExpiresAt = null);

internal sealed record BluelinkTokenResult(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    bool HasRefreshToken);

internal static class BluelinkJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
