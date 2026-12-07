using System.Net;
using System.Net.Http.Headers;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.Bluelink;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class BluelinkModuleTests
{
    [Fact]
    public async Task Configuration_reaffiche_le_courriel_sans_divulguer_les_secrets()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            var original = new BluelinkSecrets("user@example.test", "password-secret", "client-secret",
                "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1));
            await store.UpdateAsync("account", _ => original);
            var ui = new DialogUi(dialog =>
            {
                var fields = dialog.Body.OfType<UiField>().ToDictionary(field => field.Key);
                Assert.Equal(original.Username, fields["Username"].Value);
                Assert.Null(fields["Password"].Value);
                Assert.Null(fields["ClientSecret"].Value);
                Assert.True(fields["Password"].HasStoredValue);
                Assert.True(fields["ClientSecret"].HasStoredValue);
                var values = ConfigurationValues(username: "", password: "");
                Assert.Null(dialog.Validate!(values));
                return values;
            });
            var calls = 0;
            var handler = new DelegateHandler(async (request, cancellationToken) =>
            {
                calls++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal(original.Username, body.RootElement.GetProperty("loginId").GetString());
                Assert.Equal(original.Password, body.RootElement.GetProperty("password").GetString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"responseHeader":{"responseCode":0},"result":{"token":{"accessToken":"new-token","expireIn":3600}}}""")
                };
            });
            await using var module = new BluelinkModule(new HttpClient(handler), store);
            var result = module.ConfigureStartup(ExistingConfiguration(), new Host(ui));

            Assert.NotNull(result);
            Assert.DoesNotContain(original.Username, result.Value);
            Assert.Equal(original, await store.ReadAsync("account"));
            await store.UpdateAsync("account", old =>
                old! with { AccessToken = null, RefreshToken = null, ExpiresAt = null });
            var host = new Host();
            await module.StartupAsync(result, host, CancellationToken.None);
            await module.ExecuteActionAsync(new PluginActionData("GetAccessToken", "", "account"), host, CancellationToken.None);
            Assert.Equal(1, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Username", "other@example.test")]
    [InlineData("Password", "new-password")]
    [InlineData("ClientSecret", "new-secret")]
    [InlineData("ClientId", "new-client")]
    [InlineData("BaseUrl", "other.example.test")]
    public async Task Configuration_modifiee_invalide_les_jetons_sans_changer_le_device(
        string key, string value)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user@example.test", "password-secret", "client-secret", "device", "access", "refresh",
                DateTimeOffset.UtcNow.AddHours(1)));
            var ui = new DialogUi(dialog =>
            {
                var values = ConfigurationValues(username: "user@example.test", password: "", key, value);
                Assert.Null(dialog.Validate!(values));
                return values;
            });
            await using var module = new BluelinkModule(new HttpClient(new StubHandler("{}")), store);
            Assert.NotNull(module.ConfigureStartup(ExistingConfiguration(), new Host(ui)));

            var secrets = await store.ReadAsync("account");
            Assert.NotNull(secrets);
            Assert.Equal("device", secrets.DeviceId);
            Assert.Null(secrets.AccessToken);
            Assert.Null(secrets.RefreshToken);
            Assert.Null(secrets.ExpiresAt);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Configuration_valide_les_champs_obligatoires_avant_enregistrement()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var ui = new DialogUi(dialog =>
            {
                var fields = dialog.Body.OfType<UiField>().ToDictionary(field => field.Key);
                Assert.False(fields["Password"].HasStoredValue);
                Assert.False(fields["ClientSecret"].HasStoredValue);
                Assert.NotNull(dialog.Validate!(ConfigurationValues(username: "", password: "")));
                Assert.NotNull(dialog.Validate(ConfigurationValues("user@example.test", "password", "ClientId", "")));
                Assert.NotNull(dialog.Validate(ConfigurationValues("user@example.test", "password", "BaseUrl", "mybluelink.ca/path")));
                Assert.Null(dialog.Validate(ConfigurationValues("user@example.test", "password")));
                return null;
            });
            await using var module = new BluelinkModule(new HttpClient(new StubHandler("{}")), new BluelinkSecretStore(directory));
            Assert.Null(module.ConfigureStartup(null, new Host(ui)));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static PluginStartupData ExistingConfiguration() =>
        new("BluelinkCanada", "account", JsonSerializer.Serialize(
            new BluelinkSettings("Test", "mybluelink.ca", "client", "-5", 30), BluelinkJson.Options), "account");

    private static UiResult ConfigurationValues(string username, string password, string? key = null, string? value = null)
    {
        var values = new Dictionary<string, string>
        {
            ["Name"] = "Test",
            ["BaseUrl"] = "mybluelink.ca",
            ["ClientId"] = "client",
            ["ClientSecret"] = "",
            ["Username"] = username,
            ["Password"] = password,
            ["Offset"] = "-5",
            ["Timeout"] = "30"
        };
        if (key is not null)
            values[key] = value ?? "";
        return new UiResult(values, new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
    }

    private sealed class DialogUi(Func<UiDialog, UiResult?> show) : IPluginUserInterface
    {
        public UiResult? ShowDialog(UiDialog dialog) => show(dialog);
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }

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
        Assert.Equal("application/json", handler.ContentType?.MediaType);
        Assert.Equal("utf-8", handler.ContentType?.CharSet);
        Assert.Equal(0, handler.ContentLength);
        Assert.Equal(12.5, Assert.IsType<JsonElement>(host.Result)
            .GetProperty("result").GetProperty("tripdetails")[0].GetProperty("distance").GetDouble());
        var joinedLogs = string.Join('\n', host.Logs);
        Assert.DoesNotContain("access-secret", joinedLogs);
        Assert.DoesNotContain("refresh-secret", joinedLogs);
        Assert.DoesNotContain("client-secret", joinedLogs);
        Assert.DoesNotContain("password-secret", joinedLogs);
    }

    [Fact]
    public async Task L_action_etat_du_vehicule_appelle_lstvhclsts_avec_le_vehicle_id()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets(
                    "user@example.test", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var handler = new StubHandler(
                """{"responseHeader":{"responseCode":0},"result":{"odometer":{"value":12345}}}""");
            await using var module = new BluelinkModule(new HttpClient(handler), secrets);
            var host = new Host();
            await StartAccount(module, host, "mybluelink.ca");

            await module.ExecuteActionAsync(
                new PluginActionData("GetVehicleStatus", "vehicle-1234", "account"),
                host, CancellationToken.None);

            Assert.Contains(module.Actions, action =>
                action.Id == "GetVehicleStatus" && action.SupportsResultVariable);
            Assert.Equal("https://mybluelink.ca/tods/api/lstvhclsts", handler.RequestUri?.AbsoluteUri);
            Assert.Equal("access-secret", handler.Header("accessToken"));
            Assert.Equal("vehicle-1234", handler.Header("vehicleId"));
            Assert.Equal(12345, Assert.IsType<JsonElement>(host.Result)
                .GetProperty("result").GetProperty("odometer").GetProperty("value").GetInt32());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Une_erreur_7999_est_signalee_avec_la_description_du_serveur()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var handler = new StubHandler("""{"error":{"errorCode":"7999","errorDesc":"We apologize, but your request could not be processed. Please try again later."},"responseHeader":{"responseCode":1,"responseDesc":"Failure"}}""");
            await using var module = new BluelinkModule(new HttpClient(handler), secrets);
            var host = new Host();
            await StartAccount(module, host, "mybluelink.ca");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetEvTripDetails", "vehicle-1234", "account"),
                    host, CancellationToken.None));

            Assert.Contains("errorCode=7999", error.Message);
            Assert.Contains("request could not be processed", error.Message);
            Assert.Contains("refus générique", error.Message);
            Assert.Equal("https://mybluelink.ca/tods/api/alerts/maintenance/evTripDetails",
                handler.RequestUri?.AbsoluteUri);
            Assert.Equal("vehicle-1234", handler.Header("vehicleId"));
            Assert.DoesNotContain("access-secret", error.Message);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("2a03b3f31c4d93fa-YUL", "CF-Ray=2a03b3f31c4d93fa-YUL")]
    [InlineData("access-secret", "CF-Ray=présent (masqué)")]
    public async Task Une_reponse_cloudflare_non_json_expose_des_diagnostics_sans_secrets(
        string ray, string expectedRay)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user@example.test", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = GzipContent(
                    """<!doctype html><html><title>Just a moment...</title><span class="cf-error-code">1020</span>password-secret</html>""",
                    "text/html"),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://redirect.example.test/challenge")
            };
            response.Headers.TryAddWithoutValidation("Server", "cloudflare secret-server");
            response.Headers.TryAddWithoutValidation("CF-Ray", ray);
            response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "secret-cookie");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            await using var module = new BluelinkModule(new HttpClient(new ResponseHandler(response)), secrets);
            var settings = JsonSerializer.Serialize(new
            {
                Name = "Hyundai", BaseUrl = "mybluelink.ca", ClientId = "client",
                Offset = "-5", TimeoutSeconds = 30
            }, BluelinkJson.Options);
            var host = new Host();
            await module.StartupAsync(new PluginStartupData("BluelinkCanada", "account", settings, "account"),
                host, CancellationToken.None);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"),
                    host, CancellationToken.None));

            Assert.Contains("HTTP 403", error.Message);
            Assert.Contains("Cloudflare=True", error.Message);
            var logs = string.Join('\n', host.Logs);
            Assert.Contains("Content-Type=text/html", logs);
            Assert.Contains("Content-Encoding=gzip", logs);
            Assert.Contains("Retry-After=120 s", logs);
            Assert.Contains("redirection=oui", logs);
            Assert.Contains("hôte changé=oui", logs);
            Assert.Contains(expectedRay, logs);
            Assert.Contains("cf-mitigated=challenge", logs);
            Assert.Contains("HTML=True", logs);
            Assert.Contains("indices challenge=True", logs);
            Assert.Contains("indice blocage 1020=True", logs);
            foreach (var secret in new[] { "password-secret", "client-secret", "access-secret", "refresh-secret",
                                          "stable-device", "secret-cookie", "secret-server" })
            {
                Assert.DoesNotContain(secret, logs);
                Assert.DoesNotContain(secret, error.Message);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("<title>Attention Required! | Cloudflare</title>", true)]
    [InlineData("<h1>Sorry, you have been blocked</h1>", true)]
    [InlineData("<h2>Why have I been blocked?</h2>", true)]
    [InlineData("<title>Forbidden</title>", false)]
    public async Task Une_page_403_indique_un_eventuel_blocage_sans_reveler_son_contenu(
        string page, bool blocked)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user", "password-secret", "client", "device",
                    "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = GzipContent($"<html>{page}password-secret</html>", "text/html")
            };
            response.Headers.TryAddWithoutValidation("CF-Ray", "2a03b3f31c4d93fa-YUL");
            await using var module = new BluelinkModule(new HttpClient(new ResponseHandler(response)), secrets);
            var host = new Host();
            await StartAccount(module, host, $"{Path.GetFileName(directory)}.example.test");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"), host, CancellationToken.None));

            var logs = string.Join('\n', host.Logs);
            Assert.Contains($"indice page de blocage={blocked}", logs);
            Assert.DoesNotContain(page, logs);
            Assert.DoesNotContain("password-secret", logs);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Une_reponse_non_json_sans_cloudflare_signale_le_contenu_compresse()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user", "password", "client-secret", "device",
                    "access-token", "refresh-token", DateTimeOffset.UtcNow.AddHours(1)));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = GzipContent("not-json", "application/octet-stream")
            };
            await using var module = new BluelinkModule(new HttpClient(new ResponseHandler(response)), secrets);
            var settings = JsonSerializer.Serialize(new
            {
                Name = "Test", BaseUrl = "mybluelink.ca", ClientId = "client",
                Offset = "-5", TimeoutSeconds = 30
            }, BluelinkJson.Options);
            var host = new Host();
            await module.StartupAsync(new PluginStartupData("BluelinkCanada", "account", settings, "account"),
                host, CancellationToken.None);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"),
                    host, CancellationToken.None));

            Assert.Contains("HTTP 200", error.Message);
            Assert.Contains("Cloudflare=False", error.Message);
            var logs = string.Join('\n', host.Logs);
            Assert.Contains("Content-Type=application/octet-stream", logs);
            Assert.Contains("Content-Encoding=gzip", logs);
            Assert.Contains("CF-Ray=absent", logs);
            Assert.Contains("redirection=inconnue", logs);
            Assert.DoesNotContain("not-json", logs);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    public async Task Une_reponse_json_compressee_est_decodee(string encoding)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password", "client", "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = CompressedContent("""{"responseHeader":{"responseCode":0},"result":{"value":"ok"}}""",
                    "application/json", encoding)
            };
            await using var module = new BluelinkModule(new HttpClient(new ResponseHandler(response)), store);
            var host = new Host();
            await StartAccount(module, host, $"{Path.GetFileName(directory)}.example.test");
            await module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"), host, CancellationToken.None);
            Assert.Equal("ok", Assert.IsType<JsonElement>(host.Result).GetProperty("result").GetProperty("value").GetString());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static HttpContent GzipContent(string value, string contentType) =>
        CompressedContent(value, contentType, "gzip");

    private static HttpContent CompressedContent(string value, string contentType, string encoding)
    {
        using var buffer = new MemoryStream();
        using (Stream compressor = encoding == "gzip"
                   ? new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true)
                   : new ZLibStream(buffer, CompressionMode.Compress, leaveOpen: true))
            compressor.Write(Encoding.UTF8.GetBytes(value));
        var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Headers.ContentEncoding.Add(encoding);
        return content;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Une_limite_sur_refresh_bloque_la_connexion_et_survit_au_redemarrage(bool json)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password-secret", "client-secret", "device", "access-secret",
                "refresh-secret", DateTimeOffset.UtcNow.AddMinutes(-1)));
            var clock = new FakeClock();
            var calls = new List<string>();
            var handler = new DelegateHandler((request, _) =>
            {
                calls.Add(request.RequestUri!.AbsolutePath);
                var response = calls.Count == 1
                    ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent(json ? """{"error":"password-secret"}""" : "password-secret")
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"responseHeader":{"responseCode":0},"result":{"accessToken":"new-token","expireIn":3600}}""")
                    };
                if (calls.Count == 1)
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2483));
                return Task.FromResult(response);
            });
            var host = new Host();
            var authority = $"{Path.GetFileName(directory)}.example.test";
            await using var module = new BluelinkModule(new HttpClient(handler), store, clock);
            await StartAccount(module, host, authority);
            var action = new PluginActionData("GetAccessToken", "", "account");

            var warning = await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                module.ExecuteActionAsync(action, host, CancellationToken.None));
            Assert.Contains("429", warning.Message);
            Assert.DoesNotContain("password-secret", warning.Message);
            Assert.DoesNotContain("password-secret", string.Join('\n', host.Logs));
            Assert.Equal(["/tods/api/gtothbyrftkn"], calls);
            Assert.Equal(clock.Now.AddSeconds(2483),
                (await new BluelinkSecretStore(directory).ReadRateLimitAsync(authority))!.RetryAt);
            await module.ResetAsync();
            await StartAccount(module, host, authority);
            await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                module.ExecuteActionAsync(action, host, CancellationToken.None));

            await using var reloaded = new BluelinkModule(new HttpClient(handler), new BluelinkSecretStore(directory), clock);
            await StartAccount(reloaded, host, authority);
            clock.Now = clock.Now.AddSeconds(2482);
            await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                reloaded.ExecuteActionAsync(action, host, CancellationToken.None));
            Assert.Single(calls);
            clock.Now = clock.Now.AddSeconds(1);
            await reloaded.ExecuteActionAsync(action, host, CancellationToken.None);
            Assert.Equal(["/tods/api/gtothbyrftkn", "/tods/api/gtothbyrftkn"], calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("absent", 60)]
    [InlineData("invalid", 60)]
    [InlineData("zero", 60)]
    [InlineData("past", 60)]
    [InlineData("date", 37)]
    public async Task Une_limite_utilise_la_date_du_serveur_ou_un_delai_par_defaut(string header, int seconds)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password", "client", "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            var clock = new FakeClock();
            var calls = 0;
            var handler = new DelegateHandler((_, _) =>
            {
                var response = new HttpResponseMessage(++calls == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"responseHeader":{"responseCode":0},"result":{}}""")
                };
                if (calls == 1 && header == "date")
                {
                    response.Headers.Date = clock.Now.AddMinutes(5);
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(response.Headers.Date.Value.AddSeconds(seconds));
                }
                else if (calls == 1 && header == "invalid")
                    response.Headers.TryAddWithoutValidation("Retry-After", "invalid");
                else if (calls == 1 && header == "zero")
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                else if (calls == 1 && header == "past")
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(clock.Now.AddSeconds(-1));
                return Task.FromResult(response);
            });
            var host = new Host();
            var authority = $"{Path.GetFileName(directory)}.example.test";
            await using var module = new BluelinkModule(new HttpClient(handler), store, clock);
            await StartAccount(module, host, authority);
            var action = new PluginActionData("GetVehicles", "", "account");
            var warning = await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                module.ExecuteActionAsync(action, host, CancellationToken.None));
            if (header != "date")
                Assert.Contains("60 secondes", warning.Message);
            clock.Now = clock.Now.AddSeconds(seconds - 1);
            await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                module.ExecuteActionAsync(action, host, CancellationToken.None));
            Assert.Equal(1, calls);
            clock.Now = clock.Now.AddSeconds(1);
            await module.ExecuteActionAsync(action, host, CancellationToken.None);
            Assert.Equal(2, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Requetes_concurrentes_de_modules_differents_sont_bloquees_apres_429()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password", "client", "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var handler = new DelegateHandler(async (_, cancellationToken) =>
            {
                Interlocked.Increment(ref calls);
                started.SetResult();
                await release.Task.WaitAsync(cancellationToken);
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
                return response;
            });
            var host1 = new Host();
            var host2 = new Host();
            var clock = new FakeClock();
            var authority = $"{Path.GetFileName(directory)}.example.test";
            await using var module1 = new BluelinkModule(new HttpClient(handler, false), store, clock);
            await using var module2 = new BluelinkModule(new HttpClient(handler, false), new BluelinkSecretStore(directory), clock);
            await StartAccount(module1, host1, authority);
            await StartAccount(module2, host2, authority);
            var action = new PluginActionData("GetVehicles", "", "account");
            var first = module1.ExecuteActionAsync(action, host1, CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = module2.ExecuteActionAsync(action, host2, CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            var cancelled = module2.ExecuteActionAsync(action, new Host(), cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            release.SetResult();
            await Assert.ThrowsAsync<PluginActionWarningException>(() => first);
            await Assert.ThrowsAsync<PluginActionWarningException>(() => second);
            Assert.Equal(1, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Limite_enregistree_est_restauree_avant_toute_requete()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password", "client", "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            var clock = new FakeClock();
            var authority = $"{Path.GetFileName(directory)}.example.test";
            await store.UpdateRateLimitAsync(authority, clock.Now.AddMinutes(1));
            var calls = 0;
            var handler = new DelegateHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            var host = new Host();
            await using var module = new BluelinkModule(new HttpClient(handler), new BluelinkSecretStore(directory), clock);
            await StartAccount(module, host, authority);
            await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"), host, CancellationToken.None));
            Assert.Equal(0, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Echec_de_sauvegarde_est_signale_et_limite_reste_active_en_memoire()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var store = new BluelinkSecretStore(directory);
            await store.UpdateAsync("account", _ => new BluelinkSecrets(
                "user", "password", "client", "device", "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
            File.WriteAllText(Path.Combine(directory, "rate-limits"), "not a directory");
            var authority = $"{Path.GetFileName(directory)}.example.test";
            var clock = new FakeClock();
            var calls = 0;
            var handler = new DelegateHandler((_, _) =>
            {
                calls++;
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
                return Task.FromResult(response);
            });
            var host = new Host();
            await using var module = new BluelinkModule(new HttpClient(handler, false), store, clock);
            await StartAccount(module, host, authority);
            var action = new PluginActionData("GetVehicles", "", "account");
            await Assert.ThrowsAnyAsync<IOException>(() => module.ExecuteActionAsync(action, host, CancellationToken.None));
            await using var reloaded = new BluelinkModule(new HttpClient(handler, false), new BluelinkSecretStore(directory), clock);
            await StartAccount(reloaded, host, authority);
            await Assert.ThrowsAsync<PluginActionWarningException>(() =>
                reloaded.ExecuteActionAsync(action, host, CancellationToken.None));
            Assert.Equal(1, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Le_vehicle_id_developpe_depuis_une_variable_est_envoye()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user@example.test", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var handler = new StubHandler("""{"responseHeader":{"responseCode":0},"result":{"tripdetails":[]}}""");
            await using var module = new BluelinkModule(new HttpClient(handler), secrets);
            var host = new Host { Expand = _ => "vehicle-1234" };
            await StartAccount(module, host, "mybluelink.ca");

            await module.ExecuteActionAsync(
                new PluginActionData("GetEvTripDetails",
                    "{{$eg.variable.vehicules.result.vehicles[0].vehicleId}}", "account"),
                host, CancellationToken.None);

            Assert.Equal("vehicle-1234", handler.Header("vehicleId"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Un_vehicle_id_non_developpe_est_refuse_sans_appel()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user@example.test", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var calls = 0;
            var handler = new DelegateHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            await using var module = new BluelinkModule(new HttpClient(handler), secrets);
            var host = new Host();
            await StartAccount(module, host, "mybluelink.ca");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(
                    new PluginActionData("GetEvTripDetails",
                        "{{$eg.variable.vehicules.result.vehicles[0].vehicleId}}", "account"),
                    host, CancellationToken.None));

            Assert.Contains("non développé", error.Message);
            Assert.Equal(0, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Une_page_de_blocage_cloudflare_remplace_le_client_http_et_reessaye()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user@example.test", "password-secret", "client-secret", "stable-device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var blockedCalls = 0;
            var blocked = new DelegateHandler((_, _) =>
            {
                blockedCalls++;
                return Task.FromResult(BlockedResponse());
            });
            var healthyCalls = 0;
            var healthy = new DelegateHandler((_, _) =>
            {
                healthyCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"responseHeader":{"responseCode":0},"result":{"tripdetails":[{"distance":3.5}]}}""")
                });
            });
            var replacements = new Queue<HttpClient>([new HttpClient(healthy)]);
            await using var module = new BluelinkModule(
                new HttpClient(blocked), secrets, null, () => replacements.Dequeue());
            var host = new Host();
            await StartAccount(module, host, "mybluelink.ca");

            await module.ExecuteActionAsync(
                new PluginActionData("GetEvTripDetails", "vehicle-1234", "account"),
                host, CancellationToken.None);

            Assert.Equal(1, blockedCalls);
            Assert.Equal(1, healthyCalls);
            Assert.Equal(3.5, Assert.IsType<JsonElement>(host.Result)
                .GetProperty("result").GetProperty("tripdetails")[0].GetProperty("distance").GetDouble());
            var logs = string.Join('\n', host.Logs);
            Assert.Contains("client HTTP remplacé", logs);
            Assert.DoesNotContain("password-secret", logs);
            Assert.DoesNotContain("access-secret", logs);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Un_blocage_persistant_echoue_apres_un_seul_nouvel_essai()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-bluelink-{Guid.NewGuid():N}");
        try
        {
            var secrets = new BluelinkSecretStore(directory);
            await secrets.UpdateAsync("account", _ =>
                new BluelinkSecrets("user", "password-secret", "client-secret", "device",
                    "access-secret", "refresh-secret", DateTimeOffset.UtcNow.AddHours(1)));
            var calls = 0;
            var blocked = new DelegateHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(BlockedResponse());
            });
            await using var module = new BluelinkModule(
                new HttpClient(blocked), secrets, null, () => new HttpClient(blocked));
            var host = new Host();
            await StartAccount(module, host, "mybluelink.ca");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                module.ExecuteActionAsync(new PluginActionData("GetVehicles", "", "account"),
                    host, CancellationToken.None));

            Assert.Contains("HTTP 403", error.Message);
            Assert.Contains("blocage Cloudflare persiste", error.Message);
            Assert.Equal(2, calls);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Le_client_http_du_plugin_ne_reprend_pas_les_sessions_tls()
    {
        using var handler = BluelinkModule.CreateHttpHandler();

        Assert.False(handler.SslOptions.AllowTlsResume);
    }

    private static HttpResponseMessage BlockedResponse()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = GzipContent(
                "<!doctype html><html><title>Attention Required! | Cloudflare</title>" +
                "<h2>Why have I been blocked?</h2></html>", "text/html")
        };
        response.Headers.TryAddWithoutValidation("CF-Ray", "2a03b3f31c4d93fa-YUL");
        return response;
    }

    private static Task StartAccount(BluelinkModule module, Host host, string authority)
    {
        var settings = JsonSerializer.Serialize(new
        {
            Name = "Test", BaseUrl = authority, ClientId = "client", Offset = "-5", TimeoutSeconds = 30
        }, BluelinkJson.Options);
        return module.StartupAsync(new PluginStartupData("BluelinkCanada", "account", settings, "account"),
            host, CancellationToken.None);
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class ResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response);
    }

    private sealed class StubHandler(string responseBody) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public HttpRequestHeaders? Headers { get; private set; }
        public MediaTypeHeaderValue? ContentType { get; private set; }
        public long? ContentLength { get; private set; }

        public string? Header(string name) =>
            Headers!.TryGetValues(name, out var values) ? values.Single() : null;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Headers = request.Headers;
            ContentType = request.Content?.Headers.ContentType;
            ContentLength = request.Content?.Headers.ContentLength;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class Host(IPluginUserInterface? userInterface = null) : IPluginHost
    {
        public Func<string, string>? Expand { get; init; }
        public string ExpandTemplate(string template) => Expand?.Invoke(template) ?? template;
        public IPluginUserInterface UserInterface => userInterface ?? throw new NotSupportedException();
        public List<string> Logs { get; } = [];
        public object? Result { get; set; }
        public void Log(string message) => Logs.Add(message);
        public void Log(string message, LogLevel level) => Logs.Add(message);
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
