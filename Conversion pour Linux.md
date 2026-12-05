# Conversion pour Linux — audit et plan

État des lieux de la dépendance à Windows dans EventGhostDotNet et de ce qui manque pour une version Linux utilisable.
Chiffres et références relevés dans le dépôt le 30 novembre 2026.

## Résumé

La dépendance n'est plus dans le **moteur**, elle est concentrée dans **l'hôte d'interface et les services système**.

- `Core`, `PluginContracts` et 6 des 7 plugins sont en `net11.0`, sans API Windows, et les tests du cœur tournent sans Windows.
- L'application (fenêtre, arbre, journal, éditeurs, menus, notifications) est **100 % WPF** et représente l'essentiel du code d'interface.
- Les capacités Windows sont déjà isolées derrière cinq interfaces, mais il n'existe **aucune implémentation Linux** ni hôte graphique multiplateforme.
- Aujourd'hui le projet **compile** sous Linux (`dotnet build -p:EnableWindowsTargeting=true`) mais **ne peut pas y démarrer**.

Estimation : **~30 à 50 jours** pour une version Linux utilisable, **~10 à 15 jours** pour un hôte sans interface graphique (plugins, macros, configuration) qui rendrait déjà l'essentiel du moteur exploitable.

## Inventaire chiffré

| Couche | Volume | État |
| --- | --- | --- |
| `Core` + `PluginContracts` | ~3 000 lignes, TFM `net11.0` | Portable, testé sans Windows (86 `[Fact]`/`[Theory]`) |
| 6 plugins sur 7 (Display, FileWatcher, Logitech, ProcessWatcher, Scheduler, SystemTrayMenu) | `net11.0`, aucune API Win32 | Portable en code, dépend des services hôte |
| Plugin Wallpaper | `net11.0-windows`, `System.Drawing`, `user32`, registre | Windows uniquement |
| Application (fenêtre, arbre, journal, éditeurs, menus, notifications) | **45 `.cs` / 10 757 lignes + 16 XAML / 1 072 lignes** | 100 % WPF |
| `Platform/Windows/` | 9 fichiers / 1 037 lignes | 100 % Windows, mais **déjà derrière 5 interfaces** |
| `Ui/Avalonia/` | 7 fichiers : renderer de dialogues (~500 lignes) + coque minimale (`Program`, `App`, `MainWindow`, `ConfigurationPreview`) | Socle multiplateforme : rend les dialogues et affiche la configuration en lecture seule |

Configuration de compilation actuelle :

- `EventGhostDotNet.csproj` : `OutputType=WinExe`, `TargetFramework=net11.0-windows10.0.19041.0`, `UseWPF`, `UseWindowsForms`, `ApplicationIcon` (`.ico`), `ApplicationManifest` (`app.manifest`).
- `Plugins/Wallpaper/Wallpaper.csproj` : `net11.0-windows` + `UseWindowsForms`.
- Tous les autres projets : `net11.0`.
- Publication : `build/publish.ps1` ne connaît que `win-x64` et `win-arm64`, installateur Inno Setup.
- CI : `.github/workflows/ci.yml` sur `windows-latest` uniquement.

## Ce qui est déjà bon signe

- Les services plateforme sont abstraits dans `PluginContracts/PlatformServices.cs` (`ISessionState`, `IIdleTimeProvider`, `IMonitorService`, `IHidDeviceService`, `ITrayIconService`) et exposés nullables au plugin (`IPluginHost.IdleTime`, `Monitors`, `HidDevices`, `Session`).
- `Display` et `Logitech` gèrent déjà l'absence de service : `Display` affiche « La gestion des écrans n'est pas disponible sur cette plateforme » et `HidDevices` peut être nul.
- `MacroEngine` (`Core/Macros`) passe tous ses effets par `IMacroExecutionHost` : le moteur ne connaît ni WPF ni Windows.
- Les plugins sont chargés par `AssemblyLoadContext` avec un manifeste d'empreintes, et `PluginManifest` normalise déjà `\` vers le séparateur de la plateforme (`relativePath.Replace('\\', Path.DirectorySeparatorChar)`).
- Markdig et TextMateSharp sont portables ; seule la **peau** est WPF (FlowDocument, AvalonEdit, Emoji.Wpf).
- `Ui/Avalonia` interprète déjà le descripteur `UiDialog` de façon asynchrone et une coque minimale affiche la configuration en lecture seule : la frontière de contrat est propre, il manque l'interface complète.

