using System.Globalization;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using Npgsql;
using NpgsqlTypes;

namespace EventGhostDotNet.Plugins.PostgreSQL;

/// <summary>
/// Actions PostgreSQL : <c>Query</c> lit un jeu de résultats, <c>Execute</c> exécute une commande
/// sans résultat attendu. Chaque connexion est une instance du plugin, configurée dans sa section
/// « Démarrage » ; les actions ne portent que le SQL, ses paramètres et la connexion de leur instance.
/// Le mot de passe est stocké hors de la configuration, chiffré avec Windows DPAPI, un fichier par
/// connexion.
/// </summary>
public sealed class PostgreSqlModule : IPlugin, IPluginInstanceProvider
{
    internal const string QueryAction = "Query";
    internal const string ExecuteAction = "Execute";
    internal const string ConfigurationId = "Connection";
    internal const int DefaultTimeoutSeconds = 30;
    internal const int DefaultPort = 5432;
    internal const int TestTimeoutSeconds = 5;
    internal static readonly string[] SslModes = ["Prefer", "Require", "VerifyFull", "Disable"];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Réglages d'une connexion. Le mot de passe n'y figure pas : il reste dans le coffre.</summary>
    internal sealed record ConnectionSettings(
        string Name,
        string Host,
        int Port,
        string Database,
        string Username,
        string SslMode,
        string Options);

    internal sealed record CommandSettings(string Sql, string Parameters, int TimeoutSeconds);

    internal sealed record ResolvedConnection(string InstanceId, ConnectionSettings Settings);

    private readonly PostgreSqlSecretStore _secrets;

    public PostgreSqlModule() : this(new PostgreSqlSecretStore())
    {
    }

    internal PostgreSqlModule(PostgreSqlSecretStore secrets)
    {
        _secrets = secrets;
    }

