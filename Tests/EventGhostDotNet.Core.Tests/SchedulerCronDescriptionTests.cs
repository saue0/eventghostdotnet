using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.Scheduler;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class SchedulerCronDescriptionTests
{
    [Theory]
    [InlineData("0 * * * *", "À la minute 0 de chaque heure chaque jour (heure locale).")]
    [InlineData("*/15 * * * *", "Aux minutes 0, 15, 30, 45 de chaque heure chaque jour (heure locale).")]
    [InlineData("5-10/2 8-9 * FEB,DEC *",
        "Aux minutes 5, 7, 9 des heures 8, 9 ; mois : février, décembre (heure locale).")]
    [InlineData("30 8 * * MON-FRI",
        "À 08:30 ; jour de semaine : lundi, mardi, mercredi, jeudi, vendredi (heure locale).")]
    [InlineData("0 0 1 JAN,MAR MON",
        "À 00:00 ; jour du mois : 1 ou jour de semaine : lundi ; mois : janvier, mars (heure locale).")]
    [InlineData("0 0 */10 * SUN,7",
        "À 00:00 ; jour du mois : 1, 11, 21, 31 ; jour de semaine : dimanche (heure locale).")]
    [InlineData("0 0 */2147483647 * *",
        "À 00:00 ; jour du mois : 1 (heure locale).")]
    public void Description_reflète_les_valeurs_interprétées(string expression, string expected)
    {
        Assert.Equal(expected, SchedulerDialogs.DescribeCron(expression));
    }

    [Fact]
    public void Expression_invalide_affiche_l_erreur_du_parseur()
    {
        var description = SchedulerDialogs.DescribeCron("99 * * * *");

        Assert.Contains("Expression invalide", description);
        Assert.Contains("minute", description);
        Assert.Contains("59", description);
    }

    [Fact]
    public void Liste_des_planifications_affiche_la_description_cron()
    {
        var schedule = new SchedulerModule.Schedule(
            "Cron", "", "", "", 0, "Schedule.Event", Cron: "0 * * * *");

        Assert.Equal(
            "Cron 0 * * * * — À la minute 0 de chaque heure chaque jour (heure locale). → Schedule.Event",
            SchedulerModule.DescribeSchedule(schedule));
    }

    [Fact]
    public void Aide_cron_suit_la_saisie_et_le_type_de_planification()
    {
        var ui = new CaptureUi();
        SchedulerDialogs.ConfigureSchedules(new Host(ui), []);
        var collection = Assert.IsType<UiCollection>(Assert.Single(ui.Dialog!.Body));
        var scheduleDialog = collection.Actions[0].FollowUp!(new Dictionary<string, string>())!;
        var field = scheduleDialog.Body.OfType<UiField>().Single(field => field.Key == "Cron");
        var values = new Dictionary<string, string> { ["Kind"] = "Cron", ["Cron"] = "0 * * * *" };

        Assert.True(field.VisibleWhen!(values));
        Assert.Contains("minute 0", field.Hint!(values));
        values["Cron"] = "30 8 * * *";
        Assert.Contains("08:30", field.Hint(values));
        values["Cron"] = "incorrect";
        Assert.Contains("Expression invalide", field.Hint(values));
        values["Kind"] = "Daily";
        Assert.False(field.VisibleWhen(values));
    }

    private sealed class CaptureUi : IPluginUserInterface
    {
        public UiDialog? Dialog { get; private set; }
        public UiResult? ShowDialog(UiDialog dialog) { Dialog = dialog; return null; }
        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }

    private sealed class Host(IPluginUserInterface userInterface) : IPluginHost
    {
        public IPluginUserInterface UserInterface => userInterface;
        public void Log(string message) { }
        public void RaiseEvent(string name, string? payload) { }
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }
}
