# Plugin Requête Web

Identifiant du plugin : `WebRequest`.

Ce plugin ajoute une action de macro permettant d'envoyer une requête HTTP ou HTTPS.

## Action

**Envoyer une requête Web** accepte :

- une méthode HTTP (`GET`, `POST`, `PUT`, `PATCH`, `DELETE`, `HEAD` ou `OPTIONS`) ;
- une URL absolue en `http://` ou `https://` ;
- des en-têtes dans un champ multiligne, un par ligne au format `Nom: valeur` ;
- un corps facultatif dans un champ multiligne, encodé en UTF-8 ;
- un délai d'expiration de 1 à 300 secondes.

Le résultat est un objet JSON avec :

- `code` : code HTTP numérique, par exemple `200` ;
- `header` : en-têtes de réponse et de contenu, chaque nom associé à un tableau de valeurs, même s'il n'y en a qu'une ;
- `body` : corps de réponse, structuré s'il contient du JSON valide, ou chaîne de texte sinon (vide si le corps est vide).

Exemples dans un champ d'action : `{{$eg.result.code}}`, `{{$eg.result.body.user.name}}` et `{{$eg.result.header.Content-Type[0]}}`. Dans PowerShell : `$eg.Result.code`, `$eg.Result.body.user.name` et `$eg.Result.header.'Content-Type'[0]`.

Le champ facultatif « Enregistrer le résultat dans une variable » permet de conserver toute la réponse après réussite, par exemple dans `Reponse` pour utiliser ensuite `{{$eg.variable.Reponse.body}}`. En cas d'erreur ou d'annulation, la variable conserve sa valeur précédente.

Une réponse HTTP non réussie provoque toujours une erreur : le moteur efface alors le résultat avant l'action suivante. Les erreurs réseau et les dépassements de délai sont également inscrits dans le journal.

Pour journaliser le résultat complet dans un script PowerShell placé immédiatement après la requête :

```powershell
$eg.Log("Résultat JSON : $(ConvertTo-Json -InputObject $eg.Result -Depth 100 -Compress)")
```

Le résultat affiché est celui de l'action précédente ; une action intermédiaire peut le remplacer. Les macros existantes qui lisaient directement le corps doivent ajouter `.body` à leurs chemins. Les en-têtes de réponse peuvent contenir des données sensibles, notamment des cookies : évitez de journaliser le résultat complet sans précaution.

Pour utiliser un secret sans l'inscrire en clair dans la configuration, placez par exemple `Authorization: Bearer {{$eg.secret.Token}}` dans les en-têtes. Les jetons secrets sont acceptés uniquement dans les valeurs d'en-têtes, pas dans l'URL ni le corps. Un secret absent ou contenant un saut de ligne empêche l'envoi. Les noms d'en-têtes sont journalisés, mais pas leurs valeurs.
Utilisez HTTPS : une requête HTTP transmet le secret sans chiffrement sur le réseau.

## Prérequis et limites

- Le processus exécute les requêtes avec les droits réseau et système de l'application.
- N'enregistrez pas de secrets sensibles dans une macro partagée. Les en-têtes configurés font partie de la configuration persistée.
- Les redirections HTTP sont suivies par la configuration standard de `HttpClient`.