## Ce qui manque, dans l'ordre

### 1. Un hôte d'application, pas seulement un renderer de dialogues

C'est le gros du travail : **~15 à 25 jours**.

`Ui/Avalonia` possède désormais une coque minimale (`Program.cs`, `App.axaml`, `MainWindow.axaml`) qui lit `configuration.json` et affiche la configuration en lecture seule ; elle n'est pas référencée par l'application WPF. Il reste à porter :

- l'arbre de configuration (icônes, lignes de liaison, éléments désactivés, développement automatique) ;
- le journal (filtres par niveau et catégorie, couleurs ANSI, sélection, indentation, défilement) ;
- les menus, le menu contextuel, les raccourcis clavier, l'accessibilité ;
- le glisser-déposer (groupes, macros, événements, actions, démarrages, lignes de journal) ;
- les éditeurs : `AvalonEdit` → `AvaloniaEdit`, `Emoji.Wpf` → rendu emoji de la police ;
- le rendu Markdown (`MarkdownFlowDocumentRenderer` → contrôles Avalonia) ;
- les notifications (`NotificationWindow`, `NotificationHistoryWindow`) ;
- le thème et le contraste élevé (`Theme/AppTheme.cs`) ;
- l'icône et le menu de la zone de notification.

La coque actuelle se lance avec `dotnet run --project Ui/Avalonia/EventGhostDotNet.Ui.Avalonia.csproj`, ou en passant un chemin de configuration en argument ; elle n'affiche que l'arbre, sans édition ni exécution.

Surtout, `MainWindow` (2 005 lignes) et ses partials (`MainWindow.Menus.cs`, `MainWindow.DragDrop.cs`, `MainWindow.MacroHost.cs`, `MainWindow.ScriptVariables.cs`, `MainWindow.Help.cs`, `Items/*/MainWindow.*.cs`) portent à la fois l'état et le rendu. Il faut extraire un **hôte sans UI** pour que les coques WPF et Avalonia partagent le même état, les mêmes commandes et la même persistance.

### 2. Une implémentation Linux des cinq services

**~8 à 12 jours.** Toutes les implémentations actuelles sont dans `Platform/Windows/` et sont instanciées en direct :

- `MainWindow.xaml.cs:259` crée `WindowsPlatformServices` ;
- `MainWindow.xaml.cs:562` crée `WindowsTrayIconService` dans `EnsureApplicationTrayIcon`.

Il manque une fabrique de services par plateforme (ou une injection au démarrage) et les équivalents suivants :

| Service Windows | Fichier | Équivalent Linux | Remarque |
| --- | --- | --- | --- |
| Session (verrouillage, veille) | `WindowsSessionState.cs` (`SystemEvents.SessionSwitch`, `PowerModeChanged`) | logind : `Lock`/`Unlock`, `PrepareForSleep` via DBus | Le package `Microsoft.Win32.SystemEvents` est Windows-only |
| Inactivité | `WindowsIdleTimeProvider.cs` (`GetLastInputInfo`) | XScreenSaver en X11 | Sous Wayland, pas d'équivalent fiable : `IdleHint` de logind est grossier, mieux vaut retourner « indisponible » |
| Écrans / DDC-CI | `WindowsMonitorService.cs` (`dxva2`, `user32`) | `ddcutil` ou libddcutil + permissions i2c | Sinon `null`, le plugin `Display` affiche déjà le message d'indisponibilité |
| HID | `WindowsHidDeviceService.cs` (SetupAPI, `hid.dll`, `CreateFile`, `CancelIoEx`) | `/sys/class/hidraw`, ouverture de `/dev/hidraw*`, règle udev | L'équivalent de `CancelIoEx` n'existe pas : la lecture en attente doit être repensée |
| Icône de notification | `WindowsTrayIconService.cs` (`NotifyIcon`, `RegisterHotKey`, `TaskbarCreated`) | StatusNotifierItem / AppIndicator | Sous GNOME, l'extension AppIndicator est requise ; Ctrl+Alt+E n'a pas d'équivalent Wayland |

