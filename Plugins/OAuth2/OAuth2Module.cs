using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.OAuth2;

public sealed class OAuth2Module : IPlugin, IPluginInstanceProvider
{
    private const string GetAccessTokenAction = "GetAccessToken";
    private const string ConfigurationId = "OAuth2Provider";
    private readonly HttpClient _httpClient;
    private readonly ProtectedSecretStore _secrets;
    private readonly Dictionary<string, OAuth2Settings> _settings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new(StringComparer.Ordinal);

    public OAuth2Module() : this(new HttpClient(), new ProtectedSecretStore()) { }

    internal OAuth2Module(HttpClient httpClient, ProtectedSecretStore secrets)
    {
        _httpClient = httpClient;
        _secrets = secrets;
    }

    public string Id => "OAuth2";
    public string Name => "OAuth2";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
        [new(GetAccessTokenAction, "Obtenir un jeton OAuth2")];
    public bool HasStartupConfiguration => true;

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(), JsonSerializer.Serialize(
            new OAuth2Settings("Fournisseur", "https://", "https://", string.Empty, string.Empty, 300),
            OAuth2Json.Options), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        OAuth2Settings settings;
        try
        {
            settings = existing is null
                ? new OAuth2Settings("Fournisseur", "https://", "https://", string.Empty, string.Empty, 300)
                : JsonSerializer.Deserialize<OAuth2Settings>(existing.Value, OAuth2Json.Options)
                  ?? throw new JsonException("Configuration OAuth2 vide.");
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage($"Configuration OAuth2 invalide.\n{exception.Message}", Name);
            return null;
        }

        var existingSecret = existing is null
            ? null
            : _secrets.ReadAsync(existing.InstanceId).GetAwaiter().GetResult()?.ClientSecret;
        var dialog = new UiDialog(
            existing is null ? "Ajouter un fournisseur OAuth2" : "Modifier le fournisseur OAuth2",
            [
                new UiField("Name", "Nom :", UiFieldKind.Text, settings.Name),
                new UiField("AuthorizationEndpoint", "Point d'autorisation :", UiFieldKind.Text,
                    settings.AuthorizationEndpoint),
                new UiField("TokenEndpoint", "Point d'échange de jeton :", UiFieldKind.Text,
                    settings.TokenEndpoint),
                new UiField("ClientId", "Client ID :", UiFieldKind.Text, settings.ClientId),
                new UiField("ClientSecret",
                    string.IsNullOrEmpty(existingSecret)
                        ? "Client secret (facultatif) :"
                        : "Client secret (***** = enregistré ; vide = conserver) :",
                    UiFieldKind.Password)
                {
                    HasStoredValue = !string.IsNullOrEmpty(existingSecret)
                },
                new UiField("Scopes", "Scopes séparés par des espaces :", UiFieldKind.Text, settings.Scopes),
                new UiField("Timeout", "Délai du callback (secondes) :", UiFieldKind.Integer,
                    settings.CallbackTimeoutSeconds.ToString())
            ],
            existing is null ? "Ajouter" : "Enregistrer",
            ValidateSettings);

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;
        var instanceId = existing?.InstanceId ?? Guid.NewGuid().ToString();
        var secret = values.Get("ClientSecret");
        if (!string.IsNullOrWhiteSpace(secret))
            _secrets.UpdateAsync(instanceId, old =>
                (old ?? new OAuth2Secrets(null, null, null, null)) with { ClientSecret = secret }).GetAwaiter().GetResult();