    public string Id => "PostgreSQL";
    public string Name => "PostgreSQL";
    public bool HasStartupConfiguration => true;

    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(QueryAction, "Interroger PostgreSQL (SELECT)") { SupportsResultVariable = true },
        new(ExecuteAction, "Exécuter une commande PostgreSQL") { SupportsResultVariable = true }
    ];

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(EmptyConnection()), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        ConnectionSettings settings;
        try
        {
            settings = existing is null ? EmptyConnection() : ReadConnection(existing.Value);
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage(
                $"La connexion PostgreSQL est invalide.\n{exception.Message}", Name);
            return null;
        }

        var instanceId = string.IsNullOrWhiteSpace(existing?.InstanceId)
            ? Guid.NewGuid().ToString()
            : existing.InstanceId;
        PostgreSqlSecrets? existingSecrets = null;
        if (existing is not null)
        {
            try
            {
                existingSecrets = _secrets.ReadAsync(instanceId).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException exception)
            {
                host.UserInterface.ShowMessage(exception.Message, Name);
                return null;
            }
        }

        var passwordLabel = string.IsNullOrEmpty(existingSecrets?.Password)
            ? "Mot de passe (vide = aucun mot de passe) :"
            : "Mot de passe (***** = enregistré ; vide = conserver) :";
        var dialog = new UiDialog(
            existing is null ? "Ajouter une connexion PostgreSQL" : "Modifier la connexion PostgreSQL",
            [
                new UiField("Name", "Nom de la connexion :", UiFieldKind.Text, settings.Name),
                new UiField("Host", "Hôte (nom ou adresse IP) :", UiFieldKind.Text, settings.Host),
                new UiField("Port", "Port :", UiFieldKind.Integer,
                    settings.Port.ToString(CultureInfo.InvariantCulture)),
                new UiField("Database", "Base de données :", UiFieldKind.Text, settings.Database),
                new UiField("Username", "Utilisateur :", UiFieldKind.Text, settings.Username),
                new UiField("Password", passwordLabel, UiFieldKind.Password)
                {
                    HasStoredValue = !string.IsNullOrEmpty(existingSecrets?.Password)
                },
                new UiField("SslMode", "Mode SSL :", UiFieldKind.Choice, settings.SslMode,
                    SslModes.Select(mode => new UiChoice(mode, mode)).ToArray()),
                new UiField("Options",
                    "Options supplémentaires (chaîne de connexion, facultatif) :", UiFieldKind.Text,
                    settings.Options)
            ],
            existing is null ? "Ajouter" : "Enregistrer",
            ValidateConnectionDialog,
            // Rien n'est enregistré : la boîte reste ouverte pour corriger les champs si le test échoue.
            new UiDialogAction("Tester la connexion",
                values => TestConnection(values, existingSecrets?.Password, host)));

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var updated = new ConnectionSettings(
            values.Get("Name")?.Trim() ?? string.Empty,
            values.Get("Host")?.Trim() ?? string.Empty,
            values.GetInteger("Port") ?? DefaultPort,
            values.Get("Database")?.Trim() ?? string.Empty,
            values.Get("Username")?.Trim() ?? string.Empty,
            values.Get("SslMode")?.Trim() ?? "Prefer",
            values.Get("Options")?.Trim() ?? string.Empty);

        // Champ vide : conserver le mot de passe enregistré. Un jeton {{$eg.secret.…}} saisi ici est
        // rangé dans le coffre comme n'importe quel mot de passe.
        var typedPassword = values.Get("Password");
        var password = string.IsNullOrEmpty(typedPassword)
            ? existingSecrets?.Password ?? string.Empty
            : typedPassword;
        if (existing is null || !string.Equals(password, existingSecrets?.Password, StringComparison.Ordinal))
        {
            try
            {
                _secrets.UpdateAsync(instanceId, _ => new PostgreSqlSecrets(password))
                    .GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or
                                               UnauthorizedAccessException or
                                               System.Security.SecurityException)
            {
                host.UserInterface.ShowMessage(
                    $"Impossible d'enregistrer le mot de passe de la connexion : {exception.Message}",
                    Name);
                return null;
            }
        }

        return new PluginStartupData(ConfigurationId, instanceId,
            JsonSerializer.Serialize(updated), updated.Name);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            var settings = ReadConnection(configuration.Value);
            return $"{Name} — {settings.Name} ({DescribeEndpoint(settings)})";
        }
        catch (JsonException)
        {
            return $"{Name} — connexion invalide";
        }
    }

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = ReadConnection(configuration.Value);
        host.Log(
            $"{Name} : connexion « {settings.Name} » configurée vers {DescribeEndpoint(settings)}.",
            LogLevel.Debug);
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host) =>
        throw new InvalidOperationException(
            "Choisissez une connexion PostgreSQL : ajoutez l'action à partir d'une connexion de la " +
            "section « Démarrage ».");

    public bool IsInstanceConfiguration(string actionId) => actionId == ConfigurationId;

    public bool RequiresInstance(string actionId) => actionId is QueryAction or ExecuteAction;

    public string GetInstanceName(PluginActionData configuration)
    {
        try
        {
            var settings = ReadConnection(configuration.Value);
            return string.IsNullOrWhiteSpace(settings.Name) ? configuration.Target : settings.Name;
        }
        catch (JsonException)
        {
            return configuration.Target;
        }
    }

    public bool MatchesInstance(PluginActionData action, PluginActionData configuration) =>
        string.IsNullOrWhiteSpace(action.Target) ||
        string.Equals(action.Target, GetInstanceName(configuration), StringComparison.OrdinalIgnoreCase);

    public PluginActionData BindInstance(PluginActionData action, PluginActionData configuration) =>
        action with { Target = GetInstanceName(configuration) };

    public PluginActionData? ConfigureInstanceAction(
        string actionId, PluginActionData? existing, PluginActionData configuration, IPluginHost host)
    {
        if (actionId is not (QueryAction or ExecuteAction))
            throw new InvalidOperationException($"Action PostgreSQL inconnue : {actionId}");

        CommandSettings settings;
        try
        {
            settings = existing is null
                ? new CommandSettings(
                    actionId == QueryAction ? "SELECT 1 AS valeur" : string.Empty,
                    string.Empty, DefaultTimeoutSeconds)
                : ReadSettings(existing.Value);
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage(
                $"La configuration PostgreSQL est invalide.\n{exception.Message}", Name);
            return null;
        }

        var name = GetInstanceName(configuration);
        var connectionText = $"Connexion « {name} ».";
        try
        {
            var connection = ReadConnection(configuration.Value);
            connectionText = $"Connexion « {name} » vers {DescribeEndpoint(connection)}.";
        }
        catch (JsonException)
        {
            // La connexion reste utilisable même si son JSON est incomplet : seul l'affichage change.
        }

        var dialog = new UiDialog(
            existing is null
                ? $"Configurer l'action PostgreSQL — {name}"
                : $"Modifier l'action PostgreSQL — {name}",
            [
                new UiText(connectionText),
                new UiField("Sql", "Commande SQL :", UiFieldKind.Text, settings.Sql),
                new UiField("Parameters",
                    "Paramètres nommés en JSON, par exemple {\"id\": 42} (facultatif) :",
                    UiFieldKind.Text, settings.Parameters),
                new UiField("Timeout", "Délai d'expiration (secondes) :", UiFieldKind.Integer,
                    settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture))
            ],
            existing is null ? "Ajouter" : "Enregistrer",
            ValidateActionDialog);

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var updated = new CommandSettings(
            values.Get("Sql")?.Trim() ?? string.Empty,
            values.Get("Parameters")?.Trim() ?? string.Empty,
            values.GetInteger("Timeout") ?? DefaultTimeoutSeconds);
        return new PluginActionData(actionId, JsonSerializer.Serialize(updated), name);
    }

    public string DescribeAction(PluginActionData action) =>
        string.Equals(action.ActionId, QueryAction, StringComparison.OrdinalIgnoreCase)
            ? $"PostgreSQL « {DescribeConnection(action.Target)} » : {DescribeSql(ReadSettings(action.Value).Sql)}"
            : $"PostgreSQL « {DescribeConnection(action.Target)} » (commande) : " +
              $"{DescribeSql(ReadSettings(action.Value).Sql)}";

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        var isQuery = string.Equals(action.ActionId, QueryAction, StringComparison.OrdinalIgnoreCase);
        if (!isQuery && !string.Equals(action.ActionId, ExecuteAction, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Action PostgreSQL inconnue : {action.ActionId}");

        var stored = ReadSettings(action.Value);
        var settings = stored with
        {
            Sql = host.ExpandTemplate(stored.Sql)
        };
        var connection = ResolveConnection(action.Target, host);
        var password = (await _secrets.ReadAsync(connection.InstanceId).ConfigureAwait(false))?.Password
            ?? string.Empty;
        // Les jetons secrets du mot de passe sont développés ici et la valeur n'est jamais journalisée :
        // seul Host:Port/Base figure au journal.
        var connectionString = host.ExpandSecretHeaderTemplate(
            BuildConnectionString(connection.Settings, password));
        var endpoint = DescribeEndpoint(connection.Settings);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            await using var client = new NpgsqlConnection(connectionString);
            await client.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand(settings.Sql, client)
            {
                CommandTimeout = settings.TimeoutSeconds
            };
            AddParameters(command, settings.Parameters);

            if (!isQuery)
            {
                var affected = await command.ExecuteNonQueryAsync(timeout.Token);
                host.Result = JsonSerializer.SerializeToElement(new { rowsAffected = affected });
                host.Log($"PostgreSQL : {affected} ligne(s) affectée(s) sur {endpoint}.");
                return;
            }

            var columns = new List<string>();
            var rows = new List<Dictionary<string, JsonElement>>();
            await using var reader = await command.ExecuteReaderAsync(timeout.Token);
            for (var index = 0; index < reader.FieldCount; index++)
                columns.Add(reader.GetName(index));
            while (await reader.ReadAsync(timeout.Token))
            {
                var row = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                for (var index = 0; index < reader.FieldCount; index++)
                    row[columns[index]] = ToJson(reader.IsDBNull(index) ? null : reader.GetValue(index));
                rows.Add(row);
            }

            host.Result = JsonSerializer.SerializeToElement(new
            {
                rowCount = rows.Count,
                columns,
                rows
            });
            host.Log($"PostgreSQL : {rows.Count} ligne(s) et {columns.Count} colonne(s) lues sur {endpoint}.");
        }
        catch (PostgresException exception)
        {
            throw new InvalidOperationException(
                $"PostgreSQL a refusé la commande (SQLSTATE {exception.SqlState}) : {exception.MessageText}",
                exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"La commande PostgreSQL a dépassé le délai de {settings.TimeoutSeconds} secondes sur {endpoint}.");
        }
        catch (NpgsqlException exception)
        {
            throw new InvalidOperationException(
                $"Connexion PostgreSQL impossible sur {endpoint} : {exception.Message}", exception);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"Chaîne de connexion PostgreSQL invalide : {exception.Message}", exception);
        }
    }

    public Task ResetAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal static ConnectionSettings EmptyConnection() =>
        new(string.Empty, "localhost", DefaultPort, string.Empty, "postgres", "Prefer", string.Empty);

    internal static ConnectionSettings ReadConnection(string? value)
    {
        ConnectionSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<ConnectionSettings>(value ?? string.Empty, JsonOptions)
                ?? throw new JsonException("La connexion PostgreSQL est vide.");
        }
        catch (JsonException)
        {
            throw new JsonException("La configuration de la connexion PostgreSQL est illisible.");
        }

        var error = ValidateConnection(settings);
        if (error is not null)
            throw new JsonException(error);
        return settings;
    }

    internal static CommandSettings ReadSettings(string? value)
    {
        CommandSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<CommandSettings>(value ?? string.Empty, JsonOptions)
                ?? throw new JsonException("La configuration PostgreSQL est vide.");
        }
        catch (JsonException)
        {
            throw new JsonException("La configuration de l'action PostgreSQL est illisible.");
        }

        var error = ValidateSettings(settings);
        if (error is not null)
            throw new JsonException(error);
        return settings;
    }

    /// <summary>
    /// Assemble la chaîne de connexion à partir des champs de l'instance et du mot de passe du coffre.
    /// </summary>
    internal static string BuildConnectionString(ConnectionSettings settings, string password)
    {
        var builder = new NpgsqlConnectionStringBuilder();
        if (!string.IsNullOrWhiteSpace(settings.Options))
            builder.ConnectionString = settings.Options;
        builder.Host = settings.Host;
        builder.Port = settings.Port;
        builder.Database = settings.Database;
        builder.Username = settings.Username;
        if (!string.IsNullOrEmpty(password))
            builder.Password = password;
        if (Enum.TryParse<SslMode>(settings.SslMode, ignoreCase: true, out var sslMode))
            builder.SslMode = sslMode;
        return builder.ConnectionString;
    }

    /// <summary>Ajoute les paramètres nommés du JSON à la commande, avec le type CLR correspondant.</summary>
    internal static void AddParameters(NpgsqlCommand command, string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
            return;

        using var document = JsonDocument.Parse(parameters);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Les paramètres PostgreSQL doivent être un objet JSON.");

        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = ToParameterValue(property.Value);
            if (value is DBNull)
            {
                command.Parameters.Add(new NpgsqlParameter(property.Name, NpgsqlDbType.Unknown)
                {
                    Value = DBNull.Value
                });
                continue;
            }
            command.Parameters.Add(new NpgsqlParameter(property.Name, value));
        }
    }

    internal static object ToParameterValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => DBNull.Value,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number => ReadNumber(element),
        // Objets et tableaux : texte JSON, à caster dans la commande (par exemple @donnees::jsonb).
        _ => element.GetRawText()
    };

    internal static JsonElement ToJson(object? value)
    {
        if (value is null)
            return JsonSerializer.SerializeToElement<object?>(null);
        try
        {
            return JsonSerializer.SerializeToElement(value, value.GetType());
        }
        catch (NotSupportedException)
        {
            return JsonSerializer.SerializeToElement(value.ToString());
        }
    }

    private static object ReadNumber(JsonElement element)
    {
        if (element.TryGetInt64(out var integer))
            return integer;
        if (element.TryGetDecimal(out var number))
            return number;
        return element.GetDouble();
    }

    /// <summary>Connexions déclarées dans la section « Démarrage » du plugin.</summary>
    private static List<ResolvedConnection> ReadConnections(IPluginHost host)
    {
        var connections = new List<ResolvedConnection>();
        foreach (var configuration in host.GetPluginStartupConfigurations("PostgreSQL"))
        {
            if (configuration.ConfigurationId != ConfigurationId ||
                string.IsNullOrWhiteSpace(configuration.Value) ||
                string.IsNullOrWhiteSpace(configuration.InstanceId))
                continue;
            try
            {
                var settings = ReadConnection(configuration.Value);
                var name = string.IsNullOrWhiteSpace(settings.Name) ? configuration.Target : settings.Name;
                if (!string.IsNullOrWhiteSpace(name))
                    connections.Add(new ResolvedConnection(configuration.InstanceId,
                        settings with { Name = name }));
            }
            catch (JsonException)
            {
                // Une connexion illisible ne doit pas empêcher les autres de fonctionner.
            }
        }
        return connections;
    }

    private static ResolvedConnection ResolveConnection(string target, IPluginHost host)
    {
        var connections = ReadConnections(host);
        if (connections.Count == 0)
            throw new InvalidOperationException(
                "Aucune connexion PostgreSQL n'est configurée : ajoutez-la dans la section « Démarrage » " +
                "du plugin PostgreSQL.");
        if (string.IsNullOrWhiteSpace(target))
        {
            return connections.Count == 1
                ? connections[0]
                : throw new InvalidOperationException(
                    $"Plusieurs connexions PostgreSQL sont configurées " +
                    $"({string.Join(", ", connections.Select(connection => connection.Settings.Name))}) : " +
                    "choisissez la connexion de cette action.");
        }

        return connections.FirstOrDefault(connection =>
                   string.Equals(connection.Settings.Name, target, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"Connexion PostgreSQL « {target} » introuvable. Connexions disponibles : " +
                   $"{string.Join(", ", connections.Select(connection => connection.Settings.Name))}.");
    }

    private static string DescribeConnection(string? target) =>
        string.IsNullOrWhiteSpace(target) ? "connexion unique" : target;

    private static string DescribeEndpoint(ConnectionSettings settings) =>
        $"{settings.Host}:{settings.Port}/{settings.Database}";

    /// <summary>Relit les champs du dialogue de connexion, par leurs clés (<c>Name</c>, <c>Host</c>, …).</summary>
    internal static ConnectionSettings FromValues(IReadOnlyDictionary<string, string> values)
    {
        string Read(string key) =>
            values.TryGetValue(key, out var value) ? value?.Trim() ?? string.Empty : string.Empty;
        var sslMode = Read("SslMode");
        return new ConnectionSettings(
            Read("Name"),
            Read("Host"),
            int.TryParse(Read("Port"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
                ? port
                : DefaultPort,
            Read("Database"),
            Read("Username"),
            string.IsNullOrEmpty(sslMode) ? "Prefer" : sslMode,
            Read("Options"));
    }

    /// <summary>
    /// Bouton « Tester la connexion » du dialogue : ouvre une connexion avec les valeurs saisies et lit
    /// l'identité du serveur. Rien n'est enregistré ; un mot de passe vide reprend celui du coffre.
    /// </summary>
    internal static UiActionFeedback TestConnection(
        IReadOnlyDictionary<string, string> values, string? storedPassword, IPluginHost host)
    {
        var settings = FromValues(values);
        var error = ValidateConnection(settings);
        if (error is not null)
            return new UiActionFeedback(error, IsError: true);

        var endpoint = DescribeEndpoint(settings);
        var typed = values.TryGetValue("Password", out var password) ? password : null;
        var secret = string.IsNullOrEmpty(typed) ? storedPassword ?? string.Empty : typed;
        string connectionString;
        try
        {
            connectionString = host.ExpandSecretHeaderTemplate(BuildConnectionString(settings, secret));
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return new UiActionFeedback($"Mot de passe illisible : {exception.Message}", IsError: true);
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = TestTimeoutSeconds
            };
            using var client = new NpgsqlConnection(builder.ConnectionString);
            client.Open();
            using var command = new NpgsqlCommand(
                "SELECT current_database(), current_user, version()", client)
            {
                CommandTimeout = TestTimeoutSeconds
            };
            using var reader = command.ExecuteReader();
            reader.Read();
            var verbatim = reader.GetString(2).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new UiActionFeedback(
                $"Connexion réussie à {endpoint} : base « {reader.GetString(0)} », " +
                $"utilisateur « {reader.GetString(1)} », {string.Join(' ', verbatim.Take(2))}.");
        }
        catch (PostgresException exception)
        {
            return new UiActionFeedback(
                $"Le serveur {endpoint} répond mais refuse la connexion " +
                $"(SQLSTATE {exception.SqlState}) : {exception.MessageText}", IsError: true);
        }
        catch (NpgsqlException exception)
        {
            return new UiActionFeedback(
                $"Connexion PostgreSQL impossible sur {endpoint} : {exception.Message}", IsError: true);
        }
    }

    private static string? ValidateConnectionDialog(UiResult result) =>
        ValidateConnection(FromValues(result.Values));

    private static string? ValidateConnection(ConnectionSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
            return "Indiquez un nom de connexion, par exemple « Maison ».";
        if (string.IsNullOrWhiteSpace(settings.Host))
            return "Indiquez l'hôte ou l'adresse IP du serveur PostgreSQL.";
        if (settings.Port is < 1 or > 65535)
            return "Le port doit être compris entre 1 et 65535 (5432 par défaut).";
        if (string.IsNullOrWhiteSpace(settings.Database))
            return "Indiquez le nom de la base de données.";
        if (string.IsNullOrWhiteSpace(settings.Username))
            return "Indiquez l'utilisateur PostgreSQL.";
        if (!SslModes.Contains(settings.SslMode, StringComparer.OrdinalIgnoreCase))
            return $"Choisissez un mode SSL valide : {string.Join(", ", SslModes)}.";
        try
        {
            _ = BuildConnectionString(settings, string.Empty);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or
                                           KeyNotFoundException)
        {
            return $"Options de connexion invalides : {exception.Message}";
        }
    }

    private static string? ValidateActionDialog(UiResult result)
    {
        var settings = new CommandSettings(
            result.Get("Sql")?.Trim() ?? string.Empty,
            result.Get("Parameters")?.Trim() ?? string.Empty,
            result.GetInteger("Timeout") ?? 0);
        return ValidateSettings(settings);
    }

    private static string? ValidateSettings(CommandSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Sql))
            return "La commande SQL ne peut pas être vide.";
        if (settings.TimeoutSeconds is < 1 or > 300)
            return "Le délai d'expiration doit être compris entre 1 et 300 secondes.";
        return ValidateParameters(settings.Parameters);
    }

    private static string? ValidateParameters(string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
            return null;
        try
        {
            using var document = JsonDocument.Parse(parameters);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return "Les paramètres doivent être un objet JSON (nom → valeur).";
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name))
                    return "Chaque paramètre doit avoir un nom.";
            }
            return null;
        }
        catch (JsonException exception)
        {
            return $"Les paramètres ne sont pas un JSON valide : {exception.Message}";
        }
    }

    private static string DescribeSql(string sql)
    {
        var single = string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= 60 ? single : single[..57] + "…";
    }
}
