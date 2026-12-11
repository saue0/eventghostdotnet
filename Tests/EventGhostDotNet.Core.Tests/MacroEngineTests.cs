using System.Text.Json;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class MacroEngineTests
{
    [Fact]
    public async Task File_execute_evenements_et_demandes_manuelles_dans_l_ordre()
    {
        var host = new FakeHost();
        var queue = new MacroExecutionQueue();
        var engine = new MacroEngine(host);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PowerShellHandler = (_, _) => release.Task;
        var first = host.AddMacro("Premier événement");
        first.Actions.Add(Action(MacroActionKind.Log, "début {{$eg.event.name}}"));
        first.Actions.Add(Action(MacroActionKind.PowerShell));
        first.Actions.Add(Action(MacroActionKind.Log, "fin premier"));
        var secondMatch = host.AddMacro("Autre macro du premier événement");
        secondMatch.Actions.Add(Action(MacroActionKind.Log, "deuxième correspondance"));
        var manual = host.AddMacro("Manuelle");
        manual.Actions.Add(Action(MacroActionKind.Log, "manuelle"));
        var next = host.AddMacro("Événement suivant");
        next.Actions.Add(Action(MacroActionKind.Log, "suivant {{$eg.event.name}}"));

        var firstRequest = queue.EnqueueAsync(async () =>
        {
            var trigger = new TriggerEvent("A", "payload", "source");
            await engine.ExecuteAsync(first, CancellationToken.None, triggerEvent: trigger);
            await engine.ExecuteAsync(secondMatch, CancellationToken.None, triggerEvent: trigger);
        }, CancellationToken.None);
        var manualRequest = queue.EnqueueAsync(() => engine.ExecuteAsync(manual, CancellationToken.None),
            CancellationToken.None);
        var nextRequest = queue.EnqueueAsync(
            () => engine.ExecuteAsync(next, CancellationToken.None, triggerEvent: new TriggerEvent("B", null, null)),
            CancellationToken.None);

        Assert.Equal(["début A"], host.ActionLogs);
        release.SetResult();
        await Task.WhenAll(firstRequest, manualRequest, nextRequest).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(
            ["début A", "fin premier", "deuxième correspondance", "manuelle", "suivant B"], host.ActionLogs);
    }

    [Fact]
    public async Task File_libere_les_suivantes_quand_une_demande_depasse_le_delai()
    {
        var detached = 0;
        var queue = new MacroExecutionQueue(TimeSpan.FromMilliseconds(50), () => detached++);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        var slow = queue.EnqueueAsync(async () => { order.Add("lente"); await release.Task; order.Add("lente finie"); },
            CancellationToken.None);
        var next = queue.EnqueueAsync(() => { order.Add("suivant"); return Task.CompletedTask; }, CancellationToken.None);

        await next.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["lente", "suivant"], order);
        Assert.False(slow.IsCompleted);
        release.SetResult();
        await slow.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, detached);
    }

    [Fact]
    public async Task Modification_du_delai_concerne_les_demandes_qui_demarrent_ensuite()
    {
        var queue = new MacroExecutionQueue(TimeSpan.FromSeconds(1));
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDetached = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDetached = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.LongExecutionDetached += delay =>
        {
            if (delay == TimeSpan.FromSeconds(1))
                firstDetached.TrySetResult(delay);
            else
                secondDetached.TrySetResult(delay);
        };
        var first = queue.EnqueueAsync(() => firstRelease.Task, CancellationToken.None);
        var second = queue.EnqueueAsync(() =>
        {
            secondStarted.SetResult();
            return secondRelease.Task;
        }, CancellationToken.None);
        var third = queue.EnqueueAsync(() => Task.CompletedTask, CancellationToken.None);
        try
        {
            queue.DetachAfter = TimeSpan.FromMilliseconds(40);
            await Task.Delay(100);
            Assert.False(secondStarted.Task.IsCompleted);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await third.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TimeSpan.FromSeconds(1), await firstDetached.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(TimeSpan.FromMilliseconds(40), await secondDetached.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            firstRelease.TrySetResult();
            secondRelease.TrySetResult();
            await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task File_ignore_les_demandes_annulees_sans_laisser_passer_les_suivantes()
    {
        var queue = new MacroExecutionQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        using var session = new CancellationTokenSource();
        var first = queue.EnqueueAsync(async () => { order.Add("début"); await release.Task; order.Add("fin"); },
            CancellationToken.None);
        var cancelled = queue.EnqueueAsync(() => { order.Add("annulé"); return Task.CompletedTask; }, session.Token);
        var next = queue.EnqueueAsync(() => { order.Add("suivant"); return Task.CompletedTask; }, CancellationToken.None);
        session.Cancel();
        Assert.Equal(["début"], order);
        release.SetResult();
        await Task.WhenAll(first, cancelled, next).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["début", "fin", "suivant"], order);
    }

    [Fact]
    public async Task Evenement_emis_par_une_macro_attend_les_demandes_deja_en_file()
    {
        var host = new FakeHost();
        var queue = new MacroExecutionQueue();
        var engine = new MacroEngine(host);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PowerShellHandler = (_, _) => release.Task;
        var parent = host.AddMacro("Parent");
        parent.Actions.Add(Action(MacroActionKind.PowerShell));
        parent.Actions.Add(new MacroAction { Kind = MacroActionKind.RaiseEvent, Target = "Enfant" });
        parent.Actions.Add(Action(MacroActionKind.Log, "fin parent"));
        var manual = host.AddMacro("Manuelle");
        manual.Actions.Add(Action(MacroActionKind.Log, "manuelle"));
        var child = host.AddMacro("Enfant");
        child.Actions.Add(Action(MacroActionKind.Log, "événement {{$eg.event.name}}"));
        Task? childRequest = null;
        host.EventRaised = (name, payload, source) =>
            childRequest = queue.EnqueueAsync(
                () => engine.ExecuteAsync(child, CancellationToken.None,
                    triggerEvent: new TriggerEvent(name, payload, source)), CancellationToken.None);

        var first = queue.EnqueueAsync(() => engine.ExecuteAsync(parent, CancellationToken.None),
            CancellationToken.None);
        var second = queue.EnqueueAsync(() => engine.ExecuteAsync(manual, CancellationToken.None),
            CancellationToken.None);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(childRequest);
        await childRequest.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["Événement déclenché : Enfant", "fin parent", "manuelle", "événement Enfant"], host.ActionLogs);
    }

    [Theory]
    [InlineData(false, "contenu", "Événement déclenché : Exemple.Termine — contenu")]
    [InlineData(false, "", "Événement déclenché : Exemple.Termine")]
    [InlineData(true, "contenu", "Événement déclenché : Exemple.Termine — contenu")]
    [InlineData(true, null, "Événement déclenché : Exemple.Termine")]
    public async Task Evenement_declenche_par_action_ou_script_est_journalise(
        bool powerShell, string? payload, string expectedLog)
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Émission");
        var events = new List<(string Name, string? Payload, string? Source)>();
        host.EventRaised = (name, value, source) => events.Add((name, value, source));
        if (powerShell)
        {
            macro.Actions.Add(Action(MacroActionKind.PowerShell));
            host.PowerShellHandler = (context, _) =>
            {
                context.RaiseEvent("Exemple.Termine", payload);
                return Task.CompletedTask;
            };
        }
        else
        {
            macro.Actions.Add(new MacroAction
            {
                Kind = MacroActionKind.RaiseEvent,
                Target = "Exemple.Termine",
                Value = payload ?? string.Empty
            });
        }

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None, logIndentLevel: 2);

        var log = Assert.Single(host.Logs, entry => entry.Message == expectedLog);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Equal(MacroLogCategory.Action, log.Category);
        Assert.Equal(3, log.IndentLevel);
        Assert.Equal(("Exemple.Termine", string.IsNullOrEmpty(payload) ? null : payload, null),
            Assert.Single(events));
    }

    [Fact]
    public async Task File_continue_apres_une_erreur()
    {
        var queue = new MacroExecutionQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.EnqueueAsync(async () =>
        {
            await release.Task;
            throw new InvalidOperationException("échec");
        }, CancellationToken.None);
        var completed = false;
        var second = queue.EnqueueAsync(() => { completed = true; return Task.CompletedTask; }, CancellationToken.None);
        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await second.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(completed);
    }

    [Fact]
    public async Task Execute_les_actions_dans_l_ordre_et_propage_le_resultat()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Ordre");
        macro.Actions.Add(Action(MacroActionKind.Log, "premier"));
        macro.Actions.Add(Action(MacroActionKind.Log, "{{$eg.result}} puis"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["premier", "premier puis"], host.ActionLogs);
    }

    [Fact]
    public async Task Stop_termine_la_sequence()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Stop");
        macro.Actions.Add(Action(MacroActionKind.Log, "avant"));
        macro.Actions.Add(Action(MacroActionKind.Stop));
        macro.Actions.Add(Action(MacroActionKind.Log, "après"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["avant"], host.ActionLogs);
    }

    [Fact]
    public async Task Une_action_desactivee_est_ignoree_et_efface_le_resultat()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Désactivée");
        macro.Actions.Add(Action(MacroActionKind.Log, "a"));
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Log, Value = "b", IsEnabled = false });
        macro.Actions.Add(Action(MacroActionKind.Log, "{{$eg.result}}"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["a", ""], host.ActionLogs);
    }

    [Fact]
    public async Task If_vrai_laisse_passer_l_action_suivante()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("If vrai");
        macro.Actions.Add(Action(MacroActionKind.Log, "abc"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.If, IfComparison = IfComparison.Equals, Value = "abc"
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "suivante"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["abc", "suivante"], host.ActionLogs);
    }

    [Fact]
    public async Task If_faux_saute_l_action_suivante()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("If faux");
        macro.Actions.Add(Action(MacroActionKind.Log, "abc"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.If, IfComparison = IfComparison.Equals, Value = "xyz"
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "sautée"));
        macro.Actions.Add(Action(MacroActionKind.Log, "fin"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["abc", "fin"], host.ActionLogs);
    }

    [Fact]
    public async Task IfJump_vrai_saute_a_l_action_cible()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("IfJump action");
        var target = Action(MacroActionKind.Log, "cible");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.IfJump, IfLeft = "oui", IfComparison = IfComparison.Equals, Value = "oui",
            IfBranchMode = ConditionalJumpMode.GotoAction
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "sautée"));
        macro.Actions.Add(target);
        macro.Actions.Add(Action(MacroActionKind.Log, "fin"));
        macro.Actions[0].Target = target.Id.ToString();

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["cible", "fin"], host.ActionLogs);
    }

    [Fact]
    public async Task IfJump_sinon_saute_a_la_macro_cible_et_arrete_la_courante()
    {
        var host = new FakeHost();
        var branch = host.AddMacro("Branche");
        branch.Actions.Add(Action(MacroActionKind.Log, "branche"));
        var macro = host.AddMacro("IfJump macro");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.IfJump, IfLeft = "non", IfComparison = IfComparison.Equals, Value = "oui",
            ElseBranchMode = ConditionalJumpMode.GotoMacro, ElseTarget = branch.Id.ToString()
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "après"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["branche"], host.ActionLogs);
    }

    [Fact]
    public async Task Jump_appelle_la_macro_puis_reprend()
    {
        var host = new FakeHost();
        var target = host.AddMacro("Cible");
        target.Actions.Add(Action(MacroActionKind.Log, "cible"));
        var macro = host.AddMacro("Appel");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.Jump, JumpMode = JumpMode.CallAndResume, Target = target.Id.ToString()
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "reprise"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["cible", "reprise"], host.ActionLogs);
    }

    [Fact]
    public async Task Jump_appelle_la_macro_puis_arrete()
    {
        var host = new FakeHost();
        var target = host.AddMacro("Cible");
        target.Actions.Add(Action(MacroActionKind.Log, "cible"));
        var macro = host.AddMacro("Appel et arrêt");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.Jump, JumpMode = JumpMode.CallAndStop, Target = target.Id.ToString()
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "après"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["cible"], host.ActionLogs);
    }

    [Fact]
    public async Task Jump_goto_saute_dans_la_sequence()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Goto");
        var target = Action(MacroActionKind.Log, "cible");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Jump, JumpMode = JumpMode.GotoAction });
        macro.Actions.Add(Action(MacroActionKind.Log, "sautée"));
        macro.Actions.Add(target);
        macro.Actions.Add(Action(MacroActionKind.Log, "fin"));
        macro.Actions[0].Value = target.Id.ToString();

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["cible", "fin"], host.ActionLogs);
    }

    [Fact]
    public async Task Seule_l_action_demandee_est_executee()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Action seule");
        macro.Actions.Add(Action(MacroActionKind.Log, "a"));
        var selected = Action(MacroActionKind.Log, "sélection");
        macro.Actions.Add(selected);
        macro.Actions.Add(Action(MacroActionKind.Log, "c"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None, onlyActionId: selected.Id);

        Assert.Equal(
            ["Exécution de l'action « Journaliser : sélection ».", "sélection",
                "Action terminée : « Journaliser : sélection »."],
            host.ActionLogs);
    }

    [Fact]
    public async Task La_profondeur_d_appel_est_limitee()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Profondeur");

        await Assert.ThrowsAsync<InvalidOperationException>(() => new MacroEngine(host).ExecuteAsync(
            macro, CancellationToken.None, callDepth: MacroExecutionLimits.MaximumCallDepth));
    }

    [Fact]
    public async Task La_limite_d_executions_d_actions_arrete_les_boucles()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Boucle");
        var jump = new MacroAction { Kind = MacroActionKind.Jump, JumpMode = JumpMode.GotoAction };
        macro.Actions.Add(jump);
        jump.Value = jump.Id.ToString();

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Contains(host.Warnings, message =>
            message.Contains($"Limite de {MacroExecutionLimits.MaximumActionExecutionsPerMacro}"));
    }

    [Fact]
    public async Task Un_jeton_annule_arrete_la_sequence()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Annulation");
        using var cancellation = new CancellationTokenSource();
        host.ActionLogged = message =>
        {
            if (message == "a")
                cancellation.Cancel();
        };
        macro.Actions.Add(Action(MacroActionKind.Log, "a"));
        macro.Actions.Add(Action(MacroActionKind.Log, "b"));

        await new MacroEngine(host).ExecuteAsync(macro, cancellation.Token);

        Assert.Equal(["a"], host.ActionLogs);
        Assert.DoesNotContain(host.Logs, log => log.Message == "Macro terminée : « Annulation ».");
    }

    [Fact]
    public async Task Une_erreur_d_action_est_journalisee_et_la_sequence_continue()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Erreur");
        macro.Actions.Add(Action(MacroActionKind.Log, "a"));
        macro.Actions.Add(Action(MacroActionKind.OpenUrl, "ftp://example.com"));
        macro.Actions.Add(Action(MacroActionKind.Log, "b"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(["a", "b"], host.ActionLogs);
        Assert.Empty(host.Urls);
        Assert.Contains(host.Logs, log => log.Level == LogLevel.Error &&
                                          log.Message.Contains("URL non autorisée"));
    }

    [Fact]
    public async Task Les_dialogues_et_notifications_passent_par_l_hote()
    {
        var host = new FakeHost();
        host.Answers.Enqueue(true);
        var macro = host.AddMacro("Dialogue");
        macro.Actions.Add(Action(MacroActionKind.ShowMessage, "message"));
        macro.Actions.Add(Action(MacroActionKind.AskYesNo, "question ?"));
        macro.Actions.Add(Action(MacroActionKind.Log, "{{$eg.result}}"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.Notify, Value = "texte", Target = "titre", NotificationKey = "clé"
        });
        macro.Actions.Add(Action(MacroActionKind.Beep));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal([("Dialogue", "message")], host.Messages);
        Assert.Equal([("titre", "texte", "clé")], host.Notifications);
        Assert.Equal(["Message affiché (7 caractère(s)).", "Oui"], host.ActionLogs);
        Assert.Equal(1, host.Beeps);
    }

    [Fact]
    public async Task Message_formate_le_json_apres_expansion_sans_modifier_le_resultat()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("JSON");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.ShowMessage, Value = "{{$eg.result}}", FormatJson = true
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "{{$eg.result}}"));
        var result = JsonSerializer.SerializeToElement(new { nom = "été", valeurs = new[] { 1, 2 } });
        host.PluginInitialResult = (_, context) =>
        {
            context.Result = result;
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        var displayed = Assert.Single(host.Messages).Message;
        Assert.Contains('\n', displayed);
        Assert.Contains("\"nom\": \"été\"", displayed);
        using var parsed = JsonDocument.Parse(displayed);
        Assert.Equal(2, parsed.RootElement.GetProperty("valeurs").GetArrayLength());
        Assert.Equal(result.GetRawText(), host.ActionLogs.Last());
        Assert.Empty(host.Warnings);
    }

    [Fact]
    public async Task Message_json_invalide_affiche_le_texte_et_signale_un_avertissement()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("JSON invalide");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.ShowMessage, Value = "{invalide", FormatJson = true });
        macro.Actions.Add(Action(MacroActionKind.Log, "{{$eg.result}}"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("{invalide", Assert.Single(host.Messages).Message);
        Assert.Contains(host.Warnings, warning => warning.Contains("JSON valide"));
        Assert.Equal("{invalide", host.ActionLogs.Last());
        Assert.DoesNotContain(host.Logs, log => log.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Message_sans_option_conserve_le_json_compact()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Texte");
        macro.Actions.Add(Action(MacroActionKind.ShowMessage, """{"valeur":1}"""));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("""{"valeur":1}""", Assert.Single(host.Messages).Message);
        Assert.Empty(host.Warnings);
    }

    [Fact]
    public void Option_json_est_persistante_et_desactivee_pour_les_anciennes_actions()
    {
        var action = new MacroAction { Kind = MacroActionKind.ShowMessage, FormatJson = true };
        var restored = JsonSerializer.Deserialize<MacroAction>(JsonSerializer.Serialize(action));
        Assert.True(restored!.FormatJson);
        Assert.False(JsonSerializer.Deserialize<MacroAction>("""{"Kind":3}""")!.FormatJson);
    }

    [Fact]
    public async Task Le_contexte_plugin_recoit_le_resultat_de_l_action_precedente()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Plugin");
        macro.Actions.Add(Action(MacroActionKind.Log, "résultat précédent"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.Plugin,
            PluginId = "Test",
            ActionId = "Inspect"
        });
        host.PluginInitialResult = (result, context) =>
        {
            Assert.Equal("résultat précédent", result);
            context.Result = "fait";
            return Task.CompletedTask;
        };
        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);
    }

    [Fact]
    public async Task PowerShell_et_plugin_sont_executes_par_l_hote()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Services");
        macro.Actions.Add(Action(MacroActionKind.PowerShell, "Get-Date"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.Plugin, PluginId = "demo", ActionId = "run"
        });

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(1, host.PowerShellRuns);
        Assert.Equal(1, host.PluginRuns);
    }

    [Fact]
    public async Task Copie_resultat_structure_et_variable_sans_perdre_le_resultat_precedent()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Copie");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.CopyVariable, Target = "Reponse" });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.CopyVariable, Value = "Reponse", Target = "Copie" });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        var calls = 0;
        host.PluginInitialResult = (previousResult, context) =>
        {
            if (calls++ == 0)
                context.Result = JsonSerializer.SerializeToElement(new { result = "ok", valeurs = new[] { 1, 2 } });
            else
            {
                var result = Assert.IsType<JsonElement>(previousResult);
                Assert.Equal("ok", result.GetProperty("result").GetString());
                context.Result = "autre résultat";
            }
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("ok", host.Variables["Reponse"].GetProperty("result").GetString());
        Assert.Equal(2, host.Variables["Copie"].GetProperty("valeurs")[1].GetInt32());
        Assert.Equal(2, calls);
        Assert.Empty(host.Warnings);
        Assert.DoesNotContain(host.Logs, log => log.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Variable_de_resultat_conserve_la_structure_et_le_resultat_suivant()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Résultat");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        var calls = 0;
        host.PluginInitialResult = (previous, context) =>
        {
            if (calls++ == 0)
                context.Result = JsonSerializer.SerializeToElement(new { code = 200, body = new[] { "ok" } });
            else
                Assert.Equal(200, Assert.IsType<JsonElement>(previous).GetProperty("code").GetInt32());
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("ok", host.Variables["Reponse"].GetProperty("body")[0].GetString());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Variable_de_resultat_ne_change_pas_si_action_desactivee_ou_en_erreur()
    {
        var host = new FakeHost();
        host.Variables["Reponse"] = JsonSerializer.SerializeToElement("ancien");
        var macro = host.AddMacro("Échec");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse", IsEnabled = false });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" });
        host.PluginInitialResult = (_, context) =>
        {
            context.Result = "nouveau";
            throw new InvalidOperationException("échec");
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("ancien", host.Variables["Reponse"].GetString());
        Assert.Contains(host.Logs, log => log.Level == LogLevel.Error && log.Message.Contains("échec"));
    }

    [Fact]
    public async Task Un_avertissement_plugin_efface_le_resultat_sans_modifier_la_variable()
    {
        var host = new FakeHost();
        host.Variables["Reponse"] = JsonSerializer.SerializeToElement("ancien");
        var macro = host.AddMacro("Limite");
        macro.Actions.Add(Action(MacroActionKind.Log, "précédent"));
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" });
        macro.Actions.Add(Action(MacroActionKind.Log, "résultat : {{$eg.result}}"));
        host.PluginInitialResult = (_, context) =>
        {
            context.Result = "invalide";
            throw new PluginActionWarningException("HTTP 429");
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Contains(host.Logs, log => log.Level == LogLevel.Warning && log.Message.Contains("HTTP 429"));
        Assert.DoesNotContain(host.Logs, log => log.Level == LogLevel.Error);
        Assert.Contains("résultat : ", host.ActionLogs);
        Assert.Equal("ancien", host.Variables["Reponse"].GetString());
    }

    [Fact]
    public async Task Variable_de_resultat_ne_change_pas_si_execution_annulee()
    {
        var host = new FakeHost();
        host.Variables["Reponse"] = JsonSerializer.SerializeToElement("ancien");
        var macro = host.AddMacro("Annulation");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" });
        using var cancellation = new CancellationTokenSource();
        host.PluginInitialResult = (_, context) =>
        {
            context.Result = "nouveau";
            cancellation.Cancel();
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, cancellation.Token);

        Assert.Equal("ancien", host.Variables["Reponse"].GetString());
    }

    [Fact]
    public async Task Variable_de_resultat_signale_une_valeur_non_serialisable()
    {
        var host = new FakeHost();
        host.Variables["Reponse"] = JsonSerializer.SerializeToElement("ancien");
        var macro = host.AddMacro("Erreur de sérialisation");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" });
        host.PluginInitialResult = (_, context) =>
        {
            context.Result = (Action)(() => { });
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("ancien", host.Variables["Reponse"].GetString());
        Assert.Contains(host.Logs, log => log.Level == LogLevel.Error && log.Message.Contains("JSON"));
    }

    [Fact]
    public void Variable_de_resultat_est_conservee_dans_la_configuration()
    {
        var action = new MacroAction { Kind = MacroActionKind.Plugin, ResultVariable = "Reponse" };
        var restored = JsonSerializer.Deserialize<MacroAction>(JsonSerializer.Serialize(action));
        Assert.Equal("Reponse", restored!.ResultVariable);
        Assert.Null(JsonSerializer.Deserialize<MacroAction>("""{"Kind":0}""")!.ResultVariable);
    }

    [Fact]
    public async Task Variable_de_resultat_de_if_jump_est_disponible_dans_la_macro_cible()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Source");
        var target = host.AddMacro("Cible");
        target.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        macro.Actions.Add(Action(MacroActionKind.Log, "oui"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.IfJump, Value = "oui", IfComparison = IfComparison.Equals,
            IfBranchMode = ConditionalJumpMode.GotoMacro, Target = target.Id.ToString(),
            ResultVariable = "Condition"
        });
        host.PluginInitialResult = (_, _) =>
        {
            Assert.True(host.Variables["Condition"].GetBoolean());
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(1, host.PluginRuns);
    }

    [Fact]
    public async Task Variable_de_resultat_de_if_faux_est_enregistree_meme_si_action_suivante_sautee()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("If");
        macro.Actions.Add(Action(MacroActionKind.Log, "non"));
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.If, Value = "oui", IfComparison = IfComparison.Equals,
            ResultVariable = "Condition"
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "sauté"));
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Plugin });
        host.PluginInitialResult = (previous, _) =>
        {
            Assert.Equal(false, previous);
            Assert.False(host.Variables["Condition"].GetBoolean());
            return Task.CompletedTask;
        };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal(1, host.PluginRuns);
        Assert.DoesNotContain("sauté", host.ActionLogs);
    }

    [Fact]
    public async Task Variable_de_resultat_de_question_et_script_peut_contenir_null()
    {
        var host = new FakeHost();
        host.Answers.Enqueue(true);
        var macro = host.AddMacro("Résultats");
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.AskYesNo, Value = "?", ResultVariable = "Choix" });
        macro.Actions.Add(new MacroAction { Kind = MacroActionKind.PowerShell, ResultVariable = "Script" });
        host.PowerShellHandler = (context, _) => { context.Result = null; return Task.CompletedTask; };

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("Oui", host.Variables["Choix"].GetString());
        Assert.Equal(JsonValueKind.Null, host.Variables["Script"].ValueKind);
    }

    [Fact]
    public async Task Copie_variable_absente_signale_une_erreur_sans_remplacer_la_destination()
    {
        var host = new FakeHost();
        host.Variables["Destination"] = JsonSerializer.SerializeToElement("conservé");
        var macro = host.AddMacro("Copie");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.CopyVariable, Value = "absente", Target = "Destination"
        });

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Equal("conservé", host.Variables["Destination"].GetString());
        Assert.Contains(host.Logs, log => log.Level == LogLevel.Error && log.Message.Contains("n'existe pas"));
    }

    [Fact]
    public void Copie_conserve_null_et_distingue_la_casse_des_noms()
    {
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["Valeur"] = JsonSerializer.SerializeToElement(42),
            ["valeur"] = JsonSerializer.SerializeToElement("texte")
        };

        SessionVariableCopy.Copy(variables, "", "Vide", null);
        SessionVariableCopy.Copy(variables, "valeur", "Valeur", null);

        Assert.Equal(JsonValueKind.Null, variables["Vide"].ValueKind);
        Assert.Equal("texte", variables["Valeur"].GetString());
        Assert.Throws<InvalidOperationException>(() => SessionVariableCopy.Copy(variables, "VALEUR", "X", null));
        Assert.Throws<InvalidOperationException>(() => SessionVariableCopy.Copy(variables, "", " ", null));
    }

    [Fact]
    public async Task Une_action_systeme_active_la_cible_et_met_a_jour_la_reference()
    {
        var host = new FakeHost();
        var target = host.AddMacro("Cible");
        target.IsEnabled = false;
        var macro = host.AddMacro("Activation");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.EnableMacro, Target = target.Id.ToString()
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "suite"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.True(target.IsEnabled);
        var result = Assert.Single(host.SystemResults);
        Assert.False(result.PreviousState);
        Assert.True(result.CurrentState);
        Assert.Equal(["Macro « Cible » : activé.", "suite"], host.ActionLogs);
    }

    [Fact]
    public async Task Une_action_systeme_definit_un_compteur_de_pastille()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Pastille");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.SetApplicationBadge,
            ApplicationBadgeMode = ApplicationBadgeMode.Count,
            ApplicationBadgeColor = ApplicationBadgeColor.Blue,
            Value = "12"
        });

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        var badge = Assert.Single(host.Badges);
        Assert.Equal(ApplicationBadgeMode.Count, badge.Mode);
        Assert.Equal(12, badge.Count);
        Assert.Equal(ApplicationBadgeColor.Blue, badge.Color);
        Assert.Contains("Compteur 12 affiché", Assert.Single(host.ActionLogs));
    }

    [Fact]
    public async Task Le_compteur_zero_masque_la_pastille()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Pastille");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.SetApplicationBadge,
            ApplicationBadgeMode = ApplicationBadgeMode.Count,
            Value = "0"
        });

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        var badge = Assert.Single(host.Badges);
        Assert.Equal(ApplicationBadgeMode.Clear, badge.Mode);
        Assert.Null(badge.Count);
    }

    [Fact]
    public async Task Un_compteur_de_pastille_invalide_arrete_la_macro()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Pastille");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.SetApplicationBadge,
            ApplicationBadgeMode = ApplicationBadgeMode.Count,
            Value = "invalide"
        });

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.Empty(host.Badges);
        Assert.Contains(host.Logs, log => log.Level == LogLevel.Error &&
                                         log.Message.Contains("nombre entier", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Desactiver_un_demarrage_de_plugin_redemarre_la_session_et_arrete_la_macro()
    {
        var host = new FakeHost();
        var startup = new PluginStartupConfiguration { InstanceId = "instance-1", DisplayName = "Demo" };
        host.StartupConfigurationList.Add(startup);
        var macro = host.AddMacro("Plugin");
        macro.Actions.Add(new MacroAction
        {
            Kind = MacroActionKind.DeactivateItem,
            ActivationTarget = ActivationTargetKind.PluginStartup,
            Target = startup.InstanceId
        });
        macro.Actions.Add(Action(MacroActionKind.Log, "après"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None);

        Assert.False(startup.IsEnabled);
        Assert.Equal(1, host.StartupRestarts);
        Assert.DoesNotContain("après", host.ActionLogs);
    }

    [Fact]
    public async Task Le_journal_indente_les_actions_sous_la_macro()
    {
        var host = new FakeHost();
        var macro = host.AddMacro("Indentation");
        macro.Actions.Add(Action(MacroActionKind.Log, "a"));

        await new MacroEngine(host).ExecuteAsync(macro, CancellationToken.None, logIndentLevel: 2);

        Assert.Contains(host.Logs, log => log.Category == MacroLogCategory.Macro &&
                                          log.Message.StartsWith("Exécution de la macro") && log.IndentLevel == 2);
        Assert.Contains(host.Logs, log => log.Category == MacroLogCategory.Action &&
                                          log.Message == "a" && log.IndentLevel == 3);
    }

    private static MacroAction Action(MacroActionKind kind, string value = "") =>
        new() { Kind = kind, Value = value };

    private sealed class FakeHost : IMacroExecutionHost
    {
        public List<MacroGroup> GroupList { get; } = [];
        public List<MacroDefinition> MacroList { get; } = [];
        public List<MacroAction> StartupList { get; } = [];
        public List<PluginStartupConfiguration> StartupConfigurationList { get; } = [];

        public IReadOnlyList<MacroGroup> Groups => GroupList;
        public IReadOnlyList<MacroDefinition> Macros => MacroList;
        public IReadOnlyList<MacroAction> StartupActions => StartupList;
        public IReadOnlyList<PluginStartupConfiguration> PluginStartups => StartupConfigurationList;

        public List<LogEntry> Logs { get; } = [];
        public Dictionary<string, JsonElement> Variables { get; } = new(StringComparer.Ordinal);
        public List<string> ActionLogs => Logs
            .Where(log => log.Category == MacroLogCategory.Action &&
                          log.Level == LogLevel.Information)
            .Select(log => log.Message)
            .ToList();
        public List<string> Warnings => Logs
            .Where(log => log.Level == LogLevel.Warning).Select(log => log.Message).ToList();
        public Queue<bool> Answers { get; } = new();
        public List<(string Title, string Message)> Messages { get; } = [];
        public List<(string Title, string Message, string? Key)> Notifications { get; } = [];
        public List<Uri> Urls { get; } = [];
        public List<SystemActionResult> SystemResults { get; } = [];
        public List<(ApplicationBadgeMode Mode, int? Count, ApplicationBadgeColor Color)> Badges { get; } = [];
        public Action<string>? ActionLogged { get; set; }
        public int Beeps { get; private set; }
        public int PowerShellRuns { get; private set; }
        public int PluginRuns { get; private set; }
        public int StartupRestarts { get; private set; }
        public Func<MacroExecutionContext, CancellationToken, Task>? PowerShellHandler { get; set; }
        public Func<object?, MacroExecutionContext, Task>? PluginInitialResult { get; set; }
        public Action<string, string?, string?>? EventRaised { get; set; }

        public MacroDefinition AddMacro(string name)
        {
            var macro = new MacroDefinition { Name = name };
            MacroList.Add(macro);
            return macro;
        }

        public void Log(string message, LogLevel level, MacroLogCategory category, int indentLevel)
        {
            Logs.Add(new LogEntry(message, level, category, indentLevel));
            if (category == MacroLogCategory.Action)
                ActionLogged?.Invoke(message);
        }

        public string ExpandTemplate(string template, object? previousResult, TriggerEvent? triggerEvent) =>
            template
                .Replace("{{$eg.result}}", MacroValueFormatter.Format(previousResult) ?? string.Empty,
                    StringComparison.Ordinal)
                .Replace("{{$eg.event.name}}", triggerEvent?.Name ?? string.Empty, StringComparison.Ordinal);

        public MacroExecutionContext CreateContext(
            CancellationToken sessionToken, object? initialResult, TriggerEvent? triggerEvent, int? logIndentLevel) =>
            new(sessionToken, initialResult, triggerEvent, logIndentLevel,
                (message, level, indent) => Log(message, level, MacroLogCategory.Action, indent ?? 1),
                (name, payload, source) => EventRaised?.Invoke(name, payload, source));

        public Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }

        public bool AskYesNo(string title, string message) => Answers.Count > 0 && Answers.Dequeue();

        public void ShowNotification(string title, string message, string? key) =>
            Notifications.Add((title, message, key));

        public void Beep() => Beeps++;

        public void OpenUrl(Uri uri) => Urls.Add(uri);

        public Task RunPowerShellAsync(
            MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken)
        {
            PowerShellRuns++;
            context.Result = "powershell";
            return PowerShellHandler?.Invoke(context, cancellationToken) ?? Task.CompletedTask;
        }

        public Task RunPluginActionAsync(
            MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken)
        {
            PluginRuns++;
            return PluginInitialResult?.Invoke(context.Result, context) ?? Task.CompletedTask;
        }

        public Task RunSystemActionAsync(
            string actionId, string value, string target, string? key,
            MacroExecutionContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (actionId == "Log")
            {
                using var json = JsonDocument.Parse(value);
                var message = json.RootElement.GetProperty("Message").GetString()!;
                var level = Enum.Parse<LogLevel>(
                    json.RootElement.GetProperty("Level").GetString()!);
                context.Result = message;
                context.Log(message, level);
            }
            else if (actionId == "Notify")
            {
                using var json = JsonDocument.Parse(value);
                var message = json.RootElement.GetProperty("Message").GetString()!;
                Notifications.Add((json.RootElement.GetProperty("Title").GetString()!, message, key));
                context.Result = message;
            }
            else if (actionId == "ShowMessage")
            {
                using var json = JsonDocument.Parse(value);
                Messages.Add((json.RootElement.GetProperty("Title").GetString()!,
                    json.RootElement.GetProperty("Message").GetString()!));
                context.Log($"Message affiché ({json.RootElement.GetProperty("Message").GetString()!.Length} caractère(s)).");
            }
            else if (actionId == "AskYesNo")
                context.Result = Answers.Count > 0 && Answers.Dequeue() ? "Oui" : "Non";
            else if (actionId == "Beep")
                Beeps++;
            else if (actionId == "OpenUrl")
            {
                Urls.Add(new Uri(value, UriKind.Absolute));
                context.Result = value;
            }
            else if (actionId == "RaiseEvent")
            {
                var detail = string.IsNullOrWhiteSpace(value) ? string.Empty : $" — {value}";
                context.Log($"Événement déclenché : {target}{detail}");
                var payload = string.IsNullOrEmpty(value) ? null : value;
                EventRaised?.Invoke(target, payload, null);
                context.Result = payload;
            }
            else if (actionId == "SetApplicationBadge")
            {
                using var json = JsonDocument.Parse(value);
                var mode = Enum.Parse<ApplicationBadgeMode>(
                    json.RootElement.GetProperty("Mode").GetString()!);
                int? count = json.RootElement.TryGetProperty("Count", out var countElement) &&
                             countElement.ValueKind != JsonValueKind.Null
                    ? countElement.GetInt32()
                    : null;
                var color = Enum.Parse<ApplicationBadgeColor>(
                    json.RootElement.GetProperty("Color").GetString()!);
                Badges.Add((mode, count, color));
                context.Result = mode == ApplicationBadgeMode.Dot ? "Pastille" : count;
                context.Log(mode switch
                {
                    ApplicationBadgeMode.Clear => "Pastille de l'application masquée.",
                    ApplicationBadgeMode.Dot =>
                        "Pastille simple affichée sur l'icône de l'application.",
                    _ => $"Compteur {count} affiché sur l'icône de l'application."
                });
            }
            else
                throw new InvalidOperationException($"Action système inconnue : {actionId}.");
            return Task.CompletedTask;
        }

        public void CopySessionVariable(string source, string destination, object? previousResult) =>
            SessionVariableCopy.Copy(Variables, source, destination, previousResult);

        public void SetApplicationBadge(ApplicationBadgeMode mode, int? count, ApplicationBadgeColor color) =>
            Badges.Add((mode, count, color));

        public void ApplySystemActionResult(SystemActionResult result) => SystemResults.Add(result);

        public void OnPluginStartupStateChanged() => StartupRestarts++;
    }

    private sealed record LogEntry(string Message, LogLevel Level, MacroLogCategory Category, int IndentLevel);
}
