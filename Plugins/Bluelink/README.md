# Plugin Bluelink Canada

Identifiant : `BluelinkCanada`.

Le plugin configure une action **Obtenir un jeton Bluelink** liée à un compte de démarrage. Les identifiants, le Client secret, le Device ID et les jetons sont chiffrés avec Windows DPAPI dans `%LOCALAPPDATA%\EventGhostDotNet\secrets\bluelink`.

## Configuration Hyundai Canada

- Serveur : `mybluelink.ca`
- Client ID : `HATAHSPACA0232141ED9722C67715A0B`
- Client secret intégré : `CLISCR01AHSPA`
- Décalage UTC : `-5` par défaut, à adapter au compte
- Courriel et mot de passe Bluelink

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

Les niveaux Debug inscrivent l'endpoint et sa durée, le code HTTP/API, la taille des corps, les clés JSON reçues, l'état du cache, le refresh et le passage OTP. Les mots de passe, client secrets, access/refresh tokens, codes OTP, Device ID, corps et valeurs d'en-tête ne sont jamais inscrits.
