using EventGhostDotNet.PluginContracts;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class UiContractTests
{
    [Fact]
    public void UiResult_expose_les_valeurs_et_les_collections()
    {
        var result = new UiResult(
            new Dictionary<string, string> { ["IncludeSystemInfo"] = "true", ["Count"] = "3" },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>
            {
                ["Sources"] = [new Dictionary<string, string> { ["Path"] = @"C:\Images" }]
            });

        Assert.True(result.GetBoolean("IncludeSystemInfo"));
        Assert.Equal(3, result.GetInteger("Count"));
        Assert.Equal(new[] { @"C:\Images" }, result.GetItemValues("Sources", "Path"));
        Assert.Empty(result.GetItems("Inconnue"));
    }

    [Fact]
    public void Un_hote_sans_interface_refuse_les_dialogues_declaratifs()
    {
        IPluginUserInterface userInterface = new HeadlessUserInterface();

        Assert.Throws<NotSupportedException>(() => userInterface.ShowDialog(new UiDialog("Test", [])));
    }

    private sealed class HeadlessUserInterface : IPluginUserInterface
    {
        public void ShowMessage(string message, string title)
        {
        }

        public bool Confirm(string message, string title) => false;
    }
}
