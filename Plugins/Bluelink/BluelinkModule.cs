using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Bluelink;

public sealed class BluelinkModule : IPlugin, IPluginInstanceProvider
{
    internal const string DefaultClientId = "HATAHSPACA0232141ED9722C67715A0B";
    internal const string DefaultClientSecret = "CLISCR01AHSPA";
    private const string ConfigurationId = "BluelinkCanada";
    private const string GetTokenAction = "GetAccessToken";
    private const string GetVehiclesAction = "GetVehicles";
    private const string GetVehicleStatusAction = "GetVehicleStatus";
    private const string GetEvTripDetailsAction = "GetEvTripDetails";
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromMinutes(1);
    private HttpClient _httpClient;
    private readonly Func<HttpClient>? _httpClientFactory;
    private bool _ownsHttpClient;
    private readonly BluelinkSecretStore _secrets;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, BluelinkSettings> _settings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RequestLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> RetryTimes = new(StringComparer.OrdinalIgnoreCase);

    public BluelinkModule()
        : this(CreateHttpClient(), new BluelinkSecretStore(), null, null, ownsHttpClient: true) { }

    internal BluelinkModule(
        HttpClient httpClient, BluelinkSecretStore secrets, TimeProvider? clock = null,
        Func<HttpClient>? httpClientFactory = null)
        : this(httpClient, secrets, clock, httpClientFactory, ownsHttpClient: false) { }

    private BluelinkModule(
        HttpClient httpClient, BluelinkSecretStore secrets, TimeProvider? clock,
        Func<HttpClient>? httpClientFactory, bool ownsHttpClient)
    {
        _httpClient = httpClient;
        _secrets = secrets;
        _clock = clock ?? TimeProvider.System;
        _httpClientFactory = httpClientFactory;
        _ownsHttpClient = ownsHttpClient;
    }

