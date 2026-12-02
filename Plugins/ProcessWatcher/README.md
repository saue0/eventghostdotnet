# Plugin Surveillance de processus

Identifiant du plugin : `ProcessWatcher`.

Ce plugin détecte les transitions de présence d'un processus Windows et émet des événements. Ses actions permettent aussi de vérifier ou lancer un processus indépendamment de la surveillance.

## Configuration

Dans la section **Démarrage**, ajoutez **Surveillance de processus**, puis saisissez le nom du processus (avec ou sans extension `.exe`) et un préfixe d'événement sans espaces. Par exemple, le processus `notepad` avec le préfixe `Process.Notepad`. Vous pouvez ajouter plusieurs configurations.

## Actions

| Action | Fonction |
| --- | --- |
| **Lancer un processus** | Lance un programme ou une commande avec une ligne de paramètres facultative. Le lancement est asynchrone : la macro ne reste pas en attente de la fin du processus. |
| **Vérifier si un processus est actif** | Vérifie la présence d'au moins un processus portant le nom indiqué et retourne `True` ou `False` comme résultat de l'action. |
| **Arrêter un processus** | Demande la fermeture de toutes les instances correspondant au nom, puis les arrête de force après le délai configuré (10 secondes par défaut). |
| **Redémarrer un processus** | Récupère l'exécutable et les arguments de chaque instance correspondante, les arrête puis les relance individuellement. |
| **Attendre la fin d'un processus** | Attend la fin de toutes les instances présentes au début de l'action. Si aucune n'est présente, l'action se termine immédiatement. |
| **Obtenir les PID d'un processus** | Retourne les PID des instances présentes sous forme d'un tableau JSON, par exemple `[123,456]`, ou `[]` si aucune instance n'existe. |

Dans l'action, sélectionnez ou saisissez le programme à lancer, puis ses paramètres sous la forme attendue par le programme. Par exemple, `notepad.exe` avec `"C:\Temp\Mon fichier.txt"`.

Lorsqu'un chemin absolu est indiqué pour le programme, son dossier est utilisé comme dossier de travail. Dans le cas contraire, Windows recherche la commande dans l'environnement courant.

Pour démarrer un programme seulement s'il n'est pas déjà actif, ajoutez successivement à une macro :

1. **Vérifier si un processus est actif**, avec son nom sans chemin, par exemple `notepad` ou `notepad.exe`.
2. **If**, avec la valeur à tester vide, la comparaison « égale » et la valeur attendue `False`.
3. **Lancer un processus**, avec le programme et ses paramètres.

La vérification porte sur le nom du processus, sans distinguer les chemins ni les arguments ; plusieurs programmes portant le même nom sont donc considérés identiques. Elle représente un état ponctuel : un processus peut démarrer ou s'arrêter entre la vérification et le lancement.

Les actions d'arrêt et de redémarrage ciblent **toutes les instances** portant le nom indiqué, même si leurs chemins ou arguments diffèrent. Vérifiez le nom avant de les utiliser : la fermeture forcée peut entraîner une perte de données. Le délai s'applique à l'ensemble des instances ; un délai de zéro force immédiatement l'arrêt après la demande de fermeture. Les processus sans fenêtre principale ne peuvent pas recevoir cette demande et sont arrêtés de force à l'expiration du délai. Les sous-processus ne sont pas arrêtés automatiquement.

Le redémarrage exige Windows et des droits suffisants pour lire l'exécutable et la ligne de commande de chaque instance. Si leur récupération échoue, aucune instance n'est arrêtée. Le dossier de travail original, l'environnement et les privilèges ne sont pas conservés : le programme est relancé avec le dossier de son exécutable et l'environnement et les droits de l'application. Si une fermeture ou un lancement échoue après le début de l'opération, l'erreur est signalée ; les instances déjà arrêtées ou relancées ne sont pas restaurées automatiquement. Si aucune instance n'est présente, le redémarrage ne lance rien.

L'attente et la liste des PID utilisent un instantané : elles n'incluent pas les instances apparues après le début de l'action. L'attente peut être annulée avec la macro, mais ne comporte pas de délai maximal.

## Événements

| Événement | Quand il est émis | Payload |
| --- | --- | --- |
| `<préfixe>.Started` | Lorsqu'un processus apparaît alors qu'aucun processus du même nom n'était actif. | Nom du processus. |
| `<préfixe>.Stopped` | Lorsque le dernier processus du même nom disparaît. | Nom du processus. |

## Prérequis et limites

- Si un processus est déjà actif au démarrage de la surveillance, aucun événement initial n'est émis.
- L'état est vérifié toutes les secondes ; un processus très bref peut démarrer et se terminer entre deux vérifications sans être détecté.
- La surveillance s'arrête au rechargement de la configuration ou au redémarrage des plugins.
