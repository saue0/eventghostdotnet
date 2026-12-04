# Plugin OAuth2

Identifiant du plugin : `OAuth2`.

## Fournisseurs

Ajoutez une configuration de démarrage OAuth2 par fournisseur. Elle contient les points d'autorisation et de jeton, le Client ID, les scopes et le délai du consentement. Le Client secret n'est jamais écrit dans la configuration : il est chiffré avec DPAPI dans le profil Windows courant.

Le plugin prend en charge le flux Authorization Code avec PKCE. À la première exécution, il ouvre le navigateur puis écoute un callback HTTP temporaire sur `127.0.0.1` avec un port libre. Le jeton et le refresh token sont ensuite conservés dans le même coffre chiffré. Le refresh token est utilisé automatiquement lorsque le jeton expire.

Les navigateurs et fournisseurs doivent accepter une URL de redirection localhost dynamique selon leur politique.

## Action

**Obtenir un jeton OAuth2** renvoie un résultat JSON structuré :

```text
{{$eg.result.accessToken}}
{{$eg.result.tokenType}}
{{$eg.result.expiresAt}}
```

L'action Requête Web développe les variables dans son URL, ses en-têtes et son corps. Exemple d'en-tête :

```text
Authorization: Bearer {{$eg.result.accessToken}}
```

## Sécurité

- Les secrets et jetons sont chiffrés avec DPAPI et ne peuvent être lus que par le compte Windows qui les a enregistrés.
- Ils ne sont pas inclus dans les journaux ni dans les fichiers de configuration ordinaires.
- Un Client secret est facultatif pour les clients publics utilisant PKCE.
- Le coffre se trouve dans `%LOCALAPPDATA%\EventGhostDotNet\secrets\oauth2`.
- Une copie du profil ou une réinstallation Windows peut rendre les secrets illisibles ; le fournisseur devra être réauthentifié.