        var updated = new OAuth2Settings(
            values.Get("Name")?.Trim() ?? string.Empty,
            values.Get("AuthorizationEndpoint")?.Trim() ?? string.Empty,
            values.Get("TokenEndpoint")?.Trim() ?? string.Empty,
            values.Get("ClientId")?.Trim() ?? string.Empty,
            values.Get("Scopes")?.Trim() ?? string.Empty,
            Math.Clamp(values.GetInteger("Timeout") ?? 300, 30, 900));
        return new PluginStartupData(ConfigurationId, instanceId,
            JsonSerializer.Serialize(updated, OAuth2Json.Options), instanceId);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            var settings = ReadSettings(configuration);
            return $"{Name} — {settings.Name}";
        }
        catch (JsonException)
        {
            return $"{Name} — configuration invalide";
        }
    }

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = ReadSettings(configuration);
        if (!_settings.TryAdd(configuration.InstanceId, settings))
            throw new InvalidOperationException($"Le fournisseur OAuth2 « {settings.Name} » est déjà démarré.");
        host.Log($"OAuth2 « {settings.Name} » prêt.");
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host) =>
        throw new InvalidOperationException("Sélectionnez un fournisseur OAuth2 pour cette action.");

    public string DescribeAction(PluginActionData action)
    {
        var name = _settings.TryGetValue(action.Target, out var settings) ? settings.Name : "fournisseur absent";
        return $"OAuth2 — obtenir le jeton « {name} » vers le secret « {action.Value} »";
    }

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (action.ActionId != GetAccessTokenAction)
            throw new InvalidOperationException($"Action OAuth2 inconnue : {action.ActionId}");
        if (!_settings.TryGetValue(action.Target, out var settings))
            throw new InvalidOperationException("Le fournisseur OAuth2 de cette action n'est pas démarré.");
        if (!SecretName.IsValid(action.Value))
            throw new InvalidOperationException("Configurez un nom de secret valide dans l'action OAuth2.");

        var gate = _tokenLocks.GetOrAdd(action.Target, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        OAuth2TokenResult token;
        try
        {
            token = await GetTokenAsync(action.Target, settings, host, cancellationToken);
            host.SetSecret(action.Value, token.AccessToken);
        }
        finally
        {
            gate.Release();
        }
        host.Result = JsonSerializer.SerializeToElement(new
        {
            token.TokenType,
            token.ExpiresAt
        }, OAuth2Json.Options);
        var remaining = token.ExpiresAt is { } expiresAt
            ? $"{Math.Max(0, (expiresAt - DateTimeOffset.UtcNow).TotalSeconds):0} s"
            : "inconnue";
        host.Log($"OAuth2 « {settings.Name} » : jeton {token.TokenType ?? "inconnu"} reçu, " +
                 $"expiration dans {remaining}, refresh token " +
                 $"{(string.IsNullOrWhiteSpace(token.RefreshToken) ? "absent" : "présent")}.",
            LogLevel.Debug);
        host.Log($"Jeton OAuth2 « {settings.Name} » obtenu.");
    }

    public bool IsInstanceConfiguration(string actionId) => actionId == ConfigurationId;
    public bool RequiresInstance(string actionId) => actionId == GetAccessTokenAction;
    public string GetInstanceName(PluginActionData configuration) =>
        ReadSettings(configuration.Value).Name;
    public bool MatchesInstance(PluginActionData action, PluginActionData configuration) =>
        string.IsNullOrWhiteSpace(action.Target) ||
        string.Equals(action.Target, configuration.Target, StringComparison.Ordinal);
    public PluginActionData BindInstance(PluginActionData action, PluginActionData configuration) =>
        action with { Target = configuration.Target };
    public PluginActionData? ConfigureInstanceAction(
        string actionId, PluginActionData? existing, PluginActionData configuration, IPluginHost host)
    {
        if (actionId != GetAccessTokenAction)
            throw new InvalidOperationException($"Action OAuth2 inconnue : {actionId}");
        var dialog = new UiDialog("Secret du jeton OAuth2",
            [
                new UiText("Le jeton remplace le secret portant ce nom à chaque exécution."),
                new UiField("Secret", "Nom du secret :", UiFieldKind.Text, existing?.Value)
            ],
            "Enregistrer",
            values => SecretName.IsValid(values.Get("Secret"))
                ? null
                : "Le nom doit commencer par une lettre ou « _ » et contenir seulement des lettres, des chiffres ou « _ ».");
        var values = host.UserInterface.ShowDialog(dialog);
        return values is null ? null : new PluginActionData(actionId, values.Get("Secret")!, configuration.Target);
    }

    public Task ResetAsync()
    {
        _settings.Clear();
        _tokenLocks.Clear();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _httpClient.Dispose();
    }

    private async Task<OAuth2TokenResult> GetTokenAsync(
        string instanceId, OAuth2Settings settings, IPluginHost host, CancellationToken cancellationToken)
    {
        var secrets = await _secrets.ReadAsync(instanceId) ?? new OAuth2Secrets(null, null, null, null);
        if (!string.IsNullOrWhiteSpace(secrets.AccessToken) &&
            secrets.ExpiresAt is { } expiresAt &&
            expiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            host.Log($"OAuth2 « {settings.Name} » : jeton en cache valide jusqu'au " +
                     $"{expiresAt:O}.", LogLevel.Debug);
            return new OAuth2TokenResult(secrets.AccessToken, "Bearer", secrets.RefreshToken, secrets.ExpiresAt);
        }

        OAuth2TokenResult token;
        if (!string.IsNullOrWhiteSpace(secrets.RefreshToken))
        {
            try
            {
                host.Log($"OAuth2 « {settings.Name} » : renouvellement du jeton.", LogLevel.Debug);
                token = await RequestTokenAsync(settings, secrets, host, new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = secrets.RefreshToken
                }, cancellationToken);
            }
            catch (OAuth2ProtocolException exception)
                when (exception.Code is "invalid_grant" or "invalid_token")
            {
                host.Log($"OAuth2 « {settings.Name} » : refresh token refusé ({exception.Code}), " +
                         "nouvelle autorisation requise.", LogLevel.Debug);
                token = await AuthorizeAsync(settings, secrets, host, cancellationToken);
            }
        }
        else
        {
            token = await AuthorizeAsync(settings, secrets, host, cancellationToken);
        }

        await _secrets.UpdateAsync(instanceId, old =>
            (old ?? secrets) with
            {
                AccessToken = token.AccessToken,
                RefreshToken = token.RefreshToken ?? old?.RefreshToken ?? secrets.RefreshToken,
                ExpiresAt = token.ExpiresAt
            });
        return token;
    }

    private async Task<OAuth2TokenResult> AuthorizeAsync(
        OAuth2Settings settings, OAuth2Secrets secrets, IPluginHost host,
        CancellationToken cancellationToken)
    {
        var state = UrlToken();
        var verifier = UrlToken(32);
        var challenge = UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        await using var callback = LoopbackCallback.Start();
        var authorization = new UriBuilder(settings.AuthorizationEndpoint);
        authorization.Query = QueryString(
            ("response_type", "code"),
            ("client_id", settings.ClientId),
            ("redirect_uri", callback.RedirectUri.AbsoluteUri),
            ("scope", settings.Scopes),
            ("state", state),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"));
        host.Log($"OAuth2 « {settings.Name} » : ouverture du navigateur vers " +
                 $"{DescribeEndpoint(authorization.Uri)} ; callback loopback sur le port " +
                 $"{callback.RedirectUri.Port}.", LogLevel.Debug);
        Process.Start(new ProcessStartInfo(authorization.Uri.AbsoluteUri) { UseShellExecute = true });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.CallbackTimeoutSeconds));
        IReadOnlyDictionary<string, string> response;
        try
        {
            response = await callback.WaitForCallbackAsync(timeout.Token);
            host.Log($"OAuth2 « {settings.Name} » : callback reçu sans données sensibles enregistrées.",
                LogLevel.Debug);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Le callback OAuth2 « {settings.Name} » n'a pas été reçu dans le délai.");
        }
        if (!response.TryGetValue("state", out var returnedState) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(returnedState)))
            throw new InvalidOperationException("Le paramètre state du callback OAuth2 est invalide.");
        if (response.TryGetValue("error", out var error))
            throw new InvalidOperationException($"Autorisation OAuth2 refusée : {error}.");
        if (!response.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            throw new InvalidOperationException("Le callback OAuth2 ne contient pas de code d'autorisation.");

        return await RequestTokenAsync(settings, secrets, host, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = callback.RedirectUri.AbsoluteUri,
            ["code_verifier"] = verifier
        }, cancellationToken);
    }

    private async Task<OAuth2TokenResult> RequestTokenAsync(
        OAuth2Settings settings, OAuth2Secrets secrets, IPluginHost host,
        Dictionary<string, string> grant, CancellationToken cancellationToken)
    {
        var grantType = grant.TryGetValue("grant_type", out var value) ? value : "inconnu";
        grant["client_id"] = settings.ClientId;
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(grant)
        };
        if (!string.IsNullOrWhiteSpace(secrets.ClientSecret))
        {
            var credentials = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{settings.ClientId}:{secrets.ClientSecret}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
        var stopwatch = Stopwatch.StartNew();
        host.Log($"OAuth2 « {settings.Name} » : POST {DescribeEndpoint(request.RequestUri!)} ; " +
                 $"grant={grantType}, authentification client=" +
                 $"{(request.Headers.Authorization is null ? "none" : "client_secret_basic")}.",
            LogLevel.Debug);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        stopwatch.Stop();
        host.Log($"OAuth2 « {settings.Name} » : réponse du point de jeton " +
                 $"{(int)response.StatusCode} {response.ReasonPhrase} en " +
                 $"{stopwatch.ElapsedMilliseconds} ms ; corps {body.Length} caractère(s).",
            LogLevel.Debug);
        if (!response.IsSuccessStatusCode)
        {
            var protocolError = ReadProtocolError(body);
            if (protocolError is not null)
                throw protocolError;
            throw new HttpRequestException(
                $"Le serveur OAuth2 a retourné HTTP {(int)response.StatusCode}.",
                null, response.StatusCode);
        }

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.TryGetProperty("error", out var error))
        {
            var code = error.GetString() ?? "unknown_error";
            var description = root.TryGetProperty("error_description", out var detail)
                ? detail.GetString()
                : null;
            throw new OAuth2ProtocolException(code,
                string.IsNullOrWhiteSpace(description)
                    ? $"Erreur OAuth2 : {code}."
                    : $"Erreur OAuth2 : {code} ({description}).");
        }
        if (!root.TryGetProperty("access_token", out var accessTokenElement) ||
            string.IsNullOrWhiteSpace(accessTokenElement.GetString()))
            throw new InvalidOperationException("La réponse OAuth2 ne contient pas de access_token.");
        var expiresAt = root.TryGetProperty("expires_in", out var expiresElement) &&
                        expiresElement.TryGetInt64(out var expiresIn)
            ? DateTimeOffset.UtcNow.AddSeconds(expiresIn)
            : (DateTimeOffset?)null;
        return new OAuth2TokenResult(
            accessTokenElement.GetString()!,
            root.TryGetProperty("token_type", out var tokenType) ? tokenType.GetString() : null,
            root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
            expiresAt);
    }

    private static OAuth2Settings ReadSettings(PluginStartupData configuration) =>
        JsonSerializer.Deserialize<OAuth2Settings>(configuration.Value, OAuth2Json.Options)
        ?? throw new JsonException("Configuration OAuth2 vide.");

    private static OAuth2Settings ReadSettings(string value) =>
        JsonSerializer.Deserialize<OAuth2Settings>(value, OAuth2Json.Options)
        ?? throw new JsonException("Configuration OAuth2 vide.");

    private static string DescribeEndpoint(Uri uri) =>
        $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";

    private static string? ValidateSettings(UiResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Get("Name")))
            return "Le nom du fournisseur est obligatoire.";
        if (!Uri.TryCreate(result.Get("AuthorizationEndpoint"), UriKind.Absolute, out var authorization) ||
            authorization.Scheme != Uri.UriSchemeHttps)
            return "Le point d'autorisation doit être une URL HTTPS.";
        if (!Uri.TryCreate(result.Get("TokenEndpoint"), UriKind.Absolute, out var token) ||
            token.Scheme != Uri.UriSchemeHttps)
            return "Le point d'échange de jeton doit être une URL HTTPS.";
        if (string.IsNullOrWhiteSpace(result.Get("ClientId")))
            return "Le Client ID est obligatoire.";
        var timeout = result.GetInteger("Timeout");
        return timeout is < 30 or > 900 ? "Le délai du callback doit être compris entre 30 et 900 secondes." : null;
    }

    private static string QueryString(params (string Key, string Value)[] values) =>
        string.Join("&", values.Select(item =>
            $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value)}"));

    private static OAuth2ProtocolException? ReadProtocolError(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("error", out var error) ||
                string.IsNullOrWhiteSpace(error.GetString()))
                return null;
            var code = error.GetString()!;
            var description = json.RootElement.TryGetProperty("error_description", out var detail)
                ? detail.GetString()
                : null;
            return new OAuth2ProtocolException(code,
                string.IsNullOrWhiteSpace(description)
                    ? $"Erreur OAuth2 : {code}."
                    : $"Erreur OAuth2 : {code} ({description}).");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string UrlToken(int length = 32) =>
        UrlEncode(RandomNumberGenerator.GetBytes(length));

    private static string UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
