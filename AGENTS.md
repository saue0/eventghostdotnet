# Instructions du dépôt

## Noms et affichage des actions

- Toute action, y compris une action de plugin sans paramètres, doit permettre un nom facultatif.
- Dans l'arbre et le journal, conserver le préfixe du type d'action et placer le nom après celui-ci, comme pour `Script PowerShell : Mon nom`. Sans nom, conserver la description habituelle.
- Ne pas ajouter le nom personnalisé au début de la description propre de l'action.

## Formulaires et fenêtres

- Suivre les [conventions visuelles des dialogues d'action](Items/README.md#conventions-visuelles-des-dialogues-daction), pour la configuration **et** les fenêtres affichées à l'exécution.
- Prendre le formulaire PowerShell comme référence. Placer le nom facultatif en haut, sur une ligne horizontale, avec les mêmes dimensions et espacements ; les avertissements indispensables peuvent le précéder.
- Prévoir 16 px de marge extérieure, environ 12 px entre les groupes et un pied de boutons ancré en bas à droite, avec le bouton principal en dernier. Utiliser les dimensions du thème.
- Dans les fenêtres WPF d'action, réutiliser `SetActionDialogContent` et `AddActionNameField` lorsque ces éléments sont nécessaires. Ne pas compter sur `Window.Padding` seul pour les marges.
- Adapter la largeur au contenu sans couper les champs ni les boutons. Pour les fenêtres redimensionnables, vérifier le comportement réel du redimensionnement : le contenu extensible grandit et les boutons restent visibles.
- Les champs de texte multiligne doivent permettre les retours à la ligne et disposer de barres de défilement adaptées. Les fenêtres contenant ces champs doivent être redimensionnables lorsque l'utilisateur doit pouvoir agrandir la zone de saisie.
- Respecter les mêmes principes dans les dialogues de plugins et maintenir les renderers WPF et Avalonia cohérents lorsqu'un contrat UI partagé évolue. Voir le [guide des plugins](Plugins/CREER_UN_PLUGIN.md).
- Vérifier les positions et marges réelles à la taille minimale et après agrandissement, ainsi que chaque vue du contenu ; ne pas se limiter à comparer les propriétés déclarées. Ajouter ou adapter des tests WPF ciblés et contrôler le rendu avec le thème de l'application.

## Action « Afficher un message »

- La fenêtre est redimensionnable et non modale : la fenêtre principale reste utilisable, mais la macro attend la fermeture du message. L'annulation de la session ferme le message et arrête l'attente.
- Un objet ou tableau JSON valide est navigable dans une arborescence dépliable ; conserver l'accès au texte copiable. Les autres messages restent affichés en texte.
- L'option de formatage JSON ne modifie que l'affichage : conserver le résultat d'origine pour l'action suivante.

## Secrets

- Masquer les nouvelles saisies et appliquer aux champs secrets les mêmes dimensions et le même thème qu'aux autres champs.
- Un secret enregistré est signalé par l'indicateur visuel fixe `*****`, sans préremplir le champ avec sa valeur. L'indicateur n'est jamais une valeur à enregistrer.
- Une saisie vide conserve le secret enregistré ; une nouvelle saisie le remplace. Ne pas exposer les secrets dans la configuration, les journaux ou les résultats d'action.

## Validation

- Préserver les comportements existants et ajouter des tests ciblés pour les changements. Pour les fenêtres d'action WPF, exécuter les tests pertinents du projet `Tests\EventGhostDotNet.Wpf.Tests`.
- Mettre à jour la documentation directement concernée lorsque les règles ou comportements évoluent.
