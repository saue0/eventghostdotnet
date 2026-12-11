# Plugin Microsoft Teams

Identifiant : `MicrosoftTeams`.

Le plugin lit dans l'interface Microsoft Teams sa présence ainsi que les appels entrants
et sortants, avec une logique UI Automation inspirée de MicTrayApp. Teams doit être ouvert
et accessible. Les libellés français et anglais de la version actuelle de Teams sont pris
en charge, mais des changements importants de son interface peuvent nécessiter une mise à
jour du plugin.

## Démarrage

Ajoutez **Microsoft Teams** dans la section de démarrage pour surveiller Teams en continu.
La surveillance utilise les événements Win32 des fenêtres Teams et regroupe les rafales
avant une lecture. La configuration règle le repli périodique de présence (5 à 300 secondes)
et d'appels (30 à 900 secondes), active séparément les appels entrants ou sortants et choisit
un préfixe d'événement. Les valeurs par défaut sont 60 secondes pour la présence et
300 secondes pour les appels. Les anciennes cadences par défaut sont migrées automatiquement.
Une lecture UI Automation complète reste coûteuse ; la plupart des changements sont désormais
déclenchés uniquement lorsque Teams crée, détruit, affiche, masque ou renomme une fenêtre.

Les événements suivants sont émis avec le préfixe configuré (`Teams` par défaut) :

- `Teams.State` — état initial ;
- `Teams.PresenceChanged` — changement de présence, avec la présence en charge utile ;
- `Teams.IncomingCallStarted` / `Teams.IncomingCallEnded` ;
- `Teams.OutgoingCallStarted` / `Teams.OutgoingCallEnded` ;
- `Teams.StateChanged` — état complet après une transition.

Les noms d'appel ne sont pas journalisés.

## Actions

- **Microsoft Teams — obtenir l'état** retourne un objet JSON avec `Status`,
  `IncomingCaller`, `OutgoingCallee`, `IsIncomingCall` et `IsOutgoingCall`.
- **Microsoft Teams — obtenir la présence** retourne le libellé de présence.
- **Microsoft Teams — obtenir l'appel entrant** retourne le nom détecté, ou une valeur vide.
- **Microsoft Teams — obtenir l'appel sortant** retourne le nom détecté, ou une valeur vide.

Les actions effectuent une lecture immédiate et n'exigent pas de configuration de
démarrage. Teams n'expose pas dans ce plugin d'action pour modifier la présence : cela
nécessiterait une API Teams autorisée ou une interaction supplémentaire avec l'interface.
