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

    private sealed class Host(IPluginUserInterface userInterface) : IPluginHost
    {
        public IPluginUserInterface UserInterface => userInterface;
        public void Log(string message) { }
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
