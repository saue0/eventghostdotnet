# Plugin Requête Web

Identifiant du plugin : `WebRequest`.

Ce plugin ajoute une action de macro permettant d'envoyer une requête HTTP ou HTTPS.

## Action

**Envoyer une requête Web** accepte :

- une méthode HTTP (`GET`, `POST`, `PUT`, `PATCH`, `DELETE`, `HEAD` ou `OPTIONS`) ;
- une URL absolue en `http://` ou `https://` ;
- des en-têtes, un par ligne au format `Nom: valeur` ;
- un corps facultatif encodé en UTF-8 ;
- un délai d'expiration de 1 à 300 secondes.

Le corps de la réponse est transmis au contexte de la macro comme résultat de l'action. S'il contient du JSON valide, le résultat conserve sa structure et peut être lu avec `{{$eg.result.chemin}}`, y compris dans PowerShell suivant avec `$eg.Result.chemin`. Une réponse non JSON reste une chaîne. Une réponse HTTP non réussie arrête l'action avec une erreur, mais son corps reste disponible. Les erreurs réseau et les dépassements de délai sont inscrits par le système d'exécution des macros.

## Prérequis et limites

- Le processus exécute les requêtes avec les droits réseau et système de l'application.
- N'enregistrez pas de secrets sensibles dans une macro partagée. Les en-têtes configurés font partie de la configuration persistée.
- Les redirections HTTP sont suivies par la configuration standard de `HttpClient`.
