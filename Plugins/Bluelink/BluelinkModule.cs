using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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
    private const string GetEvTripDetailsAction = "GetEvTripDetails";
    private readonly HttpClient _httpClient;
    private readonly BluelinkSecretStore _secrets;
    private readonly Dictionary<string, BluelinkSettings> _settings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new(StringComparer.Ordinal);

    public BluelinkModule() : this(new HttpClient(), new BluelinkSecretStore()) { }

    internal BluelinkModule(HttpClient httpClient, BluelinkSecretStore secrets)
    {
        _httpClient = httpClient;
        _secrets = secrets;
    }

    public string Id => "BluelinkCanada";
    public string Name => "Bluelink Canada";
    public bool HasStartupConfiguration => true;
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(GetTokenAction, "Obtenir un jeton Bluelink"),
        new(GetVehiclesAction, "Bluelink — lister les véhicules") { SupportsResultVariable = true },
        new(GetEvTripDetailsAction, "Bluelink — obtenir les détails de trajets EV") { SupportsResultVariable = true }
    ];

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(DefaultSettings(), BluelinkJson.Options), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        var settings = ReadSettings(existing?.Value);
        var dialog = new UiDialog(
            existing is null ? "Ajouter un compte Bluelink" : "Modifier le compte Bluelink",
            [
                new UiField("Name", "Nom :", UiFieldKind.Text, settings.Name),
                new UiField("BaseUrl", "Serveur :", UiFieldKind.Text, settings.BaseUrl),
                new UiField("ClientId", "Client ID :", UiFieldKind.Text, settings.ClientId),
                new UiField("ClientSecret", "Client secret (vide = valeur actuelle ou valeur intégrée) :",
                    UiFieldKind.Password),
                new UiField("Username", "Courriel :"),
                new UiField("Password", "Mot de passe (vide = conserver) :", UiFieldKind.Password),
                new UiField("Offset", "Décalage UTC du compte (-5, -4, etc.) :", UiFieldKind.Text,
                    settings.Offset),
                new UiField("Timeout", "Délai HTTP (secondes) :", UiFieldKind.Integer,
                    settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture))
            ], existing is null ? "Ajouter" : "Enregistrer", ValidateDialog);
        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var instanceId = existing?.InstanceId ?? Guid.NewGuid().ToString();
        var existingSecrets = _secrets.ReadAsync(instanceId).GetAwaiter().GetResult();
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
        _secrets.UpdateAsync(instanceId, old =>
            (old ?? new BluelinkSecrets(
                username!, password!, clientSecret!, NewDeviceId())) with
            {
                Username = username!,
                Password = password!,
                ClientSecret = clientSecret!
            }).GetAwaiter().GetResult();

        var updated = new BluelinkSettings(
            values.Get("Name")?.Trim() ?? string.Empty,
            NormalizeBaseUrl(values.Get("BaseUrl") ?? string.Empty),
            values.Get("ClientId")?.Trim() ?? string.Empty,
            values.Get("Offset")?.Trim() ?? "-5",
            values.GetInteger("Timeout") ?? 30);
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
        GetEvTripDetailsAction =>
            $"Bluelink — détails EV « {DescribeAccount(action.Target)} » (véhicule {MaskIdentifier(action.Value)})",
        _ => throw new InvalidOperationException($"Action Bluelink inconnue : {action.ActionId}")
    };

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (!_settings.TryGetValue(action.Target, out var settings))
            throw new InvalidOperationException("Le compte Bluelink de cette action n'est pas démarré.");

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

        if (action.ActionId != GetEvTripDetailsAction)
            throw new InvalidOperationException($"Action Bluelink inconnue : {action.ActionId}");
        var secrets = await _secrets.ReadAsync(action.Target)
            ?? throw new InvalidOperationException("Les identifiants Bluelink ne sont pas configurés.");
        var vehicleId = action.Value;
        if (string.IsNullOrWhiteSpace(vehicleId))
        {
            var vehicles = await PostAsync(settings, secrets, "vhcllst",
                body: null, host, cancellationToken, token.AccessToken);
            ThrowIfFailed(vehicles);
            vehicleId = SelectSingleVehicleId(vehicles);
            host.Log($"Bluelink « {settings.Name} » : véhicule unique sélectionné automatiquement.",
                LogLevel.Debug);
        }
        var response = await PostAsync(settings, secrets, "alerts/maintenance/evTripDetails",
            body: null, host, cancellationToken, token.AccessToken, vehicleId);
        ThrowIfFailed(response);
        host.Result = response;
        host.Log($"Détails EV Bluelink « {settings.Name} » récupérés " +
                 $"({GetTripCount(response)} trajet(s)).");
    }

    public bool IsInstanceConfiguration(string actionId) => actionId == ConfigurationId;
    public bool RequiresInstance(string actionId) =>
        actionId is GetTokenAction or GetVehiclesAction or GetEvTripDetailsAction;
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
        if (actionId != GetEvTripDetailsAction)
            throw new InvalidOperationException($"Action Bluelink inconnue : {actionId}");
        var dialog = new UiDialog("Bluelink — détails de trajets EV",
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
        var json = body is null ? null : JsonSerializer.Serialize(body, BluelinkJson.Options);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json")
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
                 "en-têtes sensibles masqués.",
            LogLevel.Debug);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using var response = await _httpClient.SendAsync(request, timeout.Token);
        var responseBody = await response.Content.ReadAsStringAsync(timeout.Token);
        stopwatch.Stop();
        host.Log($"Bluelink « {settings.Name} » : réponse {(int)response.StatusCode} " +
                 $"({response.ReasonPhrase ?? "sans raison"}) en {stopwatch.ElapsedMilliseconds} ms ; " +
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
            throw new InvalidOperationException(
                $"Bluelink a retourné une réponse non JSON (HTTP {(int)response.StatusCode}). " +
                $"Serveur={response.Headers.Server}, Cloudflare={response.Headers.TryGetValues("CF-Ray", out var rays) && rays.Any()};",
                exception);
        }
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

    private static void ThrowIfFailed(JsonElement response)
    {
        if (IsSuccess(response))
            return;
        throw new InvalidOperationException(
            $"Bluelink a refusé l'appel (responseCode={TryResponseCode(response) ?? "absent"}, " +
            $"errorCode={TryErrorCode(response) ?? "absent"}).");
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
            ? code.GetString()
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

    private static string? ValidateDialog(UiResult result)
    {
        var baseUrl = NormalizeBaseUrl(result.Get("BaseUrl") ?? string.Empty);
        return Uri.TryCreate($"https://{baseUrl}", UriKind.Absolute, out _)
            ? result.GetInteger("Timeout") is >= 1 and <= 300
                ? null
                : "Le délai doit être compris entre 1 et 300 secondes."
            : "Le serveur doit être un nom d'hôte valide.";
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
