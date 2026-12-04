using System.Text.Json;

namespace EventGhostDotNet.Plugins.OAuth2;

internal sealed record OAuth2Settings(
    string Name,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string ClientId,
    string Scopes,
    int CallbackTimeoutSeconds);

internal sealed record OAuth2Secrets(
    string? ClientSecret,
    string? AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt);

internal sealed record OAuth2TokenResult(
    string AccessToken,
    string? TokenType,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt);

internal sealed class OAuth2ProtocolException(string code, string message)
    : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

internal static class OAuth2Json
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
