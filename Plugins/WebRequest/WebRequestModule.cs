using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.WebRequest;

public sealed class WebRequestModule : IPlugin, IAsyncDisposable
{
    private const string SendAction = "Send";
    private const int DefaultTimeoutSeconds = 30;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly string[] SupportedMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    private readonly HttpClient _httpClient;

    private sealed record RequestSettings(
        string Method,
        string Url,
        string Headers,
        string Body,
        int TimeoutSeconds);

    public WebRequestModule() : this(new HttpClient())
    {
    }

    internal WebRequestModule(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public string Id => "WebRequest";
    public string Name => "Requête Web";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(SendAction, "Envoyer une requête Web")
    ];

    public PluginActionData? ConfigureAction(
        string actionId, PluginActionData? existing, IPluginHost host)
    {
        if (actionId != SendAction)
            throw new InvalidOperationException($"Action WebRequest inconnue : {actionId}");

        RequestSettings settings;
        try
        {
            settings = existing is null
                ? new RequestSettings("GET", "https://", string.Empty, string.Empty, DefaultTimeoutSeconds)
                : ReadSettings(existing.Value);
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage(
                $"La configuration de la requête est invalide.\n{exception.Message}", Name);
            return null;
        }

        var dialog = new UiDialog(
            existing is null ? "Configurer la requête Web" : "Modifier la requête Web",
            [
                new UiField("Method", "Méthode HTTP :", UiFieldKind.Choice, settings.Method,
                    SupportedMethods.Select(method => new UiChoice(method, method)).ToArray()),
                new UiField("Url", "URL (http:// ou https://) :", UiFieldKind.Text, settings.Url),
                new UiField("Headers", "En-têtes (un « Nom: valeur » par ligne) :",
                    UiFieldKind.Text, settings.Headers),
                new UiField("Body", "Corps de la requête (facultatif) :", UiFieldKind.Text, settings.Body),
                new UiField("Timeout", "Délai d'expiration (secondes) :", UiFieldKind.Integer,
                    settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture))
            ],
            existing is null ? "Ajouter" : "Enregistrer",
            ValidateDialog);

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var timeout = values.GetInteger("Timeout") ?? DefaultTimeoutSeconds;
        var updated = new RequestSettings(
            values.Get("Method")?.Trim().ToUpperInvariant() ?? "GET",
            values.Get("Url")?.Trim() ?? string.Empty,
            NormalizeHeaders(values.Get("Headers") ?? string.Empty),
            values.Get("Body") ?? string.Empty,
            timeout);
        return new PluginActionData(actionId, JsonSerializer.Serialize(updated), updated.Url);
    }

    public string DescribeAction(PluginActionData action)
    {
        if (action.ActionId != SendAction)
            throw new InvalidOperationException($"Action WebRequest inconnue : {action.ActionId}");
        var settings = ReadSettings(action.Value);
        return $"Requête Web {settings.Method} {settings.Url}";
    }

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (action.ActionId != SendAction)
            throw new InvalidOperationException($"Action WebRequest inconnue : {action.ActionId}");

        var settings = ReadSettings(action.Value);
        using var request = BuildRequest(settings);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));

        try
        {
            using var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            var content = await response.Content.ReadAsStringAsync(timeout.Token);
            host.Result = content;
            host.Log($"Requête {settings.Method} {settings.Url} terminée : {(int)response.StatusCode} " +
                     $"({response.StatusCode}).");
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"La requête a retourné HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                    null, response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"La requête Web a dépassé le délai de {settings.TimeoutSeconds} secondes : {settings.Url}");
        }
    }

    public Task ResetAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        _httpClient.Dispose();
        return ValueTask.CompletedTask;
    }

    internal static HttpRequestMessage BuildRequestFrom(
        string method, string url, string headers, string body, int timeoutSeconds)
    {
        var settings = new RequestSettings(method, url, headers, body, timeoutSeconds);
        var error = ValidateSettings(settings);
        if (error is not null)
            throw new InvalidOperationException(error);
        return BuildRequest(settings);
    }

    private static HttpRequestMessage BuildRequest(RequestSettings settings)
    {
        var request = new HttpRequestMessage(new HttpMethod(settings.Method), settings.Url);
        try
        {
            if (settings.Body.Length > 0)
                request.Content = new StringContent(settings.Body, Encoding.UTF8);

            foreach (var (name, value) in ParseHeaders(settings.Headers))
            {
                if (request.Headers.TryAddWithoutValidation(name, value))
                    continue;
                request.Content ??= new StringContent(string.Empty);
                if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    request.Content.Headers.ContentType = null;
                if (!request.Content.Headers.TryAddWithoutValidation(name, value))
                    throw new InvalidOperationException($"L'en-tête HTTP « {name} » n'est pas pris en charge.");
            }
            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private static RequestSettings ReadSettings(string? value)
    {
        var settings = JsonSerializer.Deserialize<RequestSettings>(value ?? string.Empty, JsonOptions)
            ?? throw new JsonException("La configuration de la requête Web est vide.");
        var error = ValidateSettings(settings);
        if (error is not null)
            throw new JsonException(error);
        return settings;
    }

    private static string? ValidateDialog(UiResult result)
    {
        var timeout = result.GetInteger("Timeout");
        var settings = new RequestSettings(
            result.Get("Method")?.Trim().ToUpperInvariant() ?? string.Empty,
            result.Get("Url")?.Trim() ?? string.Empty,
            result.Get("Headers") ?? string.Empty,
            result.Get("Body") ?? string.Empty,
            timeout ?? 0);
        return ValidateSettings(settings);
    }

    private static string? ValidateSettings(RequestSettings settings)
    {
        if (!SupportedMethods.Contains(settings.Method, StringComparer.OrdinalIgnoreCase))
            return "Choisissez une méthode HTTP valide.";
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return "Indiquez une URL absolue commençant par http:// ou https://.";
        if (settings.TimeoutSeconds is < 1 or > 300)
            return "Le délai d'expiration doit être compris entre 1 et 300 secondes.";
        try
        {
            foreach (var _ in ParseHeaders(settings.Headers))
            {
            }
        }
        catch (FormatException exception)
        {
            return exception.Message;
        }
        return null;
    }

    private static IReadOnlyList<(string Name, string Value)> ParseHeaders(string value)
    {
        var headers = new List<(string, string)>();
        using var reader = new StringReader(value);
        string? line;
        var lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var separator = line.IndexOf(':');
            if (separator <= 0 || string.IsNullOrWhiteSpace(line[..separator]) ||
                !IsValidHeaderName(line[..separator].Trim()))
                throw new FormatException($"L'en-tête de la ligne {lineNumber} doit utiliser le format « Nom: valeur ».");
            headers.Add((line[..separator].Trim(), line[(separator + 1)..].Trim()));
        }
        return headers;
    }

    private static bool IsValidHeaderName(string name) =>
        name.Length > 0 && name.All(character => character is >= '!' and <= '~' &&
            !":()<>@,;\\\"/[]?={} \t".Contains(character));

    private static string NormalizeHeaders(string value) =>
        string.Join(Environment.NewLine, ParseHeaders(value).Select(header => $"{header.Name}: {header.Value}"));
}