    public string Id => "BluelinkCanada";
    public string Name => "Bluelink Canada";
    public bool HasStartupConfiguration => true;
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(GetTokenAction, "Obtenir un jeton Bluelink"),
        new(GetVehiclesAction, "Bluelink — lister les véhicules") { SupportsResultVariable = true },
        new(GetVehicleStatusAction, "Bluelink — obtenir l'état du véhicule") { SupportsResultVariable = true },
        new(GetEvTripDetailsAction, "Bluelink — obtenir les détails de trajets EV") { SupportsResultVariable = true }
    ];

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(DefaultSettings(), BluelinkJson.Options), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        var settings = ReadSettings(existing?.Value);
        var existingSecrets = existing is null
            ? null
            : _secrets.ReadAsync(existing.InstanceId).GetAwaiter().GetResult();
        var dialog = new UiDialog(
            existing is null ? "Ajouter un compte Bluelink" : "Modifier le compte Bluelink",
            [
                new UiField("Name", "Nom :", UiFieldKind.Text, settings.Name),
                new UiField("BaseUrl", "Serveur :", UiFieldKind.Text, settings.BaseUrl),
                new UiField("ClientId", "Client ID :", UiFieldKind.Text, settings.ClientId),
                new UiField("ClientSecret",
                    string.IsNullOrEmpty(existingSecrets?.ClientSecret)
                        ? "Client secret (vide = valeur intégrée) :"
                        : "Client secret (***** = enregistré ; vide = conserver) :",
                    UiFieldKind.Password) { HasStoredValue = !string.IsNullOrEmpty(existingSecrets?.ClientSecret) },
                new UiField("Username", "Courriel (vide = conserver) :", UiFieldKind.Text,
                    existingSecrets?.Username),
                new UiField("Password",
                    string.IsNullOrEmpty(existingSecrets?.Password)
                        ? "Mot de passe :"
                        : "Mot de passe (***** = enregistré ; vide = conserver) :",
                    UiFieldKind.Password)
                {
                    HasStoredValue = !string.IsNullOrEmpty(existingSecrets?.Password)
                },
                new UiField("Offset", "Décalage UTC du compte (-5, -4, etc.) :", UiFieldKind.Text,
                    settings.Offset),
                new UiField("Timeout", "Délai HTTP (secondes) :", UiFieldKind.Integer,
                    settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture))
            ], existing is null ? "Ajouter" : "Enregistrer",
            result => ValidateDialog(result, existingSecrets));
        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var instanceId = existing?.InstanceId ?? Guid.NewGuid().ToString();
        var username = values.Get("Username")?.Trim();
        var password = values.Get("Password");
        var clientSecret = values.Get("ClientSecret");
        if (string.IsNullOrWhiteSpace(username) && existingSecrets is not null)
            username = existingSecrets.Username;
        if (string.IsNullOrWhiteSpace(password) && existingSecrets is not null)
            password = existingSecrets.Password;
        if (string.IsNullOrWhiteSpace(clientSecret))
            clientSecret = existingSecrets?.ClientSecret ?? DefaultClientSecret;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Le courriel et le mot de passe Bluelink sont obligatoires.");
        var updated = new BluelinkSettings(
            values.Get("Name")?.Trim() ?? string.Empty,
            NormalizeBaseUrl(values.Get("BaseUrl") ?? string.Empty),
            values.Get("ClientId")?.Trim() ?? string.Empty,
            values.Get("Offset")?.Trim() ?? "-5",
            values.GetInteger("Timeout") ?? 30);
        _secrets.UpdateAsync(instanceId, old =>
        {
            var credentialsChanged = old is not null &&
                (!string.Equals(old.Username, username, StringComparison.Ordinal) ||
                 !string.Equals(old.Password, password, StringComparison.Ordinal) ||
                 !string.Equals(old.ClientSecret, clientSecret, StringComparison.Ordinal) ||
                 !string.Equals(settings.BaseUrl, updated.BaseUrl, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(settings.ClientId, updated.ClientId, StringComparison.Ordinal));
            var secrets = (old ?? new BluelinkSecrets(
                username!, password!, clientSecret!, NewDeviceId())) with
            {
                Username = username!,
                Password = password!,
                ClientSecret = clientSecret!
            };
            return credentialsChanged
                ? secrets with { AccessToken = null, RefreshToken = null, ExpiresAt = null }
                : secrets;
        }).GetAwaiter().GetResult();

        return new PluginStartupData(ConfigurationId, instanceId,
            JsonSerializer.Serialize(updated, BluelinkJson.Options), instanceId);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            return $"{Name} — {ReadSettings(configuration.Value).Name}";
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
        var settings = ReadSettings(configuration.Value);
        if (!_settings.TryAdd(configuration.InstanceId, settings))
            throw new InvalidOperationException($"Le compte Bluelink « {settings.Name} » est déjà démarré.");
        host.Log($"Bluelink « {settings.Name} » prêt.", LogLevel.Debug);
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host) =>
        throw new InvalidOperationException("Sélectionnez un compte Bluelink pour cette action.");

    public string DescribeAction(PluginActionData action) => action.ActionId switch
    {
        GetTokenAction => $"Bluelink — obtenir le jeton « {DescribeAccount(action.Target)} »",
        GetVehiclesAction => $"Bluelink — lister les véhicules « {DescribeAccount(action.Target)} »",
        GetVehicleStatusAction =>
            $"Bluelink — état du véhicule « {DescribeAccount(action.Target)} » (véhicule {MaskIdentifier(action.Value)})",
        GetEvTripDetailsAction =>
            $"Bluelink — détails EV « {DescribeAccount(action.Target)} » (véhicule {MaskIdentifier(action.Value)})",
        _ => throw new InvalidOperationException($"Action Bluelink inconnue : {action.ActionId}")
    };

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (!_settings.TryGetValue(action.Target, out var settings))
            throw new InvalidOperationException("Le compte Bluelink de cette action n'est pas démarré.");

        var requiresVehicle = action.ActionId is GetVehicleStatusAction or GetEvTripDetailsAction;
        var vehicleId = requiresVehicle
            ? ExpandVehicleId(action.Value, host)
            : string.Empty;

        var gate = _tokenLocks.GetOrAdd(action.Target, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        BluelinkTokenResult token;
        try
        {
            token = await GetTokenAsync(action.Target, settings, host, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
        if (action.ActionId == GetTokenAction)
        {
            host.Result = JsonSerializer.SerializeToElement(new
            {
                token.AccessToken,
                token.ExpiresAt,
                TokenType = "Bearer"
            }, BluelinkJson.Options);
            host.Log($"Jeton Bluelink « {settings.Name} » obtenu.");
            return;
        }

        if (action.ActionId == GetVehiclesAction)
        {
            var vehicleSecrets = await _secrets.ReadAsync(action.Target)
                ?? throw new InvalidOperationException("Les identifiants Bluelink ne sont pas configurés.");
            host.Result = await PostAsync(settings, vehicleSecrets, "vhcllst",
                body: null, host, cancellationToken, token.AccessToken);
            host.Log($"Liste des véhicules Bluelink « {settings.Name} » récupérée.");
            return;
        }

        if (!requiresVehicle)
            throw new InvalidOperationException($"Action Bluelink inconnue : {action.ActionId}");
        var secrets = await _secrets.ReadAsync(action.Target)
            ?? throw new InvalidOperationException("Les identifiants Bluelink ne sont pas configurés.");
        if (string.IsNullOrWhiteSpace(vehicleId))
        {
            var vehicles = await PostAsync(settings, secrets, "vhcllst",
                body: null, host, cancellationToken, token.AccessToken);
            ThrowIfFailed(vehicles);
            vehicleId = SelectSingleVehicleId(vehicles);
            host.Log($"Bluelink « {settings.Name} » : véhicule unique sélectionné automatiquement.",
                LogLevel.Debug);
        }
        var endpoint = action.ActionId == GetVehicleStatusAction
            ? "lstvhclsts"
            : "alerts/maintenance/evTripDetails";
        var response = await PostAsync(settings, secrets, endpoint,
            body: null, host, cancellationToken, token.AccessToken, vehicleId);
        ThrowIfFailed(response, action.ActionId == GetEvTripDetailsAction);
        host.Result = response;
        if (action.ActionId == GetVehicleStatusAction)
            host.Log($"État du véhicule Bluelink « {settings.Name} » récupéré.");
        else
            host.Log($"Détails EV Bluelink « {settings.Name} » récupérés " +
                     $"({GetTripCount(response)} trajet(s)).");
    }

    public bool IsInstanceConfiguration(string actionId) => actionId == ConfigurationId;
    public bool RequiresInstance(string actionId) =>
        actionId is GetTokenAction or GetVehiclesAction or GetVehicleStatusAction or GetEvTripDetailsAction;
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
        if (actionId is GetTokenAction or GetVehiclesAction)
            return new PluginActionData(actionId, string.Empty, configuration.Target);
        if (actionId is not (GetVehicleStatusAction or GetEvTripDetailsAction))
            throw new InvalidOperationException($"Action Bluelink inconnue : {actionId}");
        var title = actionId == GetVehicleStatusAction
            ? "Bluelink — état du véhicule"
            : "Bluelink — détails de trajets EV";
        var dialog = new UiDialog(title,
            [
                new UiText("L'identifiant interne du véhicule est disponible dans la réponse de vhcllst."),
                new UiField("VehicleId", "Vehicle ID (vide = seul véhicule) :", UiFieldKind.Text,
                    existing?.Value)
            ], "Enregistrer");
        var values = host.UserInterface.ShowDialog(dialog);
        return values is null
            ? null
            : new PluginActionData(actionId, values.Get("VehicleId")?.Trim() ?? string.Empty,
                configuration.Target);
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

    private async Task<BluelinkTokenResult> GetTokenAsync(
        string instanceId, BluelinkSettings settings, IPluginHost host,
        CancellationToken cancellationToken)
    {
        var secrets = await _secrets.ReadAsync(instanceId)
            ?? throw new InvalidOperationException("Les identifiants Bluelink ne sont pas configurés.");
        if (!string.IsNullOrWhiteSpace(secrets.AccessToken) &&
            secrets.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            host.Log($"Bluelink « {settings.Name} » : jeton en cache valide jusqu'au " +
                     $"{secrets.ExpiresAt:O}.", LogLevel.Debug);
            return ToResult(secrets);
        }

        if (!string.IsNullOrWhiteSpace(secrets.RefreshToken))
        {
            host.Log($"Bluelink « {settings.Name} » : tentative de refresh.", LogLevel.Debug);
            BluelinkSecrets? refreshed = null;
            try
            {
                refreshed = await TryRefreshAsync(settings, secrets, host, cancellationToken);
            }
            catch (Exception exception) when (
                (exception is HttpRequestException or InvalidOperationException) &&
                !cancellationToken.IsCancellationRequested)
            {
                host.Log($"Bluelink « {settings.Name} » : erreur de refresh " +
                         $"({exception.GetType().Name}), connexion complète.", LogLevel.Debug);
            }
            if (refreshed is not null)
            {
                await SaveTokensAsync(instanceId, refreshed);
                return ToResult(refreshed);
            }
            host.Log($"Bluelink « {settings.Name} » : refresh refusé, connexion complète.",
                LogLevel.Debug);
        }

        var updated = await LoginAsync(settings, secrets, host, cancellationToken);
        await SaveTokensAsync(instanceId, updated);
        return ToResult(updated);
    }

    private async Task<BluelinkSecrets?> TryRefreshAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, IPluginHost host,
        CancellationToken cancellationToken)
    {
        var response = await PostAsync(settings, secrets, "gtothbyrftkn",
            new { refTokenData = secrets.RefreshToken }, host, cancellationToken);
        if (!IsSuccess(response))
            return null;
        var token = response.GetProperty("result");
        return ReadToken(secrets, token);
    }

    private async Task<BluelinkSecrets> LoginAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, IPluginHost host,
        CancellationToken cancellationToken)
    {
        var response = await PostAsync(settings, secrets, "v2/login",
            new { loginId = secrets.Username, password = secrets.Password }, host, cancellationToken);
        if (IsError(response, "7110"))
            return await CompleteOtpAsync(settings, secrets, host, cancellationToken);
        ThrowIfFailed(response);
        return ReadToken(secrets, response.GetProperty("result").GetProperty("token"));
    }

    private async Task<BluelinkSecrets> CompleteOtpAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, IPluginHost host,
        CancellationToken cancellationToken)
    {
        host.Log($"Bluelink « {settings.Name} » : OTP requis.", LogLevel.Debug);
        var selection = await PostAsync(settings, secrets, "mfa/selverifmeth",
            new { mfaApiCode = "0107", userAccount = secrets.Username }, host, cancellationToken);
        ThrowIfFailed(selection);
        var selectionResult = selection.GetProperty("result");
        var requestId = ReadRequiredString(selectionResult, "userInfoUuid");
        var email = selectionResult.TryGetProperty("emailList", out var emailList) &&
                    emailList.ValueKind == JsonValueKind.Array && emailList.GetArrayLength() > 0
            ? emailList[0].GetString()
            : secrets.Username;

        var sent = await PostAsync(settings, secrets, "mfa/sendotp",
            new
            {
                otpMethod = "E",
                mfaApiCode = "0107",
                userAccount = secrets.Username,
                userPhone = string.Empty,
                userInfoUuid = requestId
            }, host, cancellationToken);
        ThrowIfFailed(sent);
        var otpKey = ReadRequiredString(sent.GetProperty("result"), "otpKey");
        host.Log($"Bluelink « {settings.Name} » : OTP envoyé par courriel.", LogLevel.Debug);

        var dialog = new UiDialog("Bluelink — vérification",
        [
            new UiText($"Saisissez le code reçu par courriel à l'adresse {MaskEmail(email)}."),
            new UiField("Code", "Code OTP :", UiFieldKind.Text)
        ], "Vérifier", result =>
            string.IsNullOrWhiteSpace(result.Get("Code")) ? "Le code OTP est obligatoire." : null);
        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            throw new OperationCanceledException("Vérification OTP Bluelink annulée.", cancellationToken);
        var verified = await PostAsync(settings, secrets, "mfa/validateotp",
            new
            {
                otpNo = values.Get("Code")?.Trim(),
                userAccount = secrets.Username,
                otpKey,
                mfaApiCode = "0107"
            }, host, cancellationToken);
        ThrowIfFailed(verified);
        var validationKey = ReadRequiredString(verified.GetProperty("result"), "otpValidationKey");
        var generated = await PostAsync(settings, secrets, "mfa/genmfatkn",
            new
            {
                userAccount = secrets.Username,
                otpEmail = email,
                mfaApiCode = "0107",
                otpValidationKey = validationKey,
                mfaYn = "Y"
            }, host, cancellationToken);
        ThrowIfFailed(generated);
        return ReadToken(secrets, generated.GetProperty("result").GetProperty("token"));
    }

    private async Task<JsonElement> PostAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, string path, object? body,
        IPluginHost host, CancellationToken cancellationToken,
        string? accessToken = null, string? vehicleId = null)
    {
        var uri = new Uri($"https://{settings.BaseUrl}/tods/api/{path}");
        var gate = RequestLocks.GetOrAdd(uri.Authority, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var retryAt = RetryTimes.GetValueOrDefault(uri.Authority);
            if (retryAt > _clock.GetUtcNow())
                throw RateLimitWarning(settings.Name, retryAt, false);
            var stored = await _secrets.ReadRateLimitAsync(uri.Authority);
            if (stored is not null && stored.RetryAt > retryAt)
            {
                retryAt = stored.RetryAt;
                RetryTimes[uri.Authority] = retryAt;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (retryAt > _clock.GetUtcNow())
                throw RateLimitWarning(settings.Name, retryAt, false);

            return await SendRequestAsync(settings, secrets, uri, body, host, cancellationToken, accessToken, vehicleId);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Envoie la requête et, si Cloudflare répond par une page de blocage, recommence une seule fois
    /// avec un client HTTP neuf : le blocage reste attaché aux connexions et à la session TLS du client
    /// courant, ce qui explique qu'un redémarrage de l'application débloque les appels.
    /// </summary>
    private async Task<JsonElement> SendRequestAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, Uri uri, object? body,
        IPluginHost host, CancellationToken cancellationToken, string? accessToken, string? vehicleId)
    {
        var block = new BlockPage();
        var response = await SendOnceAsync(settings, secrets, uri, body, host, cancellationToken,
            accessToken, vehicleId, block);
        if (block.Message is null)
            return response;

        if (TryResetHttpClient())
        {
            host.Log($"Bluelink « {settings.Name} » : page de blocage Cloudflare ; client HTTP remplacé " +
                     "par un client neuf, un seul nouvel essai.", LogLevel.Debug);
            var retry = new BlockPage();
            response = await SendOnceAsync(settings, secrets, uri, body, host, cancellationToken,
                accessToken, vehicleId, retry);
            if (retry.Message is null)
                return response;
            throw new InvalidOperationException(
                retry.Message + " Le blocage Cloudflare persiste avec un client HTTP neuf : " +
                "attendez quelques minutes avant de réessayer.", retry.Cause);
        }

        throw new InvalidOperationException(block.Message, block.Cause);
    }

    /// <summary>
    /// Remplace le client HTTP pour repartir de connexions et d'une session TLS neuves.
    /// Retourne faux quand le client a été fourni de l'extérieur et ne peut pas être recréé.
    /// </summary>
    private bool TryResetHttpClient()
    {
        if (!_ownsHttpClient && _httpClientFactory is null)
            return false;
        var previous = _httpClient;
        _httpClient = _httpClientFactory?.Invoke() ?? CreateHttpClient();
        _ownsHttpClient = true;
        previous.Dispose();
        return true;
    }

    /// <summary>
    /// Client HTTP sans reprise de session TLS. .NET conserve les sessions TLS resumables dans un
    /// cache de credentials partagé par tout le processus (<c>SslSessionsCache</c>), et
    /// <c>AllowTlsResume</c> entre dans la clé de ce cache : un <see cref="HttpClient"/> neuf
    /// reprendrait sinon la session du client bloqué tant que le billet du serveur est valide. Sans
    /// reprise, chaque connexion refait une poignée de main complète, comme après un redémarrage.
    /// </summary>
    internal static SocketsHttpHandler CreateHttpHandler() =>
        new()
        {
            SslOptions = new SslClientAuthenticationOptions { AllowTlsResume = false }
        };

    internal static HttpClient CreateHttpClient() => new(CreateHttpHandler());

    /// <summary>
    /// Indice transmis par <see cref="SendOnceAsync"/> quand Cloudflare a renvoyé une page de blocage,
    /// pour rejouer la requête avec un client neuf tout en conservant le type d'exception public.
    /// </summary>
    private sealed class BlockPage
    {
        public string? Message { get; set; }
        public Exception? Cause { get; set; }
    }

    private async Task<JsonElement> SendOnceAsync(
        BluelinkSettings settings, BluelinkSecrets secrets, Uri uri, object? body,
        IPluginHost host, CancellationToken cancellationToken, string? accessToken, string? vehicleId,
        BlockPage block)
    {
        var json = body is null ? null : JsonSerializer.Serialize(body, BluelinkJson.Options);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json ?? string.Empty, Encoding.UTF8, "application/json")
        };
        AddHeader(request, "User-Agent", "okhttp/4.12.0");
        AddHeader(request, "Accept-Encoding", "gzip, deflate");
        AddHeader(request, "from", "SPA");
        AddHeader(request, "offset", settings.Offset);
        AddHeader(request, "language", "0");
        AddHeader(request, "client_id", settings.ClientId);
        AddHeader(request, "client_secret", secrets.ClientSecret);
        AddHeader(request, "Deviceid", secrets.DeviceId);
        if (!string.IsNullOrWhiteSpace(accessToken))
            AddHeader(request, "accessToken", accessToken);
        if (!string.IsNullOrWhiteSpace(vehicleId))
            AddHeader(request, "vehicleId", vehicleId);
        var stopwatch = Stopwatch.StartNew();
        host.Log($"Bluelink « {settings.Name} » : POST {DescribeEndpoint(uri)} ; " +
                 $"corps {(json is null ? 0 : Encoding.UTF8.GetByteCount(json))} octet(s), " +
                 $"jeton={(string.IsNullOrWhiteSpace(accessToken) ? "absent" : "présent")}, " +
                 $"véhicule={(string.IsNullOrWhiteSpace(vehicleId) ? "absent" : "présent")} ; " +
                 "en-têtes sensibles masqués.",
            LogLevel.Debug);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            stopwatch.Stop();
            var now = _clock.GetUtcNow();
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date is { } date
                ? date - (response.Headers.Date ?? now)
                : TimeSpan.Zero);
            var defaultDelay = delay <= TimeSpan.Zero;
            if (defaultDelay)
                delay = DefaultRetryDelay;
            var retryAt = delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            RetryTimes[uri.Authority] = retryAt;
            var stored = await _secrets.UpdateRateLimitAsync(uri.Authority, retryAt);
            if (stored is not null && stored.RetryAt > retryAt)
                RetryTimes[uri.Authority] = retryAt = stored.RetryAt;
            host.Log($"Bluelink « {settings.Name} » : réponse HTTP 429 en {stopwatch.ElapsedMilliseconds} ms ; " +
                     $"HTTP/{response.Version} ; CF-Ray={CloudflareRay(response)}.", LogLevel.Debug);
            throw RateLimitWarning(settings.Name, retryAt, defaultDelay);
        }
        var responseBody = await ReadResponseBodyAsync(response.Content, timeout.Token);
        stopwatch.Stop();
        host.Log($"Bluelink « {settings.Name} » : réponse {(int)response.StatusCode} " +
                 $"({response.StatusCode}) en {stopwatch.ElapsedMilliseconds} ms ; " +
                 $"corps {responseBody.Length} caractère(s).", LogLevel.Debug);

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement.Clone();
            var errorCode = TryErrorCode(root);
            host.Log($"Bluelink « {settings.Name} » : JSON reçu, responseCode=" +
                     $"{TryResponseCode(root) ?? "absent"}, errorCode={errorCode ?? "aucun"}, " +
                     $"clés=[{string.Join(", ", RootKeys(root))}].", LogLevel.Debug);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Bluelink a retourné HTTP {(int)response.StatusCode} " +
                    $"(API errorCode={errorCode ?? "absent"}).",
                    null, response.StatusCode);
            return root;
        }
        catch (JsonException exception)
        {
            host.Log($"Bluelink « {settings.Name} » : diagnostic réponse non JSON : " +
                     DescribeNonJsonResponse(response, uri, responseBody), LogLevel.Debug);
            var cloudflare = IsCloudflare(response);
            var message =
                $"Bluelink a retourné une réponse non JSON (HTTP {(int)response.StatusCode}). " +
                $"Serveur={(cloudflare ? "cloudflare" : response.Headers.Server.Count == 0 ? "absent" : "autre")}, " +
                $"Cloudflare={cloudflare}.";
            if (IsBlockPage(response, responseBody))
            {
                block.Message = message;
                block.Cause = exception;
                return default;
            }
            throw new InvalidOperationException(message, exception);
        }
    }

    private static PluginActionWarningException RateLimitWarning(
        string name, DateTimeOffset retryAt, bool defaultDelay) =>
        new($"Bluelink « {name} » : limite de requêtes HTTP 429 ; aucun nouvel appel avant " +
            $"{retryAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}" +
            (defaultDelay ? " (délai par défaut de 60 secondes)." : "."));

    private static async Task<string> ReadResponseBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var encodings = content.Headers.ContentEncoding;
        if (encodings.Count == 0 || encodings.Any(encoding =>
                !encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase) &&
                !encoding.Equals("deflate", StringComparison.OrdinalIgnoreCase) &&
                !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            return await content.ReadAsStringAsync(cancellationToken);

        Stream decoded = await content.ReadAsStreamAsync(cancellationToken);
        foreach (var encoding in encodings.Reverse())
        {
            if (encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase))
                decoded = new GZipStream(decoded, CompressionMode.Decompress);
            else if (encoding.Equals("deflate", StringComparison.OrdinalIgnoreCase))
                decoded = new ZLibStream(decoded, CompressionMode.Decompress);
        }
        using var decodedContent = new StreamContent(decoded);
        decodedContent.Headers.ContentType = content.Headers.ContentType;
        return await decodedContent.ReadAsStringAsync(cancellationToken);
    }

    private static string DescribeNonJsonResponse(HttpResponseMessage response, Uri requestUri, string body)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var contentType = mediaType switch
        {
            null => "absent",
            "text/html" or "text/plain" or "application/json" or "application/octet-stream" => mediaType,
            _ => "autre"
        };
        var encodings = response.Content.Headers.ContentEncoding
            .Select(encoding => encoding.ToLowerInvariant() switch
            {
                "gzip" => "gzip",
                "deflate" => "deflate",
                "br" => "br",
                "identity" => "identity",
                _ => "autre"
            }).Distinct().ToArray();
        var contentEncoding = encodings.Length == 0 ? "absent" : string.Join(", ", encodings);
        var ray = CloudflareRay(response);
        var mitigation = response.Headers.TryGetValues("cf-mitigated", out var mitigations)
            ? mitigations.Any(value => string.Equals(value.Trim(), "challenge", StringComparison.OrdinalIgnoreCase))
                ? "challenge" : "autre"
            : "absent";
        var retry = response.Headers.RetryAfter;
        var retryAfter = retry?.Delta is { } delay
            ? $"{delay.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s"
            : retry?.Date is { } date ? date.ToString("R", CultureInfo.InvariantCulture) : "absent";
        var finalUri = response.RequestMessage?.RequestUri;
        var redirected = finalUri is null ? "inconnue" : finalUri == requestUri ? "non" : "oui";
        var hostChanged = finalUri is null ? "inconnu" :
            string.Equals(finalUri.Host, requestUri.Host, StringComparison.OrdinalIgnoreCase) ? "non" : "oui";
        var page = InspectPage(body);
        var html = page.Html;
        var challenge = page.Challenge;
        var blocked1020 = page.Blocked1020;
        var blockedPage = page.BlockedPage;
        return $"HTTP/{response.Version} ; Content-Type={contentType} ; Content-Encoding={contentEncoding} ; " +
               $"Retry-After={retryAfter} ; redirection={redirected} ; hôte changé={hostChanged} ; " +
               $"Cloudflare={IsCloudflare(response)} ; CF-Ray={ray} ; cf-mitigated={mitigation} ; " +
               $"HTML={html} ; indices challenge={challenge} ; indice blocage 1020={blocked1020} ; " +
               $"indice page de blocage={blockedPage}.";
    }

    /// <summary>
    /// Page de blocage Cloudflare : refus HTTP 403/503 servi en HTML avec un marqueur de blocage.
    /// </summary>
    private static bool IsBlockPage(HttpResponseMessage response, string body)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable))
            return false;
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html",
                StringComparison.OrdinalIgnoreCase))
            return false;
        var page = InspectPage(body);
        return page.Blocked1020 || page.BlockedPage;
    }

    private readonly record struct PageEvidence(bool Html, bool Challenge, bool Blocked1020, bool BlockedPage);

    private static PageEvidence InspectPage(string body)
    {
        var sample = body.AsSpan(0, Math.Min(body.Length, 16_384));
        return new PageEvidence(
            sample.Contains("<html", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase),
            sample.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("<title>Just a moment", StringComparison.OrdinalIgnoreCase),
            sample.Contains("error code 1020", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("cf-error-code\">1020", StringComparison.OrdinalIgnoreCase),
            sample.Contains("sorry, you have been blocked", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("why have i been blocked", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("attention required! | cloudflare", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCloudflare(HttpResponseMessage response) =>
        response.Headers.Contains("CF-Ray") ||
        response.Headers.Server.Any(product =>
            string.Equals(product.Product?.Name, "cloudflare", StringComparison.OrdinalIgnoreCase));

    private static string CloudflareRay(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("CF-Ray", out var values))
            return "absent";
        var rays = values.Take(2).ToArray();
        if (rays.Length != 1 || rays[0].Length > 41)
            return "présent (masqué)";
        var parts = rays[0].Split('-');
        return parts.Length == 2 && parts[0].Length is >= 16 and <= 32 &&
               parts[0].All(Uri.IsHexDigit) && parts[1].Length is >= 3 and <= 8 &&
               parts[1].All(char.IsAsciiLetterOrDigit)
            ? rays[0]
            : "présent (masqué)";
    }

    private async Task SaveTokensAsync(string instanceId, BluelinkSecrets secrets) =>
        await _secrets.UpdateAsync(instanceId, old => secrets);

    private static BluelinkSecrets ReadToken(BluelinkSecrets secrets, JsonElement token)
    {
        var accessToken = ReadRequiredString(token, "accessToken");
        var refreshToken = token.TryGetProperty("refreshToken", out var refresh)
            ? refresh.GetString()
            : secrets.RefreshToken;
        var expiresIn = token.TryGetProperty("expireIn", out var expires) &&
                        TryReadInteger(expires, out var seconds)
            ? seconds
            : 3600;
        return secrets with
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 60))
        };
    }

    private static BluelinkTokenResult ToResult(BluelinkSecrets secrets) =>
        new(secrets.AccessToken!, secrets.ExpiresAt!.Value,
            !string.IsNullOrWhiteSpace(secrets.RefreshToken));

    private static void ThrowIfFailed(JsonElement response, bool evTripDetails = false)
    {
        if (IsSuccess(response))
            return;
        var responseCode = TryResponseCode(response) ?? "absent";
        var errorCode = TryErrorCode(response) ?? "absent";
        var description = TryErrorDescription(response) is { } text ? $" « {text} »" : string.Empty;
        if (string.Equals(errorCode, "7999", StringComparison.Ordinal) && evTripDetails)
            throw new InvalidOperationException(
                $"Bluelink a refusé l'appel (responseCode={responseCode}, errorCode=7999).{description} " +
                "Ce code est un refus générique du serveur : le véhicule n'expose pas les trajets EV " +
                "(véhicule non électrique, service absent de l'application ou subscription inactive) " +
                "ou le service est momentanément indisponible. Vérifiez le Vehicle ID, puis réessayez plus tard.");
        throw new InvalidOperationException(
            $"Bluelink a refusé l'appel (responseCode={responseCode}, errorCode={errorCode}).{description}");
    }

    private static bool IsSuccess(JsonElement response) =>
        string.Equals(TryResponseCode(response), "0", StringComparison.Ordinal);

    private static bool IsError(JsonElement response, string code) =>
        string.Equals(TryErrorCode(response), code, StringComparison.Ordinal);

    private static string? TryResponseCode(JsonElement response) =>
        response.TryGetProperty("responseHeader", out var header) &&
        header.TryGetProperty("responseCode", out var code)
            ? code.ValueKind == JsonValueKind.Number ? code.GetRawText() : code.GetString()
            : null;

    private static bool TryReadInteger(JsonElement value, out int result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out result))
            return true;
        return int.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static string? TryErrorCode(JsonElement response) =>
        response.TryGetProperty("error", out var error) &&
        error.TryGetProperty("errorCode", out var code)
            ? code.ValueKind == JsonValueKind.Number ? code.GetRawText() : code.GetString()
            : null;

    private static string? TryErrorDescription(JsonElement response) =>
        response.TryGetProperty("error", out var error) &&
        error.TryGetProperty("errorDesc", out var description) &&
        description.ValueKind == JsonValueKind.String
            ? description.GetString()
            : null;

    private static IEnumerable<string> RootKeys(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
            ? root.EnumerateObject().Select(property => property.Name)
            : [];

    private static int GetTripCount(JsonElement response)
    {
        if (response.TryGetProperty("result", out var result) &&
            result.TryGetProperty("tripdetails", out var trips) &&
            trips.ValueKind == JsonValueKind.Array)
            return trips.GetArrayLength();
        return 0;
    }

    /// <summary>
    /// Développe les jetons du champ Vehicle ID et refuse un gabarit non résolu : envoyé tel quel,
    /// un texte comme <c>{{$eg.variable…}}</c> déclenche une page de blocage Cloudflare au lieu
    /// d'une réponse Bluelink.
    /// </summary>
    private static string ExpandVehicleId(string? value, IPluginHost host)
    {
        var vehicleId = host.ExpandTemplate(value ?? string.Empty).Trim();
        if (vehicleId.Contains("{{", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Le Vehicle ID de l'action Bluelink contient un gabarit « {{…}} » non développé : " +
                "la variable visée est vide ou son chemin est incorrect. Indiquez l'identifiant interne " +
                "du véhicule (voir la liste des véhicules) ou laissez le champ vide pour un compte à un seul véhicule.");
        if (vehicleId.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidOperationException(
                "Le Vehicle ID de l'action Bluelink contient un saut de ligne : " +
                "saisissez un seul identifiant interne.");
        return vehicleId;
    }

    private static string SelectSingleVehicleId(JsonElement response)
    {
        if (!response.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("vehicles", out var vehicles) ||
            vehicles.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(
                "La réponse de la liste des véhicules Bluelink a un format inconnu.");
        if (vehicles.GetArrayLength() != 1)
            throw new InvalidOperationException(
                $"Le compte contient {vehicles.GetArrayLength()} véhicule(s) ; " +
                "indiquez explicitement le Vehicle ID dans l'action.");
        return ReadRequiredString(vehicles[0], "vehicleId");
    }

    private static string ReadRequiredString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException($"La réponse Bluelink ne contient pas « {name} ».");
        return value.GetString()!;
    }

    private static BluelinkSettings DefaultSettings() =>
        new("Mon véhicule", "mybluelink.ca", DefaultClientId, "-5", 30);

    private static BluelinkSettings ReadSettings(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return DefaultSettings();
        return JsonSerializer.Deserialize<BluelinkSettings>(value, BluelinkJson.Options)
               ?? DefaultSettings();
    }

    private static string? ValidateDialog(UiResult result, BluelinkSecrets? existingSecrets)
    {
        var baseUrl = NormalizeBaseUrl(result.Get("BaseUrl") ?? string.Empty);
        if (!Uri.TryCreate($"https://{baseUrl}", UriKind.Absolute, out var uri) ||
            string.IsNullOrEmpty(uri.Host) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            return "Le serveur doit être un nom d'hôte valide.";
        if (string.IsNullOrWhiteSpace(result.Get("Name")))
            return "Le nom du compte Bluelink est obligatoire.";
        if (string.IsNullOrWhiteSpace(result.Get("ClientId")))
            return "Le Client ID Bluelink est obligatoire.";
        if ((string.IsNullOrWhiteSpace(result.Get("Username")) &&
             string.IsNullOrWhiteSpace(existingSecrets?.Username)) ||
            (string.IsNullOrWhiteSpace(result.Get("Password")) &&
             string.IsNullOrWhiteSpace(existingSecrets?.Password)))
            return "Le courriel et le mot de passe Bluelink sont obligatoires.";
        return result.GetInteger("Timeout") is >= 1 and <= 300
            ? null
            : "Le délai doit être compris entre 1 et 300 secondes.";
    }

    private static string NormalizeBaseUrl(string value) =>
        value.Trim().Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase).TrimEnd('/');

    private static string NewDeviceId() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private string DescribeAccount(string instanceId) =>
        _settings.TryGetValue(instanceId, out var settings) ? settings.Name : "compte absent";

    private static string DescribeEndpoint(Uri uri) =>
        $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";

    private static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return "(inconnue)";
        var at = email.IndexOf('@');
        return at > 1 ? $"{email[0]}***{email[at..]}" : "***";
    }

    private static string MaskIdentifier(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? "absent"
            : value.Length <= 4 ? new string('*', value.Length) : $"***{value[^4..]}";

    private static void AddHeader(HttpRequestMessage request, string name, string value)
    {
        if (!request.Headers.TryAddWithoutValidation(name, value))
            throw new InvalidOperationException($"L'en-tête Bluelink « {name} » est invalide.");
    }
}
