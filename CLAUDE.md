# Reco+ — règles de travail

Plugin Jellyfin 12.2 à 12.4 (.NET 10 ; compilé contre 12.2, la CI compile aussi contre les derniers paquets 12.x) :
recommandations personnelles précalculées qui remplacent celles de Jellyfin, rangées d'accueil de Home Screen Sections
(HSS), titres hors bibliothèque par Seerr (mode étendu), calibrage sur l'historique. Mainteneur : crocodile13.

**Dépôt public** : tout ce qui sort est public (fichiers, commits et leurs adresses, PR, wiki, releases, artifacts,
journaux de CI) : aucune information personnelle ou privée (nom réel, e-mail, adresse, nom de machine, chemin personnel),
aucune donnée réelle de visionnage, aucun secret ; le mainteneur s'y nomme crocodile13 ou « le mainteneur ». Vérifié par
la CI (`tools/privacy.py`, testé par `tools/test_privacy.py`) : mots privés du secret `PRIVACY_WORDS`, motifs de clés,
jetons, adresses e-mail et chemins personnels, adresses masquées des commits.

## Où va quoi

Ce fichier ne garde que ce qui vaut pour tout le projet et dont l'oubli ferait faire une erreur. Avant d'y ajouter une
ligne : « est-ce vrai partout, et l'oublier me ferait-il me tromper ? » Sinon, elle va ailleurs :

| Quoi | Où |
|---|---|
| Ce qui peut se vérifier automatiquement | un test, un lint, la CI (ici au plus une ligne qui le nomme) |
| Les règles du code et ce qui vérifie chacune | `docs/code-charter.md` (une règle sans contrôle y est marquée « not yet ») |
| Ce qui doit tenir au moment d'agir (commande, modification d'un fichier) | un hook Claude Code : `tools/hooks.py` (`.claude/settings.json`), blocage ou rappel du domaine |
| Le pourquoi d'un bout de code, un piège local | un commentaire juste à côté du code |
| Détail du moteur, des sections, de la page, des plugins voisins, mesures de référence | `docs/notes-dev.md`, lu avant d'y toucher |
| Ce qu'un administrateur ou un utilisateur doit savoir | le wiki (fr et en, à la première personne) |
| L'histoire : versions, tickets, ce qui a changé quand | `CHANGELOG.md` et git |
| Préférences et décisions du mainteneur, ce qui reste à faire | mémoires de l'assistant et son arbre des tâches |

Un piège rencontré devient d'abord un contrôle, sinon un commentaire près du code ; il ne vient ici que s'il touche la
façon de travailler partout. L'audit périodique (mémoires, ce fichier, les notes) retire ce qu'un contrôle couvre
désormais et ce qui ne correspond plus au code.

## Carte du code

- `src/RecoPlus.Engine/` : moteur pur, sans dépendance Jellyfin, testable seul (signaux, score, classement, sections,
  répartition des rangées, listes du moment, exploration, calibrage, réglages, textes et traductions).
