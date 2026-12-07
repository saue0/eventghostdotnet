# Plugin OAuth2

Identifiant du plugin : `OAuth2`.

## Fournisseurs

Ajoutez une configuration de démarrage OAuth2 par fournisseur. Elle contient les points d'autorisation et de jeton, le Client ID, les scopes et le délai du consentement. Le Client secret n'est jamais écrit dans la configuration : il est chiffré avec DPAPI dans le profil Windows courant.

Lorsqu'un Client secret est enregistré, `*****` indique sa présence sans le charger dans le champ. Laissez le champ inchangé pour le conserver ou saisissez une nouvelle valeur pour le remplacer.

Le plugin prend en charge le flux Authorization Code avec PKCE. À la première exécution, il ouvre le navigateur puis écoute un callback HTTP temporaire sur `127.0.0.1` avec un port libre. Le jeton et le refresh token sont ensuite conservés dans le même coffre chiffré. Le refresh token est utilisé automatiquement lorsque le jeton expire.

Les navigateurs et fournisseurs doivent accepter une URL de redirection localhost dynamique selon leur politique.

## Action

**Obtenir un jeton OAuth2** enregistre le jeton dans le secret nommé dans l'action, par exemple `TokenNodeRed`. La valeur précédente de ce secret est remplacée. Son résultat JSON ne contient que les métadonnées :

```text
{{$eg.result.tokenType}}
{{$eg.result.expiresAt}}
```

Exécutez cette action avant la requête : elle réutilise le jeton en cache ou le renouvelle si nécessaire. Exemple d'en-tête de l'action Requête Web :

```text
Authorization: Bearer {{$eg.secret.TokenNodeRed}}
```

Le jeton est également accessible avec `$eg.Secret.TokenNodeRed` dans PowerShell. Les actions OAuth2 créées avant ce changement doivent être modifiées pour choisir un nom de secret ; remplacez les usages de `{{$eg.result.accessToken}}`.

## Sécurité

- Les secrets et jetons sont chiffrés avec DPAPI et ne peuvent être lus que par le compte Windows qui les a enregistrés.
- Ils ne sont pas inclus automatiquement dans les journaux ni dans les fichiers de configuration ordinaires. Un script peut toutefois les divulguer explicitement.
- Un Client secret est facultatif pour les clients publics utilisant PKCE.
- Le coffre se trouve dans `%LOCALAPPDATA%\EventGhostDotNet\secrets\oauth2`.
- Le jeton utilisé par les macros est aussi stocké dans le coffre général `%LOCALAPPDATA%\EventGhostDotNet\secrets\vault`.
- Une copie du profil ou une réinstallation Windows peut rendre les secrets illisibles ; le fournisseur devra être réauthentifié.
