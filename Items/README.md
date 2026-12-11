# Système

Ce document décrit les macros, actions et événements fournis par l’application.

## Configuration

Les macros et leurs déclencheurs sont configurés par l’utilisateur ; il n’existe pas de bibliothèque de macros système prédéfinies.

- Dans **Fichier > Préférences des macros**, le délai de passage en arrière-plan est configurable en secondes (30 secondes par défaut). Une demande qui dépasse ce délai continue son exécution sans bloquer les demandes suivantes. Le nouveau délai s'applique aux demandes qui démarrent après la modification.
- **Démarrage** est une séquence spéciale d’actions, distincte des macros. Elle s’exécute au démarrage de l’application et après le chargement ou le rechargement de la configuration, après l’initialisation des plugins actifs.
- **Bienvenue** est un exemple ajouté à une nouvelle configuration. Il écoute `Demo.Start` et écrit un message dans le journal ; ce n’est pas une macro système.

## Actions

Les actions système sont proposées lors de l’ajout d’une action à une macro ou à la séquence **Démarrage**.

Chaque action peut recevoir un nom facultatif, y compris les actions de plugin sans paramètres. Leur dialogue propose également la variable de résultat lorsque l'action la prend en charge.

| Action | Fonction |
| --- | --- |
| **Journaliser** | Écrit un message dans le journal. Le niveau peut être `Debug`, `Information`, `Warning` ou `Error`. |
| **Attendre** | Suspend la séquence pendant une durée en millisecondes, de 0 à 600 000. |
| **Signal sonore** | Émet le signal sonore Windows. |
| **Afficher un message** | Affiche une fenêtre non modale et redimensionnable ; la macro attend sa fermeture sans bloquer la fenêtre principale. Un objet ou tableau JSON valide est présenté dans une arborescence dépliable ; le bouton « Afficher le texte » conserve l'accès au message copiable. L'option JSON indente ce texte. |
| **Afficher une notification** | Affiche une notification dans le coin inférieur droit de l’écran, sans boîte de dialogue. Le titre est facultatif (nom de la macro par défaut). Une clé de remplacement facultative met à jour la notification existante de même clé. |
| **Question Oui/Non** | Pose une question ; le résultat transmis à l’action suivante est `Oui` ou `Non`. |
| **Arrêter la macro** | Termine la séquence en cours. |
| **Ouvrir une URL** | Ouvre une URL `http` ou `https` dans le navigateur par défaut. |
| **Script PowerShell** | Exécute un script PowerShell. Le nom facultatif de l’action apparaît dans l’arbre et le journal après le préfixe « Script PowerShell : » ; sans nom, la première ligne du script est affichée. Le contexte `$eg` permet notamment de journaliser, de définir un résultat et de déclencher un événement. Le bouton **Tester** exécute le texte courant avec les variables réelles de la session, sans événement ni résultat précédent ; ses effets sont réels. Son journal apparaît dans l’éditeur et la fermeture de celui-ci annule le test. |
| **Copier vers une variable** | Copie le résultat de l'action précédente ou une variable de session dans une autre variable de session, sans modifier le résultat transmis à l'action suivante. La valeur JSON conserve sa structure. |
| **Déclencher un événement** | Émet un nom d’événement et un payload facultatif. Le payload accepte les variables. Les macros associées à cet événement sont déclenchées. |
| **Définir la pastille de l’application** | Affiche une pastille simple ou un compteur sur l’icône de la barre des tâches Windows et sur l’icône de la zone de notification. La couleur est réglable parmi rouge, orange, jaune, vert, bleu, violet et gris. Le mode « Masquer » retire la pastille ; un compteur égal à 0 la retire également. Les nombres supérieurs à 99 sont affichés `99+`. Le compteur accepte les jetons décrits ci-dessous. |
| **Activer un élément** / **Désactiver un élément** | Active ou désactive un groupe, une macro, un événement, une action ou un démarrage de plugin. |
| **Jump** | Appelle une macro puis arrête la séquence courante, appelle une macro puis reprend cette séquence, ou saute à une action de la macro courante. |
| **If** | Compare le résultat de l’action précédente avec une valeur, sans tenir compte de la casse (`Est égale à`, `Contient`, `Est différente de`). Si la condition est fausse, l’action suivante est sautée. |
| **If / Jump / Else Jump** | Compare le résultat de l’action précédente puis applique la branche « Si vrai » ou « Sinon » : sauter à une action de la macro courante, sauter à une autre macro (exécutée puis arrêt de la macro courante), continuer à l’action suivante ou arrêter la macro. |

Les branches « Si vrai » et « Sinon » de **If / Jump / Else Jump** choisissent chacune leur mode indépendamment. Un saut vers une action reste dans la macro courante ; un saut vers une macro est conservé lors d’un copier/coller ou d’un déplacement de l’action, et la duplication d’une macro remappe la cible vers la copie lorsqu’elle désignait la macro dupliquée.

### Conventions visuelles des dialogues d’action

