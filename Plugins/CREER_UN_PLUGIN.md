# Créer un plugin

L'application charge les plugins au démarrage depuis les DLL placées dans le sous-dossier `Plugins` à côté de son exécutable. Ce guide décrit la création d'un plugin externe et son intégration comme plugin intégré. Pour suivre les exemples et construire un plugin, utilisez une copie du dépôt source avec le SDK .NET 11 ou plus récent; la version publiée ne contient pas les projets ni leur code source.

## 1. Créer le projet

Pour un développement dans ce dépôt, créez `Plugins\MonPlugin\MonPlugin.csproj` et ajoutez une référence à `PluginContracts` :

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\PluginContracts\PluginContracts.csproj" />
  </ItemGroup>
</Project>
```

Si le projet est en dehors du dépôt, adaptez le chemin de la référence à `PluginContracts.csproj`. `PluginContracts` cible `net11.0` et ne dépend pas de WPF : `UseWPF` n'est nécessaire que si le plugin affiche ses propres formulaires.

## 2. Implémenter `IPlugin`

Voici un plugin minimal qui ajoute une action, l'affiche dans le journal et émet un événement :

```csharp
using EventGhostDotNet.PluginContracts;

namespace MonPlugin;

public sealed class MonPluginModule : IPlugin
{
    private const string WriteMessageAction = "WriteMessage";

    public string Id => "MonPlugin";
    public string Name => "Mon plugin";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
        [new(WriteMessageAction, "Écrire un message")];

    public PluginActionData? ConfigureAction(
        string actionId, PluginActionData? existing, IPluginHost host)
    {
        if (actionId != WriteMessageAction)
            throw new InvalidOperationException($"Action inconnue : {actionId}");

        return new PluginActionData(
            actionId,
            existing?.Value ?? "Bonjour",
            existing?.Target ?? string.Empty);
    }

    public string DescribeAction(PluginActionData action) =>
        $"Écrire : {action.Value}";

    public Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (action.ActionId != WriteMessageAction)
            throw new InvalidOperationException($"Action inconnue : {action.ActionId}");

        cancellationToken.ThrowIfCancellationRequested();
        host.Log(action.Value);
        host.Result = action.Value;
        host.RaiseEvent("MonPlugin.MessageWritten", action.Value);
        return Task.CompletedTask;
    }

    public Task ResetAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

`ConfigureAction` reçoit `existing == null` lors de la création et la configuration existante lors d'une modification. Elle retourne `null` si l'utilisateur annule. `PluginActionData.Value` et `Target` sont des chaînes sérialisées avec l'action; elles peuvent contenir du JSON si plusieurs paramètres sont nécessaires.

Chaque plugin doit avoir un `Id` stable, non vide et unique. Les identifiants d'actions doivent aussi être non vides et uniques dans le plugin. Le chargeur crée chaque classe publique, concrète et implémentant `IPlugin` avec son constructeur sans paramètre; une DLL peut donc contenir plusieurs plugins, à condition que leurs identifiants soient distincts.

## 3. Utiliser le contexte hôte

Les actions reçoivent un `IPluginHost` et un jeton d'annulation :

