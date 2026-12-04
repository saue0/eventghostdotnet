using System.Net;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.WebRequest;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class WebRequestModuleTests
{
    [Fact]
    public async Task BuildRequest_transmet_methode_entetes_et_corps()
    {
        using var request = WebRequestModule.BuildRequestFrom(
            "POST", "https://example.test/api",
            "Authorization: Bearer token\r\nX-Trace: 42\r\nContent-Type: application/json",
            "{\"actif\":true}", 30);

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://example.test/api", request.RequestUri!.ToString());
        Assert.Equal("Bearer token", request.Headers.GetValues("Authorization").Single());
        Assert.Equal("42", request.Headers.GetValues("X-Trace").Single());
        Assert.Equal("{\"actif\":true}", await request.Content!.ReadAsStringAsync());
        Assert.Equal("application/json", request.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Execute_retourne_le_corps_et_refuse_un_statut_erreur()
    {
        var handler = new StubHandler(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("introuvable", Encoding.UTF8)
        });
        await using var module = new WebRequestModule(new HttpClient(handler));
        var value = """{"Method":"GET","Url":"https://example.test/missing","Headers":"","Body":"","TimeoutSeconds":30}""";
        var host = new Host();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            module.ExecuteActionAsync(new PluginActionData("Send", value, "https://example.test/missing"),
                host, CancellationToken.None));

        Assert.Equal("introuvable", host.Result);
        Assert.Contains(host.LogMessages, message => message.Contains("404"));
    }

    [Fact]
    public async Task Execute_convertit_une_reponse_json_en_resultat_structure()
    {
        var handler = new StubHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"user":{"name":"Alice"},"active":true}""",
                Encoding.UTF8, "application/json")
        });
        await using var module = new WebRequestModule(new HttpClient(handler));
        var value = """{"Method":"GET","Url":"https://example.test/user","Headers":"","Body":"","TimeoutSeconds":30}""";
        var host = new Host();

        await module.ExecuteActionAsync(new PluginActionData("Send", value, "https://example.test/user"),
            host, CancellationToken.None);

        var result = Assert.IsType<JsonElement>(host.Result);
        Assert.Equal("Alice", result.GetProperty("user").GetProperty("name").GetString());
        Assert.True(result.GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Execute_developpe_le_jeton_dans_les_en_tetes()
    {
        HttpRequestMessage? sent = null;
        var handler = new StubHandler(new HttpResponseMessage(HttpStatusCode.OK), request =>
            sent = request);
        await using var module = new WebRequestModule(new HttpClient(handler));
        var value = """{"Method":"GET","Url":"https://example.test/me","Headers":"Authorization: Bearer {{$eg.result.accessToken}}","Body":"","TimeoutSeconds":30}""";
        var host = new Host { Expand = template => template.Replace(
            "{{$eg.result.accessToken}}", "secret-token", StringComparison.Ordinal) };

        await module.ExecuteActionAsync(new PluginActionData("Send", value, "https://example.test/me"),
            host, CancellationToken.None);

        Assert.Equal("Bearer secret-token", sent!.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task Execute_developpe_une_url_complete()
    {
        HttpRequestMessage? sent = null;
        var handler = new StubHandler(new HttpResponseMessage(HttpStatusCode.OK), request =>
            sent = request);
        await using var module = new WebRequestModule(new HttpClient(handler));
        var value = """{"Method":"GET","Url":"{{$eg.result.url}}","Headers":"","Body":"","TimeoutSeconds":30}""";
        var host = new Host { Expand = _ => "https://example.test/from-result" };

        await module.ExecuteActionAsync(new PluginActionData("Send", value, string.Empty),
            host, CancellationToken.None);

        Assert.Equal("https://example.test/from-result", sent!.RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("ftp://example.test", 30, "")]
    [InlineData("https://example.test", 0, "")]
    [InlineData("https://example.test", 30, "Authorization")]
    public void BuildRequest_refuse_une_configuration_invalide(string url, int timeout, string headers)
    {
        Assert.Throws<InvalidOperationException>(
            () => WebRequestModule.BuildRequestFrom("GET", url, headers, string.Empty, timeout));
    }

    [Fact]
    public void Configuration_refuse_un_entete_invalide()
    {
        var ui = new CaptureUi();
        var module = new WebRequestModule();
        module.ConfigureAction("Send", null, new Host(ui));
        var result = new UiResult(
            new Dictionary<string, string>
            {
                ["Method"] = "GET",
                ["Url"] = "https://example.test",
                ["Headers"] = "SansSeparateur",
                ["Body"] = "",
                ["Timeout"] = "30"
            },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());

        Assert.Contains("Nom: valeur", ui.Dialog!.Validate!(result));
    }

    private sealed class StubHandler(
        HttpResponseMessage response, Action<HttpRequestMessage>? onRequest = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest?.Invoke(request);
            return Task.FromResult(response);
        }
    }

    private sealed class CaptureUi : IPluginUserInterface
    {
        public UiDialog? Dialog { get; private set; }
        public UiResult? ShowDialog(UiDialog dialog) { Dialog = dialog; return null; }
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }

    private sealed class Host(IPluginUserInterface? ui = null) : IPluginHost
    {
        public IPluginUserInterface UserInterface => ui ?? new CaptureUi();
        public List<string> LogMessages { get; } = [];
        public object? Result { get; set; }
        public Func<string, string>? Expand { get; init; }
        public string ExpandTemplate(string template) => Expand?.Invoke(template) ?? template;
        public void Log(string message) => LogMessages.Add(message);
        public void Log(string message, LogLevel level) => LogMessages.Add(message);
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
