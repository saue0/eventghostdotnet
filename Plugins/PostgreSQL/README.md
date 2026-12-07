# Plugin PostgreSQL

Identifiant du plugin : `PostgreSQL`.

Ce plugin ajoute deux actions de macro pour lire et écrire dans une base PostgreSQL, sans passer par
un service intermédiaire. Les données restent dans votre serveur : EventGhost insère, Home Assistant
lit avec son intégration `sql`.

## Une instance par connexion

Chaque connexion est une **instance du plugin**, comme un compte Bluelink : elle apparaît comme une
ligne de la section « Démarrage », avec son nom, et les actions se créent **à partir de cette
connexion**. Le catalogue propose donc « Interroger PostgreSQL (Maison) », « Interroger PostgreSQL
(Bureau) », etc., et la ligne de macro affiche le nom de la connexion. Son activation ou sa
désactivation dans « Démarrage » commande les actions qui en dépendent.

La connexion se configure **une seule fois**, dans la section « Démarrage » du plugin, et non dans
chaque action :

- **Nom de la connexion** : libellé utilisé partout ensuite, par exemple `Maison` ;
- **Hôte** : nom ou adresse IP du serveur ;
- **Port** : 5432 par défaut ;
- **Base de données** et **Utilisateur** ;
- **Mot de passe** : jamais écrit dans `configuration.json`. Il est chiffré avec Windows DPAPI et
  conservé dans `%LOCALAPPDATA%\EventGhostDotNet\secrets\postgresql\<InstanceId>.secret`, un fichier
  par connexion. À la modification, `*****` indique qu'un mot de passe existe sans charger sa
  valeur dans le champ : sans nouvelle saisie, le mot de passe est conservé. Un jeton
  `{{$eg.secret.PgMotDePasse}}` y est aussi accepté et développé à l'exécution.
  La valeur développée n'est jamais journalisée, seul `Host:Port/Base` apparaît au journal ;
- **Mode SSL** : `Prefer` par défaut, ou `Require`, `VerifyFull`, `Disable` ;
- **Options supplémentaires** : mots-clés de chaîne de connexion ajoutés tels quels, par exemple
  `Search Path=public` ou `Command Timeout=15`.

La chaîne de connexion est assemblée à partir de ces champs ; il n'y a pas de chaîne à écrire à la
main.

Le bouton **Tester la connexion** du dialogue essaie la connexion avec les valeurs saisies, sans rien
enregistrer : la boîte reste ouverte et affiche soit le serveur joint (base, utilisateur, version de
PostgreSQL), soit le motif du refus (`SQLSTATE 28P01` pour un mot de passe refusé, par exemple). Un
mot de passe laissé vide utilise celui du coffre. Le test abandonne après 5 secondes, pour ne pas
bloquer la configuration quand le serveur est injoignable.

Ajoutez autant de connexions que de serveurs ; chacune a ses propres actions.

## Actions

**Interroger PostgreSQL (SELECT)** exécute une commande qui renvoie des lignes : `SELECT`, mais aussi
`INSERT … RETURNING`, `WITH`, `SHOW` ou `CALL`. Le résultat est un objet JSON :

- `rowCount` : nombre de lignes lues ;
- `columns` : noms des colonnes, dans l'ordre du résultat ;
- `rows` : tableau de lignes, chaque ligne étant un objet `colonne: valeur`.

En cas de doublon de nom de colonne (jointure), la dernière colonne de ce nom l'emporte.

**Exécuter une commande PostgreSQL** exécute une commande dont les lignes ne sont pas attendues
(`INSERT`, `UPDATE`, `DELETE`, DDL, `ON CONFLICT` sans `RETURNING`). Le résultat contient
`rowsAffected`, le nombre de lignes concernées.

Chaque action ne porte donc que :

- la **connexion** de son instance, affichée dans le titre de la boîte de dialogue ;
- la **commande SQL**, qui accepte les jetons ordinaires (`{{$eg.result.…}}`, `{{$eg.variable.…}}`),
  sauf les jetons secrets ;
