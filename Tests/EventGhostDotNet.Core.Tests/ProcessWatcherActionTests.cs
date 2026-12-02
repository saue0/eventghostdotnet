using System.Diagnostics;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.ProcessWatcher;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class ProcessWatcherActionTests
{
    [Fact]
    public void Configuration_conserve_le_programme_et_les_parametres()
    {
        var ui = new ResultUi(new UiResult(
            new Dictionary<string, string>
            {
                ["Executable"] = @" C:\Tools\outil.exe ",
                ["Arguments"] = " --mode test "
            },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>()));
        var module = new ProcessWatcherModule();

        var action = module.ConfigureAction("LaunchProcess", null, new Host(ui));

        Assert.NotNull(action);
        Assert.Equal("LaunchProcess", action.ActionId);
        Assert.Equal(@"C:\Tools\outil.exe", action.Target);
        Assert.Equal("--mode test", action.Value);
        Assert.Equal(@"Lancer C:\Tools\outil.exe --mode test", module.DescribeAction(action));
        Assert.Equal(UiFieldKind.Path,
            ui.Dialog!.Body.OfType<UiField>().Single(field => field.Key == "Executable").Kind);
    }

    [Fact]
    public void Configuration_refuse_un_programme_vide()
    {
        var ui = new CaptureUi();
        var module = new ProcessWatcherModule();
        module.ConfigureAction("LaunchProcess", null, new Host(ui));
        var result = new UiResult(
            new Dictionary<string, string> { ["Executable"] = " ", ["Arguments"] = "" },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());

        Assert.Equal("Indiquez le programme ou la commande à lancer.", ui.Dialog!.Validate!(result));
    }

    [Fact]
    public void StartInfo_transmet_la_ligne_de_parametres_et_le_dossier_absolu()
    {
        var info = ProcessWatcherModule.CreateStartInfo(
            @"C:\Program Files\Exemple\app.exe", "\"un fichier.txt\" /quiet");

        Assert.Equal(@"C:\Program Files\Exemple\app.exe", info.FileName);
        Assert.Equal("\"un fichier.txt\" /quiet", info.Arguments);
        Assert.Equal(@"C:\Program Files\Exemple", info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public void StartInfo_refuse_un_programme_vide()
    {
        Assert.Throws<InvalidOperationException>(
            () => ProcessWatcherModule.CreateStartInfo(" ", "--a"));
    }

    [Fact]
    public void Configuration_de_verification_normalise_et_valide_le_nom()
    {
        var ui = new ResultUi(new UiResult(
            new Dictionary<string, string> { ["ProcessName"] = " Notepad.EXE " },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>()));
        var module = new ProcessWatcherModule();

        var action = module.ConfigureAction("IsProcessRunning", null, new Host(ui));

        Assert.NotNull(action);
        Assert.Equal("Notepad", action.Target);
        Assert.Equal("Vérifier si Notepad est actif", module.DescribeAction(action));
        Assert.Null(ui.Dialog!.Validate!(new UiResult(
            new Dictionary<string, string> { ["ProcessName"] = "notepad.exe" },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>())));
        foreach (var name in new[] { " ", ".exe", @"C:\Tools\app.exe" })
        {
            var result = new UiResult(
                new Dictionary<string, string> { ["ProcessName"] = name },
                new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
            Assert.NotNull(ui.Dialog.Validate(result));
        }
    }

    [Fact]
    public async Task Verification_retourne_la_presence_du_processus()
    {
        using var current = Process.GetCurrentProcess();
        var host = new Host(new CaptureUi());
        var module = new ProcessWatcherModule();

        await module.ExecuteActionAsync(
            new PluginActionData("IsProcessRunning", "", $" {current.ProcessName}.exe "), host, CancellationToken.None);
        Assert.Equal(true, host.Result);
        Assert.False(MacroConditionEvaluator.Evaluate(MacroValueFormatter.Format(host.Result), IfOperator.Equals, "False"));

        await module.ExecuteActionAsync(
            new PluginActionData("IsProcessRunning", "", $"egdn-{Guid.NewGuid():N}"), host, CancellationToken.None);
        Assert.Equal(false, host.Result);
        Assert.True(MacroConditionEvaluator.Evaluate(MacroValueFormatter.Format(host.Result), IfOperator.Equals, "False"));
    }

    [Fact]
    public async Task Verification_refuse_une_configuration_invalide_et_respecte_annulation()
    {
        var host = new Host(new CaptureUi());
        var module = new ProcessWatcherModule();
        await Assert.ThrowsAsync<InvalidOperationException>(() => module.ExecuteActionAsync(
            new PluginActionData("IsProcessRunning", "", ".exe"), host, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => module.ExecuteActionAsync(
            new PluginActionData("IsProcessRunning", "", "notepad"), host, new CancellationToken(true)));
    }

    [Theory]
    [InlineData("StopProcess")]
    [InlineData("RestartProcess")]
    [InlineData("WaitForProcess")]
    [InlineData("GetProcessIds")]
    public void Configuration_des_nouvelles_actions(string actionId)
    {
        var ui = new ResultUi(new UiResult(
            new Dictionary<string, string> { ["ProcessName"] = " outil.exe ", ["GraceSeconds"] = "3" },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>()));
        var module = new ProcessWatcherModule();
        var action = module.ConfigureAction(actionId, null, new Host(ui));
        Assert.NotNull(action);
        Assert.Equal("outil", action.Target);
        Assert.Contains("outil", module.DescribeAction(action));
        if (actionId is "StopProcess" or "RestartProcess")
        {
            Assert.Equal("3", action.Value);
            Assert.NotNull(ui.Dialog!.Validate!(new UiResult(
                new Dictionary<string, string> { ["ProcessName"] = "outil", ["GraceSeconds"] = "-1" },
                new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>())));
        }
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\app.exe\" \"un fichier.txt\" /quiet", "\"un fichier.txt\" /quiet")]
    [InlineData("app.exe --test", "--test")]
    [InlineData("\"app.exe\"", "")]
    public void Capture_conserve_les_arguments(string commandLine, string expected) =>
        Assert.Equal(expected, ProcessRestartInfo.ExtractArguments(commandLine));

    [Fact]
    public async Task Actions_sur_processus_absent_et_validation()
    {
        var module = new ProcessWatcherModule();
        var host = new Host(new CaptureUi());
        var name = $"egdn-{Guid.NewGuid():N}";
        await module.ExecuteActionAsync(new("GetProcessIds", "", name), host, CancellationToken.None);
        Assert.Equal("[]", host.Result);
        await module.ExecuteActionAsync(new("WaitForProcess", "", name), host, CancellationToken.None);
        await module.ExecuteActionAsync(new("StopProcess", "0", name), host, CancellationToken.None);
        await module.ExecuteActionAsync(new("RestartProcess", "0", name), host, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            module.ExecuteActionAsync(new("StopProcess", "-1", name), host, CancellationToken.None));
    }

    [Fact]
    public async Task Identifie_attend_et_arrete_uniquement_un_processus_de_test()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new TestProcess();
        var process = fixture.Start("/d /q /k", redirectInput: true);
        var module = new ProcessWatcherModule();
        var host = new Host(new CaptureUi());
        await module.ExecuteActionAsync(new("GetProcessIds", "", fixture.Name), host, CancellationToken.None);
        Assert.Equal($"[{process.Id}]", host.Result);

        using var cancelled = new CancellationTokenSource();
        var waiting = module.ExecuteActionAsync(new("WaitForProcess", "", fixture.Name), host, cancelled.Token);
        Assert.False(waiting.IsCompleted);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        await module.ExecuteActionAsync(new("StopProcess", "0", fixture.Name), host, CancellationToken.None);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Arret_attend_le_delai_et_traite_toutes_les_instances()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new TestProcess();
        var first = fixture.Start("/d /q /k", redirectInput: true);
        var second = fixture.Start("/d /q /k", redirectInput: true);
        var module = new ProcessWatcherModule();
        var host = new Host(new CaptureUi());
        await module.ExecuteActionAsync(new("GetProcessIds", "", fixture.Name), host, CancellationToken.None);
        Assert.Equal($"[{string.Join(",", new[] { first.Id, second.Id }.Order())}]", host.Result);

        var timer = Stopwatch.StartNew();
        await module.ExecuteActionAsync(new("StopProcess", "1", fixture.Name), host, CancellationToken.None);
        Assert.True(timer.Elapsed >= TimeSpan.FromMilliseconds(800));
        Assert.True(first.HasExited);
        Assert.True(second.HasExited);
    }

    [Fact]
    public async Task Attente_se_termine_quand_les_instances_initiales_se_terminent()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new TestProcess();
        var process = fixture.Start("/d /q /k", redirectInput: true);
        var wait = new ProcessWatcherModule().ExecuteActionAsync(
            new("WaitForProcess", "", fixture.Name), new Host(new CaptureUi()), CancellationToken.None);
        Assert.False(wait.IsCompleted);
        await process.StandardInput.WriteLineAsync("exit");
        await wait.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Arret_refuse_le_processus_de_l_application()
    {
        using var process = Process.GetCurrentProcess();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ProcessWatcherModule().ExecuteActionAsync(
            new("StopProcess", "0", process.ProcessName), new Host(new CaptureUi()), CancellationToken.None));
    }

    [Fact]
    public async Task Redemarre_chaque_instance_avec_ses_arguments()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new TestProcess();
        var first = fixture.Start("/d /q /c ping -n 8 127.0.0.1 >nul");
        var second = fixture.Start("/d /q /c ping -n 9 127.0.0.1 >nul");
        var module = new ProcessWatcherModule();
        var host = new Host(new CaptureUi());
        var restarted = new List<Process>();
        try
        {
            Assert.Equal("/d /q /c ping -n 8 127.0.0.1 >nul", ProcessRestartInfo.Capture(first).Arguments);
            await module.ExecuteActionAsync(new("RestartProcess", "0", fixture.Name), host, CancellationToken.None);
            foreach (var message in host.Messages.Where(message => message.StartsWith("Processus redémarré :")))
            {
                var pidText = message[(message.LastIndexOf("(PID ", StringComparison.Ordinal) + 5)..^2];
                restarted.Add(Process.GetProcessById(int.Parse(pidText)));
            }
            Assert.Equal(2, restarted.Count);
            Assert.True(first.HasExited);
            Assert.True(second.HasExited);
            Assert.All(restarted, process => Assert.Equal(fixture.Name, process.ProcessName));
            Assert.Equal(
                new[] { "/d /q /c ping -n 8 127.0.0.1 >nul", "/d /q /c ping -n 9 127.0.0.1 >nul" },
                restarted.Select(process => ProcessRestartInfo.Capture(process).Arguments).Order().ToArray());
        }
        finally
        {
            foreach (var process in restarted)
            {
                if (!process.HasExited)
                    process.Kill();
                process.WaitForExit();
                process.Dispose();
            }
        }
    }

    private sealed class TestProcess : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"egdn-{Guid.NewGuid():N}.exe");
        private readonly List<Process> _processes = [];

        public TestProcess() => File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), _path);
        public string Name => Path.GetFileNameWithoutExtension(_path);

        public Process Start(string arguments, bool redirectInput = false)
        {
            var process = Process.Start(new ProcessStartInfo(_path, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = redirectInput
            }) ?? throw new InvalidOperationException("Impossible de lancer le processus de test.");
            _processes.Add(process);
            return process;
        }

        public void Dispose()
        {
            foreach (var process in _processes)
            {
                if (!process.HasExited)
                    process.Kill();
                process.WaitForExit();
                process.Dispose();
            }
            File.Delete(_path);
        }
    }

    private sealed class Host(IPluginUserInterface userInterface) : IPluginHost
    {
        public IPluginUserInterface UserInterface => userInterface;
        public object? Result { get; set; }
        public List<string> Messages { get; } = [];
        public void Log(string message) => Messages.Add(message);
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }

    private sealed class ResultUi(UiResult result) : IPluginUserInterface
    {
        public UiDialog? Dialog { get; private set; }
        public UiResult? ShowDialog(UiDialog dialog) { Dialog = dialog; return result; }
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }

    private sealed class CaptureUi : IPluginUserInterface
    {
        public UiDialog? Dialog { get; private set; }
        public UiResult? ShowDialog(UiDialog dialog) { Dialog = dialog; return null; }
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }
}