- Placer le champ facultatif **Nom de l'action** en premier dans le formulaire, sur une ligne horizontale : libellé aligné au centre verticalement, espacement de 8 px avant le champ, largeur minimale de 200 px sans étirement à la largeur du formulaire, remplissage de 6 px et 12 px sous la ligne. Les messages d'avertissement ou de contexte indispensables peuvent rester au-dessus.
- Garder une marge extérieure uniforme de 16 px entre le contenu du formulaire et les bords de la fenêtre.
- Garder les boutons en bas à droite, après les champs : marge supérieure de 12 px, actions secondaires puis **Annuler**, et bouton principal en dernier (à droite). Utiliser les dimensions et marges des boutons du thème, sans largeur minimale supplémentaire. Pour un dialogue qui peut grandir ou contient un éditeur, ancrer ce groupe en bas afin qu'il reste visible.
- Conserver environ 12 px entre les champs ou groupes de champs. Les fenêtres d'action standard utilisent une largeur de contenu adaptée au formulaire et restent non redimensionnables si tout leur contenu tient à l'écran.
- Pour un dialogue redimensionnable, garder les boutons visibles en bas et permettre aux champs multilignes de grandir en hauteur ; si le contenu ne tient plus, rendre le formulaire défilable. Les champs texte simples suivent la largeur disponible, sauf le nom de l'action.
- Prendre `PromptForScript` comme référence pour l'ordre général du contenu ; utiliser `AddActionNameField` pour la ligne du nom et `SetActionDialogContent` pour placer les boutons dans un pied de formulaire ancré en bas.
- Appliquer aussi `SetActionDialogContent` aux fenêtres d'exécution d'action : une propriété `Window.Padding` seule ne garantit pas les marges. Pour chaque fenêtre modifiée, vérifier les positions réelles à la taille minimale et après redimensionnement, y compris les différentes vues du contenu, avec les tests WPF.

Pour conserver une réponse WebRequest, indiquez `Reponse` dans le champ facultatif « Enregistrer le résultat dans une variable », ou placez **Copier vers une variable** après la requête. Les actions suivantes peuvent utiliser `{{$eg.variable.Reponse.code}}` et `{{$eg.variable.Reponse.body}}`, ou `$eg.Variable.Reponse` dans un script PowerShell. La destination est remplacée après réussite ; une action désactivée, annulée ou en erreur ne la modifie pas. Les variables sont partagées entre macros et disparaissent à la fermeture de l'application.

Ce champ est également proposé pour **Question Oui/Non**, **If**, **If / Jump / Else Jump**, **Script PowerShell**, les lectures de véhicules et trajets Bluelink, l'état et les PID d'un processus et la lecture d'entrée d'écran. Il copie le résultat sans le modifier, y compris s'il est `null`. Le test du script PowerShell écrit aussi dans la variable choisie.

Les actions **Journaliser**, **Afficher un message**, **Afficher une notification**, **Question Oui/Non**, **Ouvrir une URL**, **Définir la pastille de l’application** (compteur uniquement) et **Déclencher un événement** (payload uniquement) développent les variables suivantes dans leur texte (et dans le titre de la notification ou de la question) :

| Jeton | Valeur |
| --- | --- |
| `{{$eg.result}}` | Résultat de l’action précédente (vide s’il n’y en a pas). |
| `{{$eg.result.chemin}}` | Propriété d’un résultat JSON. Les objets imbriqués et indices de tableau sont acceptés, par exemple `{{$eg.result.utilisateurs[0].nom}}`. Une valeur absente donne du texte vide. |
| `{{$eg.event.name}}` | Nom de l’événement déclencheur. |
| `{{$eg.event.payload}}` | Payload de l’événement déclencheur. |
| `{{$eg.event.sourceId}}` | Source de l’événement déclencheur. |
| `{{$eg.event}}` | Événement déclencheur complet, au format JSON. |
| `{{$eg.variable.Nom}}` | Variable de session définie par `$eg.SetVariable` (nom sensible à la casse). Si sa valeur est un objet JSON, un chemin est accepté, par exemple `{{$eg.variable.Configuration.serveur.nom}}`. |

Un jeton inconnu est laissé tel quel ; une valeur absente est remplacée par du texte vide. Les jetons peuvent être entourés d’espaces et `$eg` ne tient pas compte de la casse. Pour **Ouvrir une URL**, le texte est développé avant la validation : l’URL finale doit commencer par `http://` ou `https://`. La clé de remplacement d’une notification est développée de la même manière. Les actions **If** et **If / Jump / Else Jump** développent également ces jetons dans « Valeur à tester » (vide = résultat précédent) et « Valeur attendue », ce qui permet par exemple de comparer `{{$eg.result}}` à `{{$eg.variable.Nom}}`.

## Événements

Les dialogues de saisie des événements utilisent les mêmes marges et boutons que les autres formulaires de l’application.

Les noms ci-dessous sont émis par l’application. Ils peuvent être ajoutés aux déclencheurs d’une macro ; la comparaison des noms ne tient pas compte de la casse.

| Événement | Moment d’émission |
| --- | --- |
| `System.Startup` | Au démarrage de l’application, après les actions de démarrage et le chargement de la configuration. |
| `System.ConfigurationLoaded` | Après le chargement initial ou le rechargement de la configuration. |
| `System.Show` | Lors de l’utilisation de **Afficher EventGhost**, du double-clic sur l’icône de notification ou d’une notification EventGhost. |
| `System.Hide` | Lors de l’utilisation de **Masquer EventGhost** ou de la fermeture de la fenêtre avec son bouton X. |
| `System.Exit` | Lorsque la commande **Sortie** est utilisée depuis l’icône de la zone de notification ; les macros correspondantes sont déclenchées avant la demande de fermeture. |

## Prérequis et limites

- Une macro ne se déclenche que si elle et ses groupes parents sont actifs et si son événement correspondant est activé. Une macro sans déclencheur reste exécutable manuellement.
- Une action désactivée est ignorée.
- Les événements personnalisés ne sont pas limités à cette liste : les actions système et les plugins peuvent émettre leurs propres noms et payloads.