- `host.Log(message)` ajoute un message de niveau Information au journal. `host.Log(message, LogLevel.Warning)` permet de préciser le niveau (`Debug`, `Information`, `Warning` ou `Error`).
- `host.Result` transmet une valeur à l'action suivante de la macro.
- Une action qui définit toujours un résultat exploitable après réussite peut déclarer `SupportsResultVariable = true` sur son `PluginActionDescriptor`. L'application propose alors une destination facultative et copie le résultat en JSON après réussite. Ne l'activez pas pour une action qui retourne des secrets.
- `host.SetSecret(nom, valeur)` écrit dans le coffre général et remplace la valeur existante. Ne placez pas la valeur dans `host.Result` ou les journaux.
- `host.ExpandSecretHeaderTemplate(texte)` développe les jetons secrets dans une valeur d'en-tête HTTP ; le plugin doit empêcher les sauts de ligne et ne pas journaliser la valeur développée. `host.ExpandTemplate` ordinaire refuse les jetons secrets dans l'application.
- `host.RaiseEvent(name, payload)` émet un événement que les macros peuvent écouter.
- Toute action du plugin est aussi appelable depuis un script PowerShell avec `$eg.RunAction('IdDuPlugin', 'ActionId', valeur, cible)`. La valeur objet est sérialisée en JSON ; l'action reçoit la même `PluginActionData` et son résultat devient celui du script. Pour une action liée à une instance de démarrage (`IPluginInstanceProvider`), le quatrième argument désigne l'instance par son nom ; omis, il prend l'instance unique et, s'il y en a plusieurs, l'erreur énumère les noms disponibles.
- `host.GetMacros()` retourne les identifiants et noms des macros configurées ; `host.RunMacroAsync(id, cancellationToken)` exécute une macro active par son identifiant et signale une cible absente ou désactivée.
- `host.UserInterface` fournit `ShowMessage(message, title)`, `Confirm(message, title)` et `ShowDialog(UiDialog)` pour un dialogue déclaratif ; le contrat ne référence aucune API de toolkit.
- Pour une boîte de dialogue, décrivez-la avec `UiDialog` (`PluginContracts/Ui.cs`) et appelez `host.UserInterface.ShowDialog(uiDialog)` : l'hôte la dessine avec son propre toolkit. `UiCollection` couvre les listes éditables (ajout par sélection de fichiers ou de dossiers, retrait, réordonnancement, édition en ligne ou par sous-dialogue) et un champ `UiFieldKind.Path` ouvre le sélecteur natif de fichier ou de dossier (`UiPickerKind`). `UiDialog.Action` ajoute un bouton secondaire (par exemple « Tester la connexion ») qui reçoit les valeurs saisies, retourne un `UiActionFeedback` affiché par l'hôte et laisse la boîte ouverte.
- `UiFieldKind.Multiline` convient aux textes longs (barres de défilement, retours à la ligne) ; la propriété `InlineLabel = true` place le libellé à gauche du contrôle. Les dialogues gardent une marge de 16 px et leurs boutons de validation restent ancrés en bas à droite ; voir les [conventions visuelles des dialogues d’action](../Items/README.md#conventions-visuelles-des-dialogues-daction).
- Pour un champ `UiFieldKind.Password`, `HasStoredValue = true` affiche `*****` comme indicateur de présence sans remplir la valeur ; le plugin conserve la valeur enregistrée si la saisie est vide.
- `UiDialog.InitialWidth` permet d'adapter la largeur initiale d'un dialogue dont le contenu nécessite plus d'espace ; l'utilisateur peut toujours le redimensionner.
- `host.IdleTime`, `host.Monitors` et `host.HidDevices` exposent les capacités de la plateforme (inactivité, moniteurs DDC/CI, interfaces HID). Elles peuvent être `null` : testez leur présence et dégradez proprement au lieu d'appeler directement des API Windows.

Les actions longues devraient être asynchrones et vérifier `cancellationToken`. Les macros peuvent s'exécuter simultanément : synchronisez tout état partagé par les actions du plugin. En cas d'échec, signalez-le par une exception plutôt que de retourner une réussite factice.

## 4. Ajouter une configuration de démarrage (facultatif)

Un plugin qui doit écouter un périphérique ou exécuter une tâche de fond peut fournir un démarrage :

1. Redéfinissez `HasStartupConfiguration` pour retourner `true`.
2. Implémentez `CreateDefaultStartupConfiguration`, `ConfigureStartup` et `DescribeStartup`.
3. Lancez la ressource dans `StartupAsync`, en tenant compte du jeton d'annulation.
4. Arrêtez toutes les tâches et libérez toutes les ressources dans `ResetAsync`.

`StartupAsync` peut être appelé plusieurs fois sur la même instance de plugin, une fois par configuration active. Gérez séparément ces instances si nécessaire. `ResetAsync` est appelé avant un rechargement ou un redémarrage des plugins; `DisposeAsync` est appelé à la fermeture de l'application.

`IPluginInstanceProvider` est facultatif. Implémentez-le si les actions doivent être liées à une configuration de démarrage précise, comme des actions qui ciblent un récepteur particulier.

## 5. Construire et installer un plugin externe

Construisez le projet :

```powershell
dotnet build .\Plugins\MonPlugin\MonPlugin.csproj -c Release
```

Copiez le fichier `MonPlugin.dll`, son fichier `MonPlugin.deps.json` et les DLL de ses dépendances dans un sous-dossier distinct du dossier `Plugins` de l'application, par exemple :

```text
EventGhostDotNet.exe
Plugins\
  MonPlugin\
    MonPlugin.dll
    MonPlugin.deps.json
    DependancesDuPlugin.dll
```

Le chargeur lit `Plugins\plugins.manifest`, qui contient une DLL par ligne avec son empreinte SHA-256 séparée par `|` (par exemple `MonPlugin\MonPlugin.dll|0123…`). Le manifeste est généré à la compilation et à la publication pour les plugins intégrés. Sans manifeste, le chargeur applique la convention `Plugins\<Nom>\<Nom>.dll` et prend aussi les DLL placées à la racine de `Plugins`, sans parcourir récursivement les sous-dossiers : les dépendances d'un plugin ne sont donc plus prises pour des plugins. Pour un plugin ajouté à la main dans une version publiée, ajoutez sa ligne au manifeste avec son empreinte (ou supprimez le manifeste pour revenir à la convention, sans empreinte). Un plugin sans empreinte déclenche un avertissement de confiance au chargement ; une empreinte différente de celle du fichier fait refuser le plugin et journalise une erreur. Le chargeur utilise le fichier `.deps.json` pour résoudre les dépendances du plugin; le contrat `PluginContracts` est fourni par l'application et ne doit pas être copié comme une dépendance distincte. Placez un fichier `README.md` à côté de la DLL pour le rendre accessible depuis le menu Aide. Utilisez « Fichier > Recharger les plugins » (les contextes de chargement sont déchargés) ou redémarrez EventGhost .NET pour prendre en compte un plugin modifié. Le journal indique les plugins chargés ou les erreurs de chargement.

## 6. Intégrer le plugin au dépôt

Pour qu'un plugin soit construit et publié avec l'application :

1. Ajoutez son projet à `EventGhostDotNet.csproj` comme les projets des plugins intégrés.
2. Ajoutez-le à la liste passée à la cible `CopyBuiltInPlugins` pour copier sa DLL et son `.deps.json` dans `bin\...\Plugins\MonPlugin`.
3. Ajoutez les fichiers correspondants à la cible `PublishBuiltInPlugins`. Ces deux cibles régénèrent aussi `Plugins\plugins.manifest`, qui référence le plugin.
4. Documentez ses fonctionnalités dans `Plugins\MonPlugin\README.md`. Les README de plugins et ce guide sont copiés lors de la compilation et de la publication.

Les plugins sont chargés avec les droits de l'application. Installez uniquement des DLL de confiance.

## Exemples dans le dépôt

- Dans le dépôt source, `Plugins\Display\DisplayModule.cs` montre une action configurée avec un formulaire WPF.
- `Plugins\SystemTrayMenu\SystemTrayMenuModule.cs` montre un plugin sans action de macro qui fournit une configuration de démarrage.
- `Plugins\Logitech\LogitechModule.cs` montre l'association d'actions à plusieurs configurations de démarrage avec `IPluginInstanceProvider`.