- des **paramètres nommés** facultatifs, en objet JSON. Les valeurs sont transmises typées, jamais
  concaténées au SQL : `{"id": 42, "nom": "Alice", "actif": true}` pour
  `WHERE id = @id AND nom = @nom AND actif = @actif`. Un nombre devient `bigint` ou `numeric`, un
  booléen `boolean`, `null` une valeur nulle, et un objet ou un tableau du texte JSON à caster
  (`@donnees::jsonb`) ;
- un **délai d'expiration** de 1 à 300 secondes (30 par défaut), appliqué à la connexion et à la
  commande.

Une commande refusée par le serveur produit une erreur avec son `SQLSTATE` et le message de
PostgreSQL, par exemple `23505` pour une violation de clé unique. Une erreur réseau, une commande
invalide ou un dépassement de délai échoue l'action : le résultat de l'action précédente est alors
effacé par le moteur.

## Exemple

Insérer un trajet sans jamais créer de doublon (clé unique `(vehicule_id, source_start)`) :

```sql
INSERT INTO bluelink_trips (vehicule_id, source_start, debut, distance_km, payload)
VALUES (@vehicule, @source, @debut, @distance, @payload::jsonb)
ON CONFLICT (vehicule_id, source_start) DO UPDATE
   SET distance_km = COALESCE(EXCLUDED.distance_km, bluelink_trips.distance_km),
       payload     = EXCLUDED.payload
RETURNING (xmax = 0) AS insere
```

Avec **Interroger PostgreSQL** (`RETURNING` renvoie une ligne), la valeur se lit ensuite avec
`{{$eg.result.rows[0].insere}}` : `true` pour une insertion, `false` pour une mise à jour.

## Utilisation depuis PowerShell

Toute action de plugin est appelable depuis un script PowerShell, sans ligne de macro
intermédiaire. La connexion n'apparaît pas dans le script ; son nom se place en quatrième argument :

```powershell
$trajets = $eg.RunAction('PostgreSQL', 'Query', @{
    Sql = 'SELECT debut, distance_km FROM bluelink_trips ORDER BY debut DESC LIMIT 5'
}, 'Maison')

foreach ($trajet in $trajets.rows) {
    $eg.Log("$($trajet.debut) : $($trajet.distance_km) km")
}
```

Avec une seule connexion configurée, le nom est facultatif :

```powershell
$eg.RunAction('PostgreSQL', 'Query', @{ Sql = 'SELECT 1' })
```

La valeur objet est convertie en JSON, ce qui correspond à la configuration attendue par ce plugin ;
une chaîne est transmise telle quelle. Le résultat est identique à celui d'une ligne de macro.

## Lecture depuis Home Assistant

