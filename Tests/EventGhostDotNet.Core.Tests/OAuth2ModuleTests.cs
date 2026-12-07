using System.Net;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.OAuth2;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class OAuth2ModuleTests
{
    [Theory]
    [InlineData(true, "", "secret-test")]
    [InlineData(false, "", null)]
    [InlineData(true, "*****", "*****")]
    [InlineData(true, "nouveau-secret", "nouveau-secret")]
    public async Task Configuration_indique_un_secret_sans_le_transmettre_au_champ(
        bool stored, string replacement, string? expected)
    {
        using var directory = new TemporaryDirectory();
        var secrets = new ProtectedSecretStore(directory.Path);
        if (stored)
            await secrets.UpdateAsync("provider", _ => new OAuth2Secrets("secret-test", null, null, null));
        var settings = JsonSerializer.Serialize(new OAuth2Settings(
            "Test", "https://example.test/authorize", "https://example.test/token", "client", "read", 30),
            OAuth2Json.Options);
        var ui = new DialogUi(dialog =>
        {
            var field = dialog.Body.OfType<UiField>().Single(field => field.Key == "ClientSecret");
            Assert.Equal(UiFieldKind.Password, field.Kind);
            Assert.Equal(stored, field.HasStoredValue);
            Assert.Null(field.Value);
            var values = dialog.Body.OfType<UiField>().ToDictionary(field => field.Key, field => field.Value ?? "");
            values["ClientSecret"] = replacement;
            var result = new UiResult(values, new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
            Assert.Null(dialog.Validate!(result));
            return result;
        });
        await using var module = new OAuth2Module(new HttpClient(new TokenHandler()), secrets);

        var result = module.ConfigureStartup(
            new PluginStartupData("OAuth2Provider", "provider", settings, "provider"), new Host(ui));

        Assert.NotNull(result);
        Assert.DoesNotContain("secret-test", result.Value);
        Assert.Equal(expected, (await secrets.ReadAsync("provider"))?.ClientSecret);
    }

    [Fact]
    public async Task Le_refresh_token_est_stocke_dans_le_coffre_sans_etre_dans_le_resultat()
    {
        using var directory = new TemporaryDirectory();
        var secrets = new ProtectedSecretStore(directory.Path);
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
            new PluginActionData("GetAccessToken", "TokenNodeRed", "provider"),
            host, CancellationToken.None);

        var result = Assert.IsType<JsonElement>(host.Result);
        Assert.False(result.TryGetProperty("accessToken", out _));
        Assert.Equal("new-access-token", host.Secrets["TokenNodeRed"]);
        Assert.DoesNotContain("new-access-token", result.GetRawText());
        Assert.DoesNotContain(host.Messages, message => message.Contains("new-access-token"));
        Assert.Contains("grant_type=refresh_token", handler.RequestBody);
        Assert.DoesNotContain("client_secret", handler.RequestBody);
        Assert.Equal("Basic", handler.Authorization?.Scheme);
        Assert.Equal("client-id:client-secret", Encoding.UTF8.GetString(
            Convert.FromBase64String(handler.Authorization!.Parameter!)));
        var stored = await secrets.ReadAsync("provider");
        Assert.Equal("new-refresh-token", stored!.RefreshToken);
        host.Secrets["TokenNodeRed"] = "ancien";
        await module.ExecuteActionAsync(
            new PluginActionData("GetAccessToken", "TokenNodeRed", "provider"),
            host, CancellationToken.None);
        Assert.Equal("new-access-token", host.Secrets["TokenNodeRed"]);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Action_sans_nom_de_secret_echoue_avant_le_reseau()
    {
        using var directory = new TemporaryDirectory();
        var secrets = new ProtectedSecretStore(directory.Path);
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
        await module.StartupAsync(new PluginStartupData("OAuth2Provider", "provider", settings, "provider"),
            host, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => module.ExecuteActionAsync(
            new PluginActionData("GetAccessToken", "", "provider"), host, CancellationToken.None));
        Assert.Empty(handler.RequestBody);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"eg-oauth-{Guid.NewGuid():N}");

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class TokenHandler : HttpMessageHandler
    {
        public string RequestBody { get; private set; } = string.Empty;
        public int RequestCount { get; private set; }
        public System.Net.Http.Headers.AuthenticationHeaderValue? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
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

    private sealed class DialogUi(Func<UiDialog, UiResult?> show) : IPluginUserInterface
    {
        public UiResult? ShowDialog(UiDialog dialog) => show(dialog);
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }

    private sealed class Host(IPluginUserInterface? ui = null) : IPluginHost
    {
        public IPluginUserInterface UserInterface => ui ?? throw new NotSupportedException();
        public object? Result { get; set; }
        public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);
        public List<string> Messages { get; } = [];
        public void SetSecret(string name, string value) => Secrets[name] = value;
        public void Log(string message) => Messages.Add(message);
        public void Log(string message, LogLevel level) => Messages.Add(message);
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