### 3. Les conventions système

**~3 à 5 jours.**

- **Démarrage automatique** : `WindowsStartupRegistration.cs` écrit `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → fichier `~/.config/autostart/*.desktop`.
- **Journal des événements** : `WindowsEventLog.cs` → journald, ou simplement `errors.log`.
- **Thème** : `Theme/AppTheme.cs` lit `AppsUseLightTheme` dans le registre → portail `org.freedesktop.appearance` (`color-scheme`) ; le contraste élevé n'a pas d'équivalent uniforme.
- **Chemins** : `Environment.SpecialFolder.LocalApplicationData` fonctionne sous Linux (`~/.local/share`), mais la convention XDG sépare configuration (`~/.config`) et état/journaux (`~/.local/state`). Les textes d'interface citent encore `%LOCALAPPDATA%`, `Plugins\plugins.manifest` et `pwsh.exe`.
- **Polices et icônes** : `Segoe UI`, `Consolas`, `Segoe MDL2 Assets` (glyphes du ruban et de l'arbre) et `Emoji.Wpf` n'existent pas sur Linux ; prévoir une police d'icônes multiplateforme et une police à chasse fixe de repli.
- **Manifeste et icône** : `app.manifest` (DPI, `longPathAware`, `supportedOS`) et `Assets/EventGhostDotNet.ico` sont sans objet ; il faut une icône PNG/SVG et un fichier `.desktop`.

### 4. Blocages ponctuels mais réels

- **`EventWaitHandle` nommé** : `MainWindow.xaml.cs:333` crée `Local\EventGhostDotNet.Exit.<pid>`. Sous Unix, les événements système nommés ne sont pas pris en charge et le constructeur lève `PlatformNotSupportedException`. À remplacer par un `TaskCompletionSource`, un jeton d'annulation ou un `ManualResetEvent` non nommé.
- **Mutex nommé** : `SingleInstanceGuard.cs` utilise `Local\EventGhostDotNet.Instance`. Les mutex nommés **fonctionnent** sous Unix depuis .NET Core 1.0 et sont désormais de portée utilisateur ; seul le préfixe `Local\` n'a pas de sens hors Windows. Les named pipes passent par des sockets Unix, donc le mécanisme global (mutex + pipe) reste viable avec un nom neutre.
- **Notifications positionnées** : `NotificationService.cs` place les bulles en bas à droite de l'écran principal (`GetMonitorInfo`, `user32`). Sous Wayland, un client ne peut pas positionner ses fenêtres : il faudra soit passer par `org.freedesktop.Notifications`, soit accepter le placement du compositeur, soit documenter la limitation.
- **Raccourci global** : `RegisterHotKey`/`WM_HOTKEY` n'existe pas sous Wayland (portail `GlobalShortcuts`, peu pris en charge). À limiter à X11 ou à désactiver proprement.
- **Manifeste MSBuild** : les cibles `CopyBuiltInPlugins` et `PublishBuiltInPlugins` construisent des chemins avec `\` (`$(OutDir)Plugins\%(Filename)\...`, `DefaultItemExcludes`). À convertir en `/` ou en `[System.IO.Path]::Combine(...)` pour la publication Linux.

### 5. Le scripting et la distribution

**~2 à 4 jours.**

- `Core/PowerShell/PowerShellExecutables.cs` cherche `pwsh.exe` (nom avec extension), puis `Program Files\PowerShell\7`, `7-preview` et `WindowsApps`, et retombe sur Windows PowerShell 5.1. Sous Linux : chercher `pwsh` dans le `PATH`, pas de repli 5.1, option `UseWindowsPowerShell` réservée à Windows.
- `build/publish.ps1` : ajouter `linux-x64` et `linux-arm64`, l'absence de manifeste et d'icône `.ico`, et un paquet (tar.gz, AppImage ou Flatpak).
- CI : job `ubuntu-latest` avec `dotnet test` sur `Core`, publication Linux et smoke test headless. `--smoke-test` charge les plugins sans interface via `PluginRuntime`, mais passe aujourd'hui par `App` (WPF) : il faut le sortir dans un exécutable console ou un mode headless Avalonia.
- Les tests `Core` s'exécutent déjà sans Windows, mais `File.Replace` et les comparaisons `OrdinalIgnoreCase` de chemins de `PluginManifest` méritent une exécution réelle sur un système de fichiers sensible à la casse.

### 6. Le plugin Wallpaper

Restaura Windows-only, ou sera désactivé sous Linux :

- `System.Drawing.Common` n'est plus pris en charge hors Windows depuis .NET 7 (`PlatformNotSupportedException`) ;
- le module utilise trois `DllImport` de `user32.dll` et lit le registre (`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion`) ;
- un équivalent Linux demanderait un backend par environnement : X11 (`_XROOTPMAP_ID`, `feh`, `xwallpaper`), GNOME (`gsettings`), KDE (script de plasmoïde), Sway (`swaybg`). Ce n'est pas un simple portage.

## Ce qui restera spécifiquement Windows

Même après un portage complet :

- le plugin Wallpaper ;
- la qualité DDC/CI (dépend de `ddcutil` et des permissions i2c) ;
- le raccourci global et le positionnement des notifications sous Wayland ;
- les scripts PowerShell utilisant des cmdlets ou chemins Windows, et Windows PowerShell 5.1 ;
- l'installateur Inno Setup et la signature Authenticode ;
- les configurations utilisateur contenant des chemins `C:\...` (elles restent lisibles, mais leurs actions de fichiers échoueront).

## Plan recommandé

1. **1 à 2 jours — Rendre le cœur publiable sous Linux.** Séparer le smoke test de `App` WPF, publier `Core` + plugins en `linux-x64`, lancer les tests et le smoke test dans une CI `ubuntu-latest`. Signal immédiat, sans interface.
2. **5 à 8 jours — Services Linux avec dégradation propre.** `ISessionState`, `IIdleTimeProvider`, `IMonitorService`, `IHidDeviceService`, `ITrayIconService` en variantes Linux, avec `Monitors`/`HidDevices`/inactivité à `null` quand la fonction n'existe pas. Ajouter les chemins XDG, l'autostart `.desktop`, l'instance unique via socket Unix et la correction de l'`EventWaitHandle`.
3. **15 à 25 jours — Extraire l'hôte sans UI, puis la coque Avalonia.** D'abord l'arbre et le journal (le cœur de l'usage), ensuite les éditeurs, le glisser-déposer, le Markdown, les notifications et le thème.
4. **2 à 4 jours — Packaging et CI Linux.** Paquet, icône, `.desktop`, documentation ; notifications et thème en dernier, car ce sont les points les plus dépendants du compositeur.

Ordre de priorité si l'objectif est « utilisable pour l'automatisation » plutôt que « parité graphique » : les étapes 1, 2 et 4 donnent un hôte headless pilotable par configuration JSON et plugins, sans porter une seule ligne de XAML.

## Points à trancher

- **Deux coques ou une seule ?** Maintenir WPF et Avalonia en parallèle double le travail d'interface. À terme, Avalonia peut remplacer WPF sur Windows et Linux si le rendu (Markdown, emoji, DPI) est jugé suffisant.
- **Wayland ou X11 d'abord ?** Les notifications positionnées, les raccourcis globaux et l'inactivité ne sont fiables qu'en X11 ; Wayland impose des compromis fonctionnels à documenter.
- **Cible de publication** : tar.gz + `.desktop` (simple, universel) ou Flatpak (isolation, mais accès DDC/CI et HID à cadrer).
- **Sort du plugin Wallpaper** : désactivation explicite sous Linux ou backend par environnement.
