# Plugin Wallpaper

Identifiant du plugin : `Wallpaper`.

Ce plugin fournit trois actions pour appliquer des fonds d'écran : télécharger des images de Bing, utiliser des images locales ou faire tourner les images déjà préparées dans le dossier temporaire.

## Configuration

Configurez l'action choisie dans une macro ou une séquence de démarrage.

## Actions

| Action | Fonction |
| --- | --- |
| **Fond d'écran — Bing du jour** | Télécharge des images de Bing. Configurez l'index de départ (de 0 à 7) et le nombre d'images (de 1 à 8), sans dépasser huit images au total ; l'index 0 correspond à l'image du jour. Chaque image est limitée à 50 Mo. L'ajout des informations système est facultatif. |
| **Fond d'écran — images locales** | Applique une ou plusieurs images dans l'ordre souhaité. Un dossier peut aussi être ajouté comme source : ses images (JPEG, PNG, BMP, GIF, TIFF) sont alors prises par ordre alphabétique au moment de l'exécution. La liste des sources défile lorsque la fenêtre est trop petite ; les boutons **Monter** et **Descendre** réordonnent la sélection, et cet ordre est celui d'application. L'ajout des informations système est facultatif. |
| **Fond d'écran — rotation aléatoire** | Utilise les images déjà préparées dans `%TEMP%\EventGhostDotNet\Wallpaper` et les répartit sur les écrans. L'image de départ est choisie au hasard puis les écrans reçoivent les images suivantes en rotation : avec 3 écrans et 5 images, chaque exécution affiche 3 images différentes et le départ change à chaque passage. Aucune configuration n'est nécessaire. |

## Événements

Ce plugin n'émet pas d'événement.

## Prérequis et limites

- Les chemins des images locales doivent rester accessibles à l'utilisateur qui exécute l'application. Les formats proposés sont JPEG, PNG, BMP, GIF et TIFF.
- Un dossier ajouté comme source est parcouru à chaque exécution : seules ses images directes sont utilisées (les sous-dossiers sont ignorés), ce qui permet d'ajouter des images au dossier sans reconfigurer l'action. Un même fichier n'est jamais appliqué deux fois.
- Lorsque l'ajout des informations système est activé, le plugin inscrit notamment le nom de l'ordinateur, le système, l'heure de démarrage, l'utilisateur et les informations des disques fixes.
- Les images préparées sont placées temporairement dans `%TEMP%\EventGhostDotNet\Wallpaper`. Le plugin applique les images aux écrans via les paramètres de fond d'écran Windows et nettoie les anciennes images générées qu'il ne réutilise plus.
- Seuls les écrans de la topologie d'affichage active reçoivent une image. Windows conserve parfois dans sa liste de fonds d'écran des entrées fantômes (`legacy_monitor_001`, écrans débranchés) : elles sont ignorées et signalées dans le journal de l'application.
- Les actions sont exécutées une à la fois pour éviter que deux traitements d'images se chevauchent.
- L'accès à Bing nécessite une connexion Internet.
