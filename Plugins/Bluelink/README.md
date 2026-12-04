# Plugin Bluelink Canada

Identifiant : `BluelinkCanada`.

Le plugin configure une action **Obtenir un jeton Bluelink** liée à un compte de démarrage. Les identifiants, le Client secret, le Device ID et les jetons sont chiffrés avec Windows DPAPI dans `%LOCALAPPDATA%\EventGhostDotNet\secrets\bluelink`.

## Configuration Hyundai Canada

- Serveur : `mybluelink.ca`
- Client ID : `HATAHSPACA0232141ED9722C67715A0B`
- Client secret intégré : `CLISCR01AHSPA`
- Décalage UTC : `-5` par défaut, à adapter au compte
- Courriel et mot de passe Bluelink

À la modification d'un compte, le courriel enregistré est affiché ; le mot de passe et le Client secret restent vides et sont conservés si aucun remplacement n'est saisi. Si les identifiants, le serveur ou le Client ID changent, les jetons en cache sont effacés pour forcer une nouvelle authentification.

Lorsqu'un nouvel appareil exige un code OTP (`7110`), le plugin demande son envoi par courriel, ouvre un dialogue pour le code et complète l'authentification. Le Device ID est stable tant que le secret de ce compte existe.

## Résultat

```text
{{$eg.result.accessToken}}
{{$eg.result.expiresAt}}
{{$eg.result.tokenType}}
```

Il peut être transmis à WebRequest avec :

```text
accessToken: {{$eg.result.accessToken}}
Deviceid: {{$eg.variable...}}
```

Le Device ID et les autres en-têtes spécifiques à Bluelink ne doivent pas être reconstruits dans WebRequest. Ajoutez une action API Bluelink dédiée si un appel personnalisé supplémentaire est nécessaire.

## Détails de trajets EV

L'action **Bluelink — obtenir les détails de trajets EV** appelle automatiquement :

```text
POST https://mybluelink.ca/tods/api/alerts/maintenance/evTripDetails
```

Configurez le `Vehicle ID` interne du véhicule, ou laissez-le vide si le compte contient un seul véhicule. Dans ce cas, le plugin appelle d'abord `vhcllst` et choisit automatiquement cet unique véhicule. L'action obtient ou renouvelle le jeton, ajoute `accessToken`, `Deviceid`, `vehicleId` et les en-têtes Bluelink, puis place le JSON de réponse dans `$eg.Result`. Accès sans reconfiguration :

```text
{{$eg.result.result.tripdetails[0].startdate}}
{{$eg.result.result.tripdetails[0].distance}}
```

L'action **Bluelink — lister les véhicules** appelle `vhcllst` et retourne la liste complète. Elle permet de relever le `vehicleId` lorsque le compte contient plusieurs véhicules.

## Diagnostics

Les niveaux Debug inscrivent l'endpoint et sa durée, le code HTTP/API, la taille des corps, les clés JSON reçues, l'état du cache, le refresh et le passage OTP. Les mots de passe, client secrets, access/refresh tokens, codes OTP, Device ID, corps et valeurs d'en-tête sensibles ne sont pas inscrits.

Pour une réponse non JSON autre que HTTP 429, le journal Debug indique aussi la version HTTP, le type et l'encodage du contenu, `Retry-After`, une éventuelle redirection et des indices de challenge ou de blocage Cloudflare, notamment les indices de pages de blocage standard. Un identifiant `CF-Ray` au format reconnu est affiché pour faciliter le diagnostic auprès du fournisseur ; toute valeur inattendue est masquée. Ces indices ne prouvent pas à eux seuls la cause du refus. Aucun extrait du corps ni cookie n'est journalisé.

Les réponses `gzip` et `deflate` sont décompressées avant l'analyse, y compris les pages d'erreur HTTP.

## Limitation des requêtes

Après une réponse HTTP 429, les appels vers le même serveur sont suspendus pour tous les comptes jusqu'à l'expiration de `Retry-After`. Les actions bloquées produisent un avertissement et n'effectuent aucune requête ; un refresh limité ne déclenche pas de connexion complète. La date de reprise est conservée entre les rechargements et redémarrages, dans un fichier protégé par DPAPI. Si `Retry-After` est absent, invalide ou expiré, le délai est de 60 secondes. Les requêtes simultanées sont coordonnées dans une même application ; plusieurs processus EventGhost distincts ne sont pas synchronisés.
