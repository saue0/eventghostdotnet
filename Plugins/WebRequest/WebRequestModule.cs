using System.Globalization;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.WebRequest;

public sealed partial class WebRequestModule : IPlugin, IAsyncDisposable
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
        new(SendAction, "Envoyer une requête Web") { SupportsResultVariable = true }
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
                    UiFieldKind.Multiline, settings.Headers),
                new UiField("Body", "Corps de la requête (facultatif) :",
                    UiFieldKind.Multiline, settings.Body),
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
        settings = settings with
        {
            Url = host.ExpandTemplate(settings.Url),
            Headers = ExpandHeaderValues(settings.Headers, host),
            Body = host.ExpandTemplate(settings.Body)
        };
        var expandedError = ValidateSettings(settings);
        if (expandedError is not null)
            throw new InvalidOperationException(expandedError);
        using var request = BuildRequest(settings);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var endpoint = DescribeEndpoint(request.RequestUri!);
            var headerNames = request.Headers.Select(header => header.Key)
                .Concat(request.Content?.Headers.Select(header => header.Key) ?? []);
            var bodyLength = request.Content is null
                ? 0
                : (await request.Content.ReadAsByteArrayAsync(timeout.Token)).Length;
            host.Log($"WebRequest : {settings.Method} {endpoint} ; en-têtes " +
                     $"[{string.Join(", ", headerNames)}] ; corps {bodyLength} octet(s).",
                     LogLevel.Debug);
            using var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            var content = await response.Content.ReadAsStringAsync(timeout.Token);
            stopwatch.Stop();
            object body;
            try
            {
                using var json = JsonDocument.Parse(content);
                body = json.RootElement.Clone();
            }
            catch (JsonException)
            {
                body = content;
            }
            var headers = response.Headers.Concat(response.Content.Headers)
                .GroupBy(header => header.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.SelectMany(header => header.Value).ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            host.Result = JsonSerializer.SerializeToElement(new
            {
                code = (int)response.StatusCode,
                header = headers,
                body
            });
            host.Log($"Requête {settings.Method} {endpoint} terminée : {(int)response.StatusCode} " +
                     $"({response.StatusCode}).");
            host.Log($"WebRequest : réponse {(int)response.StatusCode} " +
                     $"({response.StatusCode}) en {stopwatch.ElapsedMilliseconds} ms ; " +
                     $"corps {content.Length} caractère(s).", LogLevel.Debug);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"La requête a retourné HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                    null, response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"La requête Web a dépassé le délai de {settings.TimeoutSeconds} secondes : " +
                $"{DescribeEndpoint(new Uri(settings.Url))}");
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

    private static string DescribeEndpoint(Uri uri) =>
        $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";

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
        var urlForValidation = TemplateTokenRegex().Replace(settings.Url, "value");
        if (!Uri.TryCreate(urlForValidation, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            var trimmed = settings.Url.Trim();
            var token = TemplateTokenRegex().Match(trimmed);
            if (token.Success && token.Index == 0 && token.Length == trimmed.Length)
                return null;
            return "Indiquez une URL absolue commençant par http:// ou https://.";
        }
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

    [GeneratedRegex(@"\{\{\s*\$eg\.[^{}]+?\s*\}\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TemplateTokenRegex();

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

    private static string ExpandHeaderValues(string headers, IPluginHost host) =>
        string.Join(Environment.NewLine, ParseHeaders(headers).Select(header =>
        {
            var value = host.ExpandSecretHeaderTemplate(header.Value);
            if (value.Contains('\r') || value.Contains('\n'))
                throw new InvalidOperationException("La valeur d'un en-tête HTTP ne peut pas contenir de saut de ligne.");
            return $"{header.Name}: {value}";
        }));
}