Les lignes écrites par le plugin se lisent sans code, avec l'intégration native
[`sql`](https://www.home-assistant.io/integrations/sql/) : un capteur par requête. N'utilisez pas le
rôle du plugin pour cela — créez un rôle en lecture seule, ainsi même un `configuration.yaml` exposé
ne permet pas de modifier les données :

```sql
CREATE ROLE ha_lecture LOGIN PASSWORD 'a-remplacer';
GRANT CONNECT ON DATABASE ma_base TO ha_lecture;
GRANT USAGE   ON SCHEMA public TO ha_lecture;
GRANT SELECT  ON public.bluelink_trips TO ha_lecture;
```

Le mot de passe va dans `secrets.yaml`, jamais dans `configuration.yaml` :

```yaml
bluelink_db_url: postgresql://ha_lecture:a-remplacer@192.168.0.10:5432/ma_base
```

Puis une entrée `sql:` par capteur, chacune portant son propre `db_url` (le schéma YAML n'a pas de
niveau serveur partagé). La colonne `column` devient l'état du capteur, toutes les autres colonnes
deviennent ses attributs :

```yaml
sql:
  - name: Bluelink dernier trajet
    unique_id: bluelink_dernier_trajet
    db_url: !secret bluelink_db_url
    column: state
    icon: mdi:car-clock
    query: >
      SELECT to_char(debut AT TIME ZONE 'America/Toronto', 'DD/MM HH24:MI') AS state,
             vehicule_nom,
             trim_scale(round(distance_km::numeric, 1))::text AS distance_km,
             duree_s,
             round(duree_s / 60.0)::int AS duree_min,
             round(vitesse_moy)::int AS vitesse_moy,
             round(vitesse_max)::int AS vitesse_max
      FROM public.bluelink_trips
      ORDER BY debut DESC
      LIMIT 1

  - name: Bluelink trajets aujourdhui
    unique_id: bluelink_trajets_aujourdhui
    db_url: !secret bluelink_db_url
    column: state
    icon: mdi:counter
    query: >
      SELECT count(*)::int AS state
      FROM public.bluelink_trips
      WHERE (debut AT TIME ZONE 'America/Toronto')::date
          = (now()  AT TIME ZONE 'America/Toronto')::date

  - name: Bluelink km aujourdhui
    unique_id: bluelink_km_aujourdhui
    db_url: !secret bluelink_db_url
    column: state
    unit_of_measurement: km
    device_class: distance
    icon: mdi:road-variant
    query: >
      SELECT trim_scale(coalesce(round(sum(distance_km)::numeric, 1), 0)) AS state
      FROM public.bluelink_trips
      WHERE (debut AT TIME ZONE 'America/Toronto')::date
          = (now()  AT TIME ZONE 'America/Toronto')::date

  - name: Bluelink trajets 7 jours
    unique_id: bluelink_trajets_7_jours
    db_url: !secret bluelink_db_url
    column: state
    icon: mdi:calendar-week
    query: >
      SELECT count(*)::int AS state
      FROM public.bluelink_trips
      WHERE debut >= now() - interval '7 days'

  - name: Bluelink km 7 jours
    unique_id: bluelink_km_7_jours
    db_url: !secret bluelink_db_url
    column: state
    unit_of_measurement: km
    device_class: distance
    icon: mdi:map-marker-distance
    query: >
      SELECT trim_scale(coalesce(round(sum(distance_km)::numeric, 1), 0)) AS state
      FROM public.bluelink_trips
      WHERE debut >= now() - interval '7 days'

  - name: Bluelink trajets recents
    unique_id: bluelink_trajets_recents
    db_url: !secret bluelink_db_url
    column: state
    icon: mdi:format-list-bulleted
    query: >
      SELECT count(*)::int AS state,
             string_agg(
               format('%s %s %s km %s min moy %s km/h',
                      to_char(debut AT TIME ZONE 'America/Toronto', 'DD/MM HH24:MI'),
                      vehicule_nom,
                      trim_scale(round(distance_km::numeric, 1)),
                      round(duree_s / 60.0)::int,
                      round(vitesse_moy)::int),
               E'\n' ORDER BY debut DESC) AS liste
      FROM (SELECT * FROM public.bluelink_trips ORDER BY debut DESC LIMIT 10) AS derniers
```

L'identifiant des entités vient du `name` : ces six requêtes créent `sensor.bluelink_dernier_trajet`,
`sensor.bluelink_trajets_aujourdhui`, `sensor.bluelink_km_aujourdhui`,
`sensor.bluelink_trajets_7_jours`, `sensor.bluelink_km_7_jours` et `sensor.bluelink_trajets_recents`.

Une carte `markdown` suffit pour l'affichage ; l'attribut `liste` contient déjà les lignes formatées,
un `\n` par trajet :

```yaml
type: markdown
content: >
  **Dernier trajet** :
  {{ states('sensor.bluelink_dernier_trajet') }} —
  {{ state_attr('sensor.bluelink_dernier_trajet', 'vehicule_nom') }},
  {{ state_attr('sensor.bluelink_dernier_trajet', 'distance_km') }} km en
  {{ state_attr('sensor.bluelink_dernier_trajet', 'duree_min') }} min
  (moy. {{ state_attr('sensor.bluelink_dernier_trajet', 'vitesse_moy') }} km/h,
  max. {{ state_attr('sensor.bluelink_dernier_trajet', 'vitesse_max') }} km/h).

  **Aujourd'hui** :
  {{ states('sensor.bluelink_trajets_aujourdhui') }} trajet(s),
  {{ states('sensor.bluelink_km_aujourdhui') }} km — 7 jours :
  {{ states('sensor.bluelink_trajets_7_jours') }} trajet(s),
  {{ states('sensor.bluelink_km_7_jours') }} km.

  {{ state_attr('sensor.bluelink_trajets_recents', 'liste') | replace('\n', '  \n') }}
```

### Points de vigilance

- **Redémarrage obligatoire** : l'intégration `sql` déclarée en YAML n'expose aucune action de
  rechargement. Toute modification du bloc `sql:` demande un redémarrage de Home Assistant ; un
  simple rechargement de la configuration YAML ne la reprend pas.
- **Rythme de rafraîchissement** : 30 secondes, non modifiable en YAML — un capteur déclaré ainsi
  n'a pas d'entrée d'intégration, donc pas d'option d'interrogation à désactiver, et il n'existe pas
  de `scan_interval`. Pour choisir la fréquence, déclarez le capteur dans l'interface (entrée
  d'intégration) au lieu du YAML.
- **Une seule ligne** est utilisée par requête : ces capteurs ne renvoient donc que des agrégats ou la
  première ligne. Le reste du jeu de résultats est perdu.
- **Décimales** : Home Assistant expose les attributs numériques sous forme de `float`, ce qui
  transforme `26` en `26.0` à l'affichage. Les colonnes destinées à l'affichage sont donc arrondies
  (`round`) et transmises en `::int` ou `::text`.
- **`trim_scale()` demande PostgreSQL 13 ou plus.** Sur un serveur plus ancien, utilisez
  `to_char(valeur, 'FM999999990.0')`, qui renvoie une chaîne de caractères.
- **Fuseau horaire** : les dates stockées sont des `timestamptz` ; `AT TIME ZONE` fixe le fuseau
  d'affichage des capteurs, indépendamment de celui du serveur ou du navigateur.
- La table et les noms de colonnes utilisés ici (`public.bluelink_trips`) sont ceux de l'exemple de
  trajets Bluelink ; adaptez-les à vos propres tables.

## Installation et dépendances

Le plugin utilise [Npgsql](https://www.npgsql.org/) (licence PostgreSQL). `Npgsql.dll` doit se trouver
dans `Plugins\PostgreSQL\`, à côté de `PostgreSQL.dll` et de `PostgreSQL.deps.json` : la compilation
et la publication de l'application le copient automatiquement. Pour une installation manuelle,
recopiez les DLL du dossier de sortie du projet.

Le plugin ouvre une connexion par action et la referme aussitôt : il ne conserve aucun état entre les
exécutions, ce qui rend inutile un redémarrage après un changement de configuration réseau.

## Limites

- Les commandes s'exécutent avec les droits de l'utilisateur PostgreSQL configuré. Créez un rôle
  dédié, limité aux tables nécessaires, et n'accordez pas `SUPERUSER`.
- Le texte des commandes et des paramètres est journalisé au niveau Debug ; ne placez pas de secret
  dans un paramètre ordinaire.
- Aucune protection contre les commandes destructrices : l'action exécute ce qu'on lui donne.
- N'exposez pas le port PostgreSQL sur Internet ; restez sur le réseau local ou un tunnel.
- Le chiffrement DPAPI est lié au compte Windows courant : une copie du profil ou une autre machine
  ne peut pas lire le mot de passe, et le plugin signale alors que la connexion ne peut pas être
  déchiffrée.