- `src/Jellyfin.Plugin.RecoPlus/` : intégration — `Service/` (calcul, données), `Integration/` (HSS et autres plugins par
  réflexion, script de l'accueil, garde de compatibilité, plugins manquants), `Seerr/`, `Data/` (fichiers du plugin),
  `Api/` (routes), `Configuration/` (réglages, migrations), `Web/` (page de configuration, page des utilisateurs, script
  de l'accueil).
- `tests/RecoPlus.Tests/` (xUnit), `tests/client/` (jsdom), `tests/integration/` (vrai Jellyfin en Docker, `sim.py`,
  navigateur), `prototype/` (moteur Python de référence, parité 1e-9 par `golden.json`), `tools/` (compatibilité,
  confidentialité, notes de version, contrôle des PR, export), `assets/`, `docs/notes-dev.md`.
- Le détail de chaque fichier, du calcul, du calibrage, de la page et des faits vérifiés chez les autres plugins :
  `docs/notes-dev.md`.

## Commandes

```
./build.sh                                                     # tests, compilation, paquet (SDK .NET 10)
dotnet test tests/RecoPlus.Tests -c Release
cd tests/client && npm install --no-save jsdom@24.1.3 && for f in *.test.mjs; do node "$f" || break; done
npx --yes eslint@9.17.0 src/Jellyfin.Plugin.RecoPlus/Web/configPage tests/client   # noms inutilisés ou non définis
python3 tools/web.py build                                     # page de réglages : générée depuis Web/configPage/ (gabarit + modules ES)
TEST_ONLY='^pays' node configpage.test.mjs                         # seulement les tests dont le nom correspond
npx --yes jscpd@4.0.5 --config .jscpd.json                     # code répété (la CI échoue s'il y en a)
cd prototype && python golden.py ../tests/RecoPlus.Tests/golden.json
cd tools/reco-export && python test_reco_export.py
python3 tools/compat.py check                                  # fenêtre Jellyfin partout où elle est répétée
python3 tools/privacy.py "origin/main..HEAD"                   # rien de personnel (PRIVACY_WORDS pour les mots privés)
git config core.hooksPath .githooks                            # une fois par clone : commit refusé s'il publierait du personnel ou ferait grossir un fichier listé
git config merge.health.driver "python3 tools/health.py merge %O %A %B"   # once per clone: size budgets merged by git (.gitattributes)
python3 tools/changelog.py collect                             # lignes « Changelog: » des PR mergées depuis la release
python3 -W error tools/test_hooks.py                           # hooks : règles bloquantes et rappels par domaine
python3 tools/english.py check                                 # commentaires en anglais (hors PENDING, en cours de bascule)
python3 tools/health.py check                                  # tailles : 600 l. par fichier, 80 par fonction, liste qui ne fait que rétrécir
```

Sans accès NuGet : le moteur et les tests se compilent avec un projet local qui référence `RecoPlus.Engine.csproj` et un
petit substitut de xUnit (`[Fact]`, `Assert`) ; le code du plugin se vérifie par compilation Roslyn partielle en comparant
les diagnostics avant et après. La vraie compilation est celle de la CI.

## Livraison

- Tout passe par `main`, sans branche de développement : une branche partant de `origin/main` à jour, une PR par sujet
  (poussée tôt pour que l'intégration tourne pendant le reste), CI et intégration vertes, rapport relu, alertes de la PR
  vérifiées **dans une étape à part** puis merge `--rebase`. Une correction après push = un commit de plus sur la branche.
- Le dépôt n'accepte que les fusions par rebase et le force-push m'est refusé : une branche de PR en retard sur `main`
  ne s'y met jamais à jour en fusionnant `main` (le commit de fusion empêche le rebase) ; la rebaser en local, et si elle
  était déjà poussée, la pousser sous un nouveau nom en remplaçant la PR.
- **Numéros de version** `1.MINEUR.CORRECTIF.0` (le catalogue de Jellyfin attend quatre nombres, le dernier reste 0) :
  correctif = un défaut corrigé, rien de nouveau de visible ; mineure = une fonction ou un changement visible, la mise à
  jour garde les réglages et l'accueil ; majeure = seulement une vraie rupture (nouvelle interface des plugins de
  Jellyfin, réglage abandonné sans reprise). Une version publiée = un ensemble cohérent : les PR intermédiaires se mergent
  sans version, un correctif qui gêne des utilisateurs sort tout de suite. Pas de préversion publique (essais : branches
  `sim-*` et PR). Une version publiée ne se modifie pas.
- **Monter une version** : `Version`, `AssemblyVersion`, `FileVersion` du csproj ; `meta.json` (version, texte du
  catalogue) ; dans `CHANGELOG.md`, « Unreleased » renommée `## [1.x.y] - AAAA-MM-JJ` (phrase « Jellyfin A to B. résumé »
  en tête), sa référence de comparaison en bas, une « Unreleased » vide au-dessus. **`manifest.json` ne se touche
  jamais** (sauf pour retirer une version, ci-dessous) : la publication (`release.yml`, après une CI verte sur `main`) y
  ajoute l'entrée une fois le zip publié. La
  CI vérifie le format, le catalogue (ordre, versions publiées seulement, rien de plus récent que `meta.json`) et la
  section datée (`tools/changelog.py check`). Avant de publier : relecture complète du plugin, pas seulement des
  changements.
- **Défaut dans une version publiée** : par défaut, un correctif `1.x.(y+1)` publié au plus vite, sans toucher au
  catalogue. **Retrait** seulement si la version casse vraiment (perte de données, serveur qui ne démarre plus, accueil
  vide pour tous, faille de sécurité) et que le correctif ne peut pas sortir tout de suite : une PR `fix(release):
  withdraw 1.x.y from the catalogue` supprime seulement son entrée de `manifest.json` (les serveurs qui l'ont la gardent,
  une nouvelle installation prend la précédente), sa release GitHub reste (immuable), le correctif le dit dans sa rubrique
  Upgrading. La publication se décide sur l'existence de la release, pas sur le catalogue : un retrait ne republie rien.
- **Notes de version** ([Keep a Changelog](https://keepachangelog.com/en/1.1.0/)) : « Unreleased » rempli à partir des
  lignes `Changelog:` des PR mergées (`tools/changelog.py collect`, relu), versions datées, rubriques Added / Changed /
  Fixed / Security / Upgrading, références de comparaison. La release GitHub (« Reco+ 1.x.y ») reprend la section de sa
  version (`tools/changelog.py notes`) ; le texte du catalogue (`meta.json`, Markdown rendu par Jellyfin) est court :
  « 1.MINEUR.CORRECTIF (Jellyfin A to B): » et le résumé, 3 à 6 points, « Settings are kept » et le lien des notes,
  environ 80 mots. Écrit pour l'administrateur : ce qu'il voit, pas comment c'est fait.
- **Ton de tout ce qui est publié** (notes, catalogue, README, wiki, PR) : neutre et professionnel, sans émojis ni effets.
- **Badges** (shields.io, texte alternatif anglais complet, aucun service qui collecte) : un badge = un fait utile d'un
  coup d'œil que rien d'autre au même endroit ne dit (ni le titre, ni un libellé de GitHub), trois au plus, seulement en
  tête du README et des notes d'une release (fenêtre Jellyfin, statut qui distingue une release). Couleurs à sens fixe,
  les mêmes que l'interface : bleu Jellyfin `00a4dc` compatibilité, bleu information, vert état bon ou étape, orange
  précaution (même sens que la pastille « expérimental »), gris absence. Les 1.0.x sont des préversions « (development
  build) », la 1.1.0 porte « first grouped release ».
- **Nommage des PR et des commits** ([Conventional Commits](https://www.conventionalcommits.org/)) : `type(domaine):
  résumé` en anglais, minuscule après les deux-points, 72 caractères au plus ; types et domaines de la liste de
  `tools/pr_check.py` (CONTRIBUTING et le modèle de PR la répètent : les changer ensemble). La description se termine par
  `Changelog: …` (phrase pour l'administrateur) ou `Changelog: none`, exigée quand `src/` change. Vérifié par
  `.github/workflows/pr.yml`, qui pose l'étiquette du type (une seule source : `.github/labels.json`, `tools/labels.py`
  check en CI, `sync` aligne les étiquettes du dépôt) ; robots exemptés, contributeur extérieur averti seulement. Jalon
  GitHub de la version (`1.x.y`) sur chaque PR qui part dans une version.
  Auteur : `crocodile13 <134718087+crocodile13@users.noreply.github.com>`.
- **PR des autres** : contributeurs extérieurs vérifiés par la CI, validés et mergés **par le mainteneur seulement** (jamais
  moi, sauf demande explicite). Dependabot : je vérifie (CI verte, nombre de tests inchangé, intégration verte si `src/`
  change ; une dépendance fournie par Jellyfin ne dépasse jamais sa version), je merge les saines, je ferme les autres
  avec la raison et j'empêche leur retour dans `dependabot.yml`. Je ne commente jamais un ticket ni une discussion.
- **Alertes de sécurité** (CodeQL, analyse IA, Dependabot, secrets) : relevées à chaque session et sur chaque PR,
  corrigées dans le code ; une vraie fausse alerte est fermée par le mainteneur (je donne la commande), jamais par moi.
- Captures du README et du wiki (`assets/screenshots/`) : refaites par le bot après chaque publication ; ouvertes et
  relues avant d'être citées ou commitées.

## Conventions

- **Anglais par défaut pour tout** (décision du mainteneur, 2026-12-08) : code, commentaires et docs XML (phrases
  complètes), noms des tests, documentation, fichiers, commits, PR, notes de version, journaux, catalogue. Le français est
  une traduction (interface, README.fr, wiki fr). Tout nouveau texte suit cette règle dès maintenant ; l'existant encore
  en français (commentaires, ce fichier) bascule pour 1.8.0 sans changement visible. Interface :
  anglais, français, allemand, espagnol.
- **Traduction** : le texte anglais est la clé de `french.json`, `german.json`, `spanish.json` (moteur) ; un nouveau
  texte se traduit dans les trois (test), avec les mêmes paramètres. Deux textes que l'anglais écrit pareil et le
  français non (accord) : un contexte après « | » (`on|feminine`), retiré à l'affichage en anglais. Une clé française de
  1.7 encore trouvée (donnée enregistrée) se relit par l'inverse de `french.json`. Un texte affiché passe par
  `Texts.Pack` / `Texts.T` / `Texts.Translatable`, jamais `$"…"` ni concaténation ; un état gardé en mémoire reste
  emballé et se rend à la frontière (contrôleur, notifications, journaux en anglais). Page : `t()` / `tf()`,
  `translateDom`. Une donnée (titre, genre) ne se traduit jamais. Pas de code de langue (« .fr. », « .de. ») dans le nom
  d'une ressource (MSBuild en ferait un assembly satellite).
- `TreatWarningsAsErrors` : un avertissement casse la CI. Dans l'espace de noms `Jellyfin.Plugin.RecoPlus`, `using
  RecoPlus.Engine;` (sinon CS0234). Une méthode ne porte pas le nom d'un type qu'elle renvoie.
- **Secrets** : magasin à part, liés à l'adresse pour laquelle ils ont été saisis (jamais d'après une valeur de la
  requête), jamais en clair dans le code, la configuration, les journaux ni l'interface (4 derniers caractères au plus).
- **Moteur** : valeurs automatiques continues (√n, log, interpolation) plutôt que des paliers ; toute nouveauté mesurée
  (calibrage, validation croisée par comptes, banc) avant de fixer son défaut — sans gain prouvé, coupée ou neutre, et
  marquée « expérimental » sur la page ; jamais « plus pertinent » sans mesure ; déterministe (mêmes entrées, mêmes
  listes) ; un changement de calcul se fait aussi dans le prototype (`golden.json`, parité 1e-9).
- **Calcul parallèle** : un `Context` par fil (`ctx.Fork()`), rien de modifiable partagé entre comptes, les appels
  Jellyfin et HSS avant la boucle. **Mémoire bornée partout** (index, caches, tout cache par réglage).
- **L'extérieur est hostile** (Seerr, TMDb, autres plugins, métadonnées, requêtes, fichiers) : délais, disjoncteur, bornes
  de taille avant lecture, types et formats vérifiés, regex à quantificateurs bornés et délai, jamais de HTML inséré
  tel quel (`textContent`), aucune redirection suivie pour une requête qui porte un secret.
- **Workflows** : jamais de `${{ … }}` collé dans un script `run:` (passer par `env:`) ; une valeur lue d'un fichier du
  dépôt est vérifiée avant usage ; actions épinglées par SHA.

## Interface (page de configuration, page des utilisateurs, script de l'accueil)

- **Style de Jellyfin d'abord** : ses composants, classes et variables de thème ; notre CSS ne fait que la mise en page,
  préfixée, en CSS plat ; aucune couleur en dur hors repli ; jamais le CSS d'un autre plugin.
- **Une forme par sorte de réglage** : case à cocher (libellé positif), liste déroulante (première option = défaut,
  libellé visible), curseur pour une part ou une force (valeur affichée), champ numérique avec unité pour un nombre,
  champ à jetons trié pour plusieurs valeurs. Même vocabulaire partout ; « section » pour ce qui se règle, « rangée »
  pour ce que l'accueil affiche.
- **Sans effet** : grisé et désactivé avec la raison (masqué seulement quand il n'a aucun sens dans la forme choisie et
  réapparaît juste sous ce choix). **Expérimental** : pastille et raison (liste `EXPERIMENTAL`), masqué hors « Mode
  expérimental » (case de la boîte Diagnostic, réglage du navigateur). Valeur toujours gardée.
- Aide au survol : l'effet concret d'abord, puis défaut, bornes, ce qui le rend sans effet. Renvois par onglet et titre
  exact ; un réglage renommé ou déplacé : chercher son ancien nom partout (aides, raisons, page des utilisateurs, wiki).
- Trois niveaux (basique, avancé, expert) ; un réglage caché garde sa valeur. Enregistrer sans rien changer ne change
  aucune valeur ; un champ n'est jamais réécrit pendant la frappe ; une traduction n'est jamais figée dans une donnée.
- Accessibilité : nom accessible, contraste AA, tout au clavier. Pas de chevauchement (vérifié sur captures, écran
  courant et téléphone). Avant une refonte d'interface : présenter le plan au mainteneur et attendre son accord.
- Un réglage retiré est migré (`Plugin.Migrate`) puis supprimé ; une mise à jour ne perd jamais un réglage (ancienne
  propriété nullable lue une fois, test sur un vrai XML de l'ancienne version) ; un nouveau réglage a pour défaut le
  comportement d'avant, sauf décision du mainteneur (alors : nouvelle installation seulement, `fresh`).
- Détail de la page, de la charte et des cartes de section : `docs/notes-dev.md`.

## Tests

- **Tout nouveau comportement a son test** (moteur : xUnit ; page et script : jsdom), y compris sans Seerr, sans HSS et
  en anglais ; chaque réglage a un test qui montre son effet, activé contre coupé. Tests sans `[Theory]`.
- **Un défaut trouvé a son test de régression**, qui échoue sans la correction ; puis chercher le même schéma ailleurs.
- **Un changement ou un retrait met à jour, dans le même commit, tous les tests qui le touchent** (xUnit, jsdom,
  intégration, outils, workflows : chercher chaque identifiant, classe, route, texte ou réglage) ; un test devenu
  inutile (comportement disparu, ne peut plus échouer) est réécrit ou retiré.
- **Un test du navigateur fait ce que fait un utilisateur** : quitter la page et y revenir, défiler chaque rangée
  jusqu'au bout, tout atteindre au clavier, ne rien promettre au clic sans effet, la même page sur un téléphone
  (`browser.journey`, `browser.phone`). Charger et compter ne suffit pas.
- **Chaque nombre du rapport a sa borne** : hors borne, c'est un problème qui fait échouer le run. **Contrat avec
  jellyfin-web** : un élément qui porte les classes d'un composant de Jellyfin supporte ce que jellyfin-web appelle dessus.
- Un test imite l'usage réel (frappe caractère par caractère, vraie durée d'une lecture, vraie mise à jour : installer,
  utiliser, remplacer, redémarrer), sinon il passe à côté du défaut. Captures, tests et exemples n'utilisent que les
  comptes fictifs du test d'intégration, jamais une donnée réelle, même reçue du mainteneur.
- Une erreur relevée est toujours jugée (erreurs connues attribuées une à une, jamais un compteur qui monte en vert) ; un
  test qui ne peut pas prouver ce qu'il annonce le dit dans le rapport. Vérifier une structure, pas un mot dans un texte.
- Chaque rapport d'intégration se lit en entier (pertinence de chaque rangée, nombres face à leurs bornes, captures).

## Travail propre

- **Taille bornée** (`tools/health.py`, CI) : un fichier de code au plus 600 lignes, une fonction au plus 80 ; les
  dépassements d'aujourd'hui sont listés (`.github/health.json`) et ne peuvent que rétrécir. Découper avant d'ajouter.
- **Factoriser** ce qui change ensemble (code, CSS, Python, tests, workflows), sans abstraction gratuite ; une valeur
  répétée a un seul nom ; retirer le code mort. Vérifié par jscpd (on factorise, on ne relève jamais le seuil ; seule
  exception nommée : `Legacy140.cs`).
- **Une seule source de vérité** (sections, titres, réglages d'une rangée, fenêtre Jellyfin `compat.json`) ; aucun
  `switch` par identifiant de section préréglée dans le calcul ; avant d'écrire un utilitaire, chercher s'il existe.
- **API Jellyfin** : seulement des appels déjà utilisés ou vérifiés dans les sources de la plus ancienne version prise en
  charge ; réflexion sur un autre plugin vérifiée dans ses sources et protégée (`try`/`catch` ciblé).
- **Avant de livrer** : tests du moteur, jsdom, jscpd, `golden.py` et parité si le calcul change, cohérence des versions,
  traductions, wiki fr/en si un comportement, un défaut ou un réglage change, ce fichier et `docs/notes-dev.md` s'ils
  ne correspondent plus ; intégration verte et rapport lu. Ne jamais annoncer fait, publié ou testé sans l'avoir vérifié.

## Versions de Jellyfin

- À chaque session, avant le reste : dernière version de Jellyfin (releases, NuGet, Docker) et de chaque projet suivi,
  leurs notes de version ; mise à jour de compatibilité si nécessaire.
- Fenêtre : les 3 dernières mineures, écrite une seule fois dans `compat.json` ; `tools/compat.py check` (CI) vérifie
  chaque endroit qui la répète, `set A B` les réécrit, `latest` (chaque lundi) échoue quand une mineure plus récente sort.
  Une mineure entre, la plus ancienne sort (`JellyfinVersion` donc `targetAbi` remonte, ses replis et tests partent) ;
  une nouvelle majeure ouvre une nouvelle ligne de versions. Les anciennes entrées du catalogue restent.
- Plugins tiers et Seerr du test d'intégration : versions verrouillées (`tests/integration/versions.json`) sur les PR,
  les dernières le lundi ; un verrou monte par une PR après un lundi vert.
- Tableau des versions suivies et marche à suivre détaillée : `docs/notes-dev.md`.

## Règles générales (erreurs déjà faites)

- Couper ou rendre conditionnelle une étape : chercher qui consommait ses sorties. Changer la source d'une donnée :
  relire ce qui s'y ajoutait implicitement.
- Un cache dit exactement ce qui l'invalide ; jamais de cache sur un objet modifiable sans clé de contenu.
- Rien au démarrage (constructeur, migration) ne lève d'exception sur une donnée enregistrée (`TryParse`, bornes
  cohérentes avec le type).
- Deux conditions liées : n'en tester qu'une et dire laquelle (les tester ensemble cache une branche morte).
- Chaque fichier écrit : un verrou qui englobe préparation, écriture et renommage ; lister tous les appelants. Oublier une
  donnée personnelle s'écrit tout de suite. Une écriture qui échoue prévient (alerte). Avant d'affirmer « protégé »,
  relire le code exact de chaque appel.
- Une valeur qui répète une source de vérité se calcule depuis elle, jamais en dur.

## Pièges de la façon de travailler

- `pkill -f motif` et `pgrep -f motif` voient aussi le shell dont la ligne de commande contient le motif (une boucle
  d'attente ne finit jamais, un nettoyage se tue lui-même) : viser un PID.
- Le contrôle des permissions refuse certaines actions sur GitHub (suppression de références, secrets) : ne pas le
  contourner, donner la commande au mainteneur.
- Releases immuables : un tag publié ne bouge plus, l'historique qu'il contient non plus.
- Une suite de tests en cours lit les fichiers de la copie de travail : ne pas y changer de branche avant sa fin.
