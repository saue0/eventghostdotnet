using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.PostgreSQL;
using Npgsql;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class PostgreSqlModuleTests
{
    private static string Connection(
        string name = "Maison", string host = "localhost", int port = 5432,
        string database = "trajets", string username = "eventghost",
        string sslMode = "Prefer", string options = "") =>
        JsonSerializer.Serialize(new
        {
            Name = name,
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            SslMode = sslMode,
            Options = options
        });

    private static string Configuration(string sql, string parameters = "", int timeoutSeconds = 30) =>
        JsonSerializer.Serialize(new
        {
            Sql = sql,
            Parameters = parameters,
            TimeoutSeconds = timeoutSeconds
        });

    private static PluginStartupData Startup(string name = "Maison") =>
        new(PostgreSqlModule.ConfigurationId, Guid.NewGuid().ToString(), Connection(name), name);

    private static IReadOnlyDictionary<string, string> Values(
        string name = "Maison", string host = "localhost", string port = "5432",
        string database = "trajets", string username = "eventghost",
        string password = "", string sslMode = "Prefer", string options = "") =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Name"] = name,
            ["Host"] = host,
            ["Port"] = port,
            ["Database"] = database,
            ["Username"] = username,
            ["Password"] = password,
            ["SslMode"] = sslMode,
            ["Options"] = options
        };

    [Fact]
    public void Decode_accepte_une_connexion()
    {
        var settings = PostgreSqlModule.ReadConnection(Connection("Maison"));

        Assert.Equal("Maison", settings.Name);
        Assert.Equal("localhost", settings.Host);
        Assert.Equal(5432, settings.Port);
        Assert.Equal("trajets", settings.Database);
        Assert.Equal("eventghost", settings.Username);
        Assert.Equal("Prefer", settings.SslMode);
    }

    [Fact]
    public void La_chaine_de_connexion_est_assemblee_avec_les_champs()
    {
        var settings = PostgreSqlModule.ReadConnection(
            Connection(host: "db.local", port: 6543, sslMode: "Require"));
        var builder = new NpgsqlConnectionStringBuilder(
            PostgreSqlModule.BuildConnectionString(settings, "secret"));

        Assert.Equal("db.local", builder.Host);
        Assert.Equal(6543, builder.Port);
        Assert.Equal("trajets", builder.Database);
        Assert.Equal("eventghost", builder.Username);
        Assert.Equal("secret", builder.Password);
        Assert.Equal(SslMode.Require, builder.SslMode);
    }

    [Fact]
    public void Les_options_supplementaires_sont_conservees()
    {
        var settings = PostgreSqlModule.ReadConnection(
            Connection(options: "Search Path=public;Command Timeout=15"));
        var builder = new NpgsqlConnectionStringBuilder(
            PostgreSqlModule.BuildConnectionString(settings, string.Empty));

        Assert.Equal("public", builder.SearchPath);
        Assert.Equal(15, builder.CommandTimeout);
    }

    [Fact]
    public void Decode_refuse_une_connexion_sans_nom() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(name: " ")));

    [Fact]
    public void Decode_refuse_un_hote_absent() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(host: "")));

    [Fact]
    public void Decode_refuse_un_port_invalide() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(port: 0)));

    [Fact]
    public void Decode_refuse_une_base_absente() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(database: "")));

    [Fact]
    public void Decode_refuse_un_utilisateur_absent() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(username: "")));

    [Fact]
    public void Decode_refuse_un_mode_ssl_inconnu() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadConnection(Connection(sslMode: "Toujours")));

    [Fact]
    public void Decode_refuse_des_options_illisibles() =>
        Assert.Throws<JsonException>(() =>
            PostgreSqlModule.ReadConnection(Connection(options: "Inconnu=1")));

    [Fact]
    public void La_connexion_ne_contient_aucun_mot_de_passe()
    {
        var settings = PostgreSqlModule.ReadConnection(Connection());

        Assert.DoesNotContain("Password", JsonSerializer.Serialize(settings));
        Assert.True(string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(
            PostgreSqlModule.BuildConnectionString(settings, string.Empty)).Password));
    }

    [Fact]
    public void Un_jeton_secret_reste_possible_comme_mot_de_passe()
    {
        var settings = PostgreSqlModule.ReadConnection(Connection());
        var builder = new NpgsqlConnectionStringBuilder(
            PostgreSqlModule.BuildConnectionString(settings, "{{$eg.secret.Pg}}"));

        Assert.Equal("{{$eg.secret.Pg}}", builder.Password);
    }

    [Fact]
    public async Task Le_mot_de_passe_est_chiffre_dans_un_fichier_par_instance()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"egdn-pg-{Guid.NewGuid():N}");
        try
        {
            var store = new PostgreSqlSecretStore(directory);

            await store.UpdateAsync("connexion-1", _ => new PostgreSqlSecrets("s3cret!"));
            await store.UpdateAsync("connexion-2", _ => new PostgreSqlSecrets("autre"));

            Assert.Equal("s3cret!", (await store.ReadAsync("connexion-1"))?.Password);
            Assert.Equal("autre", (await store.ReadAsync("connexion-2"))?.Password);
            Assert.True(File.Exists(Path.Combine(directory, "connexion-1.secret")));
            Assert.True(File.Exists(Path.Combine(directory, "connexion-2.secret")));
            Assert.DoesNotContain("s3cret!",
                Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "connexion-1.secret"))));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Decode_accepte_une_commande_avec_parametres()
    {
        var settings = PostgreSqlModule.ReadSettings(
            Configuration("SELECT * FROM trajets WHERE id = @id", "{\"id\":42}"));

        Assert.Contains("@id", settings.Sql);
        Assert.Equal("{\"id\":42}", settings.Parameters);
        Assert.Equal(30, settings.TimeoutSeconds);
    }

    [Fact]
    public void Decode_refuse_une_commande_vide() =>
        Assert.Throws<JsonException>(() => PostgreSqlModule.ReadSettings(Configuration("   ")));

    [Fact]
    public void Decode_refuse_un_delai_hors_limites() =>
        Assert.Throws<JsonException>(() =>
            PostgreSqlModule.ReadSettings(Configuration("SELECT 1", timeoutSeconds: 0)));

    [Fact]
    public void Decode_refuse_des_parametres_qui_ne_sont_pas_un_objet() =>
        Assert.Throws<JsonException>(() =>
            PostgreSqlModule.ReadSettings(Configuration("SELECT 1", "[1, 2]")));

    [Fact]
    public async Task Une_action_sans_connexion_configuree_est_refusee()
    {
        await using var module = new PostgreSqlModule();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => module.ExecuteActionAsync(
            new PluginActionData("Query", Configuration("SELECT 1"), string.Empty),
            new Host(), CancellationToken.None));

        Assert.Contains("Aucune connexion PostgreSQL", exception.Message);
    }

    [Fact]
    public async Task Deux_connexions_exigent_un_choix()
    {
        await using var module = new PostgreSqlModule();
        var host = new Host([Startup("Maison"), Startup("Bureau")]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => module.ExecuteActionAsync(
            new PluginActionData("Query", Configuration("SELECT 1"), string.Empty),
            host, CancellationToken.None));

        Assert.Contains("Plusieurs connexions", exception.Message);
        Assert.Contains("Maison", exception.Message);
        Assert.Contains("Bureau", exception.Message);
    }

    [Fact]
    public async Task Une_connexion_inconnue_est_refusee()
    {
        await using var module = new PostgreSqlModule();
        var host = new Host([Startup("Maison")]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => module.ExecuteActionAsync(
            new PluginActionData("Query", Configuration("SELECT 1"), "Bureau"),
            host, CancellationToken.None));

        Assert.Contains("« Bureau » introuvable", exception.Message);
    }

    [Fact]
    public void Les_parametres_json_prennent_le_type_postgresql_correspondant()
    {
        using var command = new NpgsqlCommand();

        PostgreSqlModule.AddParameters(command,
            """{"id":42,"ratio":1.5,"actif":true,"nom":"a","vide":null,"donnees":{"x":1}}""");

        Assert.Equal(6, command.Parameters.Count);
        Assert.Equal(42L, Assert.IsType<long>(command.Parameters["id"].Value));
        Assert.Equal(1.5m, Assert.IsType<decimal>(command.Parameters["ratio"].Value));
        Assert.True(Assert.IsType<bool>(command.Parameters["actif"].Value));
        Assert.Equal("a", Assert.IsType<string>(command.Parameters["nom"].Value));
        Assert.IsType<DBNull>(command.Parameters["vide"].Value);
        Assert.Equal("{\"x\":1}", Assert.IsType<string>(command.Parameters["donnees"].Value));
    }

    [Fact]
    public void Les_parametres_absents_ne_creent_aucun_parametre()
    {
        using var command = new NpgsqlCommand();

        PostgreSqlModule.AddParameters(command, string.Empty);

        Assert.Empty(command.Parameters);
    }

    [Fact]
    public async Task DescribeAction_resume_la_connexion_et_la_commande()
    {
        await using var module = new PostgreSqlModule();

        var description = module.DescribeAction(
            new PluginActionData("Query", Configuration("SELECT 1 AS valeur"), "Maison"));

        Assert.Contains("Maison", description);
        Assert.Contains("SELECT 1 AS valeur", description);
    }

    [Fact]
    public async Task DescribeStartup_nomme_la_connexion_et_sa_cible()
    {
        await using var module = new PostgreSqlModule();

        var description = module.DescribeStartup(Startup("Maison"));

        Assert.Contains("Maison", description);
        Assert.Contains("localhost:5432/trajets", description);
    }

    [Fact]
    public async Task Le_plugin_exige_une_instance_par_connexion()
    {
        await using var module = new PostgreSqlModule();

        Assert.True(module.RequiresInstance("Query"));
        Assert.True(module.RequiresInstance("Execute"));
        Assert.True(module.IsInstanceConfiguration(PostgreSqlModule.ConfigurationId));
        Assert.False(module.IsInstanceConfiguration("Query"));
    }

    [Fact]
    public async Task Une_instance_porte_le_nom_de_sa_connexion()
    {
        await using var module = new PostgreSqlModule();
        var configuration = new PluginActionData(
            PostgreSqlModule.ConfigurationId, Connection("Maison"), "Maison");

        Assert.Equal("Maison", module.GetInstanceName(configuration));

        var bound = module.BindInstance(
            new PluginActionData("Query", Configuration("SELECT 1"), string.Empty), configuration);

        Assert.Equal("Maison", bound.Target);
        Assert.True(module.MatchesInstance(bound, configuration));
        Assert.True(module.MatchesInstance(
            new PluginActionData("Query", Configuration("SELECT 1"), string.Empty), configuration));
    }

    [Fact]
    public async Task La_creation_d_action_passe_par_une_connexion()
    {
        await using var module = new PostgreSqlModule();

        Assert.Throws<InvalidOperationException>(() =>
            module.ConfigureAction("Query", null, new Host()));
    }

    [Fact]
    public async Task Le_dialogue_de_connexion_propose_de_tester_la_connexion()
    {
        await using var module = new PostgreSqlModule();
        UiDialog? dialog = null;
        var host = new Host(showDialog: definition =>
        {
            dialog = definition;
            return null;
        });

        Assert.Null(module.ConfigureStartup(null, host));
        Assert.NotNull(dialog);
        Assert.Equal("Tester la connexion", dialog!.Action?.Label);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Le_dialogue_indique_le_mot_de_passe_sans_le_transmettre(bool stored)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"egdn-pg-{Guid.NewGuid():N}");
        try
        {
            var store = new PostgreSqlSecretStore(directory);
            var startup = Startup();
            if (stored)
                await store.UpdateAsync(startup.InstanceId, _ => new PostgreSqlSecrets("secret-test"));
            await using var module = new PostgreSqlModule(store);
            var host = new Host(showDialog: dialog =>
            {
                var password = dialog.Body.OfType<UiField>().Single(field => field.Key == "Password");
                Assert.Equal(UiFieldKind.Password, password.Kind);
                Assert.Equal(stored, password.HasStoredValue);
                Assert.Null(password.Value);
                return new UiResult(Values(),
                    new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
            });

            var result = module.ConfigureStartup(startup, host);

            Assert.NotNull(result);
            Assert.DoesNotContain("secret-test", result.Value);
            Assert.Equal(stored ? "secret-test" : string.Empty, (await store.ReadAsync(startup.InstanceId))?.Password);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Le_test_de_connexion_reprend_les_champs_du_dialogue()
    {
        var settings = PostgreSqlModule.FromValues(Values(
            host: "db.local", port: "6543", sslMode: "Require"));

        Assert.Equal("Maison", settings.Name);
        Assert.Equal("db.local", settings.Host);
        Assert.Equal(6543, settings.Port);
        Assert.Equal("Require", settings.SslMode);
    }

    [Fact]
    public void Le_test_signale_un_champ_obligatoire_manquant()
    {
        var feedback = PostgreSqlModule.TestConnection(Values(host: ""), null, new Host());

        Assert.True(feedback.IsError);
        Assert.Contains("hôte", feedback.Message);
    }

    [Fact]
    public void Le_test_signale_un_serveur_injoignable()
    {
        // Port 1 en boucle locale : le système refuse immédiatement la connexion.
        var feedback = PostgreSqlModule.TestConnection(
            Values(host: "127.0.0.1", port: "1"), string.Empty, new Host());

        Assert.True(feedback.IsError);
        Assert.Contains("Connexion PostgreSQL impossible", feedback.Message);
        Assert.Contains("127.0.0.1:1/trajets", feedback.Message);
    }

    private sealed class Host(IEnumerable<PluginStartupData>? startups = null,
        Func<UiDialog, UiResult?>? showDialog = null) : IPluginHost
    {
        private readonly PluginStartupData[] _startups = startups?.ToArray() ?? [];

        public IPluginUserInterface UserInterface { get; } = new UiStub(showDialog);
        public object? Result { get; set; }

        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];

        public IReadOnlyList<PluginStartupData> GetPluginStartupConfigurations(string pluginId) =>
            string.Equals(pluginId, "PostgreSQL", StringComparison.OrdinalIgnoreCase)
                ? _startups
                : [];

        public void Log(string message) { }

        public void Log(string message, LogLevel level) { }

        public void RaiseEvent(string name, string? payload) { }

        private sealed class UiStub(Func<UiDialog, UiResult?>? showDialog) : IPluginUserInterface
        {
            public UiResult? ShowDialog(UiDialog dialog) => showDialog?.Invoke(dialog);

            public void ShowMessage(string message, string title) { }

            public bool Confirm(string message, string title) => false;
        }
    }
}
