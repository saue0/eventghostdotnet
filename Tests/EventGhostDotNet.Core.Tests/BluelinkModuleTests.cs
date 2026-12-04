using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.Bluelink;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class BluelinkModuleTests
{
    [Fact]
    public async Task L_action_ev_details_ajoute_token_et_vehicle_sans_journaliser_leurs_valeurs()
    {
        var secrets = new BluelinkSecretStore(Path.Combine(
            Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}"));
        await secrets.UpdateAsync("account", _ =>
            new BluelinkSecrets(
                "user@example.test", "password-secret", "client-secret", "stable-device",
                "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
        var handler = new StubHandler("""{"responseHeader":{"responseCode":0},"result":{"tripdetails":[{"distance":12.5}]}}""");
        await using var module = new BluelinkModule(new HttpClient(handler), secrets);
        var settings = JsonSerializer.Serialize(new
        {
            Name = "Hyundai",
            BaseUrl = "mybluelink.ca",
            ClientId = BluelinkModule.DefaultClientId,
            Offset = "-5",
            TimeoutSeconds = 30
        }, BluelinkJson.Options);
        var host = new Host();
        await module.StartupAsync(
            new PluginStartupData("BluelinkCanada", "account", settings, "account"),
            host, CancellationToken.None);

        await module.ExecuteActionAsync(
            new PluginActionData("GetEvTripDetails", "vehicle-1234", "account"),
            host, CancellationToken.None);

        Assert.Equal(
            "https://mybluelink.ca/tods/api/alerts/maintenance/evTripDetails",
            handler.RequestUri?.AbsoluteUri);
        Assert.Equal("access-secret", handler.Header("accessToken"));
        Assert.Equal("vehicle-1234", handler.Header("vehicleId"));
        Assert.Equal(12.5, Assert.IsType<JsonElement>(host.Result)
            .GetProperty("result").GetProperty("tripdetails")[0].GetProperty("distance").GetDouble());
        var joinedLogs = string.Join('\n', host.Logs);
        Assert.DoesNotContain("access-secret", joinedLogs);
        Assert.DoesNotContain("refresh-secret", joinedLogs);
        Assert.DoesNotContain("client-secret", joinedLogs);
        Assert.DoesNotContain("password-secret", joinedLogs);
    }

    private sealed class StubHandler(string responseBody) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public HttpRequestHeaders? Headers { get; private set; }

        public string? Header(string name) =>
            Headers!.TryGetValues(name, out var values) ? values.Single() : null;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Headers = request.Headers;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class Host : IPluginHost
    {
        public IPluginUserInterface UserInterface => throw new NotSupportedException();
        public List<string> Logs { get; } = [];
        public object? Result { get; set; }
        public void Log(string message) => Logs.Add(message);
        public void Log(string message, LogLevel level) => Logs.Add(message);
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
