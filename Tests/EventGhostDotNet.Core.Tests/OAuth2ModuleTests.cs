using System.Net;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.OAuth2;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class OAuth2ModuleTests
{
    [Fact]
    public async Task Le_refresh_token_produit_un_resultat_structure()
    {
        var secrets = new ProtectedSecretStore(Path.Combine(
            Path.GetTempPath(), $"eg-oauth-{Guid.NewGuid():N}"));
        await secrets.UpdateAsync("provider", _ =>
            new OAuth2Secrets("client-secret", "expired", "refresh-token",
                DateTimeOffset.UtcNow.AddMinutes(-5)));
        var handler = new TokenHandler();
        await using var module = new OAuth2Module(new HttpClient(handler), secrets);
        var settings = JsonSerializer.Serialize(new
        {
            Name = "Test",
            AuthorizationEndpoint = "https://example.test/authorize",
            TokenEndpoint = "https://example.test/token",
            ClientId = "client-id",
            Scopes = "read",
            CallbackTimeoutSeconds = 30
        }, OAuth2Json.Options);
        var host = new Host();
        await module.StartupAsync(
            new PluginStartupData("OAuth2Provider", "provider", settings, "provider"),
            host, CancellationToken.None);

        await module.ExecuteActionAsync(
            new PluginActionData("GetAccessToken", string.Empty, "provider"),
            host, CancellationToken.None);

        var result = Assert.IsType<JsonElement>(host.Result);
        Assert.Equal("new-access-token", result.GetProperty("accessToken").GetString());
        Assert.Contains("grant_type=refresh_token", handler.RequestBody);
        Assert.DoesNotContain("client_secret", handler.RequestBody);
        Assert.Equal("Basic", handler.Authorization?.Scheme);
        Assert.Equal("client-id:client-secret", Encoding.UTF8.GetString(
            Convert.FromBase64String(handler.Authorization!.Parameter!)));
        var stored = await secrets.ReadAsync("provider");
        Assert.Equal("new-refresh-token", stored!.RefreshToken);
    }

    private sealed class TokenHandler : HttpMessageHandler
    {
        public string RequestBody { get; private set; } = string.Empty;
        public System.Net.Http.Headers.AuthenticationHeaderValue? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            Authorization = request.Headers.Authorization;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"access_token":"new-access-token","refresh_token":"new-refresh-token","expires_in":3600}""",
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class Host : IPluginHost
    {
        public IPluginUserInterface UserInterface => throw new NotSupportedException();
        public object? Result { get; set; }
        public void Log(string message) { }
        public void Log(string message, LogLevel level) { }
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
