# Reco+ — notes de travail

Plugin Jellyfin 12.2 à 12.4 (.NET 10 ; compilé contre 12.2, la CI compile aussi contre les derniers paquets 12.x) : recommandations personnelles précalculées qui remplacent celles de Jellyfin, rangées
Home Screen Sections (HSS), mode étendu (titres hors bibliothèque via Seerr), calibrage sur l'historique. Mainteneur :
crocodile13. **Dépôt public** : tout ce qui sort est public (fichiers, commits et leurs adresses, PR, wiki, releases,
artifacts, journaux de CI) : aucune information personnelle ou privée (nom réel, e-mail, adresse, nom de machine, chemin
personnel), aucune donnée réelle de visionnage, aucun secret ; le mainteneur s'y nomme crocodile13 ou « le mainteneur ».
Vérifié par la CI (`tools/privacy.py`, testé par `tools/test_privacy.py`) : mots privés du secret `PRIVACY_WORDS`, motifs
de clés, jetons, adresses e-mail et chemins personnels, adresses masquées des commits.

## Organisation

- `src/RecoPlus.Engine/` : moteur pur, sans dépendance Jellyfin, testable seul.
  - `Model.cs` : `Title`, `Interaction` (ce qu'un compte a fait d'un titre, avec ses dates), `Dataset`, `Exposure`.
  - `Core.cs` : signal d'une interaction (`Signal` : vu, abandon, favori, revu, note, masqué, demande), vecteurs de
    contenu (TF-IDF / BM25, `SparseVector`), « vus ensemble » (`ItemCooc`).
  - `Recommender.cs` : `Context` (signaux de tous les comptes à un instant), `Compute` (ingrédients : goût d'ensemble,
    titre aimé le plus proche, vus ensemble, écart aux abandons, goût du moment, heure de la journée, nouveauté,
    popularité, note, sortie, avis du foyer), `Score` (goût + bonus réservés aux N premiers par goût : le garde-fou),
    `ScoreAll` (titres demandés ou en liste de suivi notés sans leur propre signal puis écartés selon `IntentFactor`),
    `Rank` (diversité MMR / personnalisée / calibrée, règle de saga).
  - `Pins.cs` : titres en tête (nouveautés de ce que le compte suit : nouveaux épisodes, volet suivant d'une saga ;
    jamais un titre demandé ; filtres des listes appliqués).
  - `Sections.cs` : sections d'accueil (`HomeSection` : toutes les rangées, préréglées ou ajoutées, ont les mêmes réglages
    possibles — source classement / nouveautés / liste du moment et ses réglages propres (épinglés, liste, période, titres
    lus, sorties depuis, arrivées depuis, haut du classement, composition du haut de liste `Top*` d'une section du
    classement…), sortes, filtres de contenu (chaque filtre de liste — genres, étiquettes et mots-clés, personnes, studios,
    pays, langues, bibliothèques — a « inclure (au moins un) » et « exclure », `Exclude…`), seuils TMDb des titres hors
    bibliothèque (votes films et séries visibles, note fiable, popularité, goût minimal), ordre (part des goûts,
    renouvellement), ancrage sur un titre aimé (part de la ressemblance), contenu et mélange, titre, taille, minimum,
    reprises ; `Sanitized`, `Accepts`, `PassesTmdb`, `ComposesTop` / `Top(rowSize)` / `SameTop`, `Preset` / `Presets` = les sections par défaut, identifiants
    historiques), `SectionSpec` (prête pour la répartition), `SectionOrder.Effective` (ordre de priorité d'avant 1.5.0,
    lu une fois pour la migration).
  - `HomeRows.cs` : répartition sans doublon (`Allocate` : les sections dans l'ordre de priorité, une seule mécanique :
    `DoPins` (classement avec épinglés : la liste présentée telle quelle), `DoPlain` (source, filtres, ordre, règle de
    saga ; une section du classement sans filtre continue celles à épinglés sans reprendre leurs titres), `DoAnchored`
    (titres aimés pris dans l'ordre de priorité, curseur partagé, une saga au plus) ; minimum de titres, reprises par
    section ; rappel `fit` ; diversité dans chaque section, `RowOptions.Diversify` : réglage commun
    `EngineSettings.SectionDiversity`, force `HomeSection.DiversityPercent`, sur les titres libres d'une section rangée par le
    goût, ni ancrée ni liste du moment ni à sa propre composition ; coupée par défaut : banc du 6 décembre 2026, écarts
    petits et dans les deux sens, `SIM_SECTION_DIVERSITY` sur une branche `sim-*`), placement des titres hors bibliothèque (`PlaceRow`, `FitRow`, `FreePlaces`, `CapPlaces`,
    `ForcePlaces`), `RowSource`, `MixOptions.Of`. `PresetIds` : sections par défaut ; `SectionOf` : section d'une rangée
    (« ParceQue2Films » → « ParceQue2 », « Films » → « Suite »).
  - `Regions.cs` : pays d'un compte (dates des nouvelles sorties, préférence de départ de l'origine des titres) : notation
    « » automatique, « * » international, « FR » ou « FR,BE,CH » liste (`ParseSpec`, `NormalizeSpec`, au plus 12 pays
    connus) ; `RegionGuess` (`Spec`, `Country`). Indices pondérés : fuseau du navigateur 3, langue du navigateur avec
    région 2 (seule 1), langue de l'interface Jellyfin 2 / 1, sous-titres 1, audio 0,5 (on regarde en VO), langue du
    serveur 0,5 ; les indices de langue d'un pays plafonnés ensemble à 2,5 (`RegionWeights`, réglables au niveau expert :
    boîte « Détection du pays des comptes » de l'onglet Général, contrôles « facteur » ; 0 = indice ignoré). Choix du compte ou de l'administrateur
    d'abord ; repli : `RegionFallback`, sinon pays des métadonnées du serveur, sinon US. `zones.txt` (fuseaux IANA → pays,
    tiré de tzdata, alias compris). Pas d'adresse IP (service extérieur ou base à tenir, faux derrière un VPN).
    `HomeOrigins` : langues (cultures .NET) et noms du pays (y compris ceux de TMDb, `TmdbNames`). `Releases.cs` : sorti
    récemment dans un pays (types TMDb 2, 3, 4, 6 ; sans date locale, la date principale ; international : date
    principale ; liste : la plus tôt des pays), `EnoughVotes` (seuil de votes qui monte sur 30 jours : relevé TMDb, un
    film de moins d'un mois a 9 votes en médiane ; une série n'en demande que le quart : `SeriesVoteShare` 0,25, TMDb
    compte environ quatre fois moins de votes pour les séries), `ConfidentRating` (note bayésienne, 10 votes à 6,8). Les
    votes minimum ne sont plus envoyés à TMDb : filtrés après lecture. Seuils par défaut tirés des relevés (1.2.1, puis
    décembre 2026 pour 1.5.1) : tendances popularité 25 et note 6 sans minimum de votes (les votes écartaient les sorties de
    1 à 3 mois et laissaient passer celles de la veille : 6 titres du box-office sur 11 contre 9, et du bruit), plus
    populaires de tous les temps 1 000 et 6,5, nouvelles sorties 100 et 6,5 (et popularité 10) ; à venir : ni votes ni note,
    popularité 5. Un titre pas encore sorti n'entre que dans une section « À venir » (`PassesTmdb`). Anciens défauts migrés
    (`ListThresholdsVersion`, `MigrateListThresholds`). 1.7.0, d'après les listes du 6 décembre 2026 confrontées aux vrais
    classements (box-office, tops 10 des plateformes, IMDb) : note minimale abaissée d'au plus 0,5 pour un titre de moins de
    30 jours (`MinRatingFor`, `RatingGrace`, comme `EnoughVotes`) ; Tendances : une série dont la saison en cours a commencé
    il y a plus de 60 jours recule, place comptée double, sans être retirée (`SeriesSeasonDays`, `SeasonFresh`, `Demote` ;
    fiche Seerr format 4 : `SeasonStart`) ; Populaires : 80 titres par sorte et une lecture « animation et familial » ;
    Nouvelles sorties : une lecture dans la langue des pays des comptes (`LocalLanguages`, `original` de
    `SeerrClient.ListAsync`) ; lectures en plus fusionnées par `Exploration.Merge` (un titre de chacune pour deux de la
    liste générale). Seerr ne prend pas de pays pour la découverte (`region` = réglage du compte Seerr ou du serveur).
    Correction de l'époque (`Eras.cs`, réglage `EraCorrection` des listes « de tous les temps », 50 % pour Populaires et
    Meilleurs) : les votes TMDb viennent surtout d'après 2008 ; référence de chaque tranche de dates (médiane des votes de
    ses 20 plus votés, une page de découverte par tranche, en cache), interpolée en logarithme selon l'année ; votes
    divisés par (référence / plus haute) ^ force. Populaires : liste générale plus 40 par tranche, par votes corrigés ;
    Meilleurs : une lecture par tranche, minimum de votes abaissé du facteur, puis par note. Ne pas confondre avec la
    décennie dans les goûts (`FeatDecade`, ressemblance entre titres).
  - `Origin.cs` : origine du titre (« l:fr » langue originale, « c:france » pays de production) ; familiarité du compte
    = ses titres aimés de cette origine + `OriginPrior` titres fictifs pour chaque origine de son pays (`Dataset.HomeOrigins`,
    aucune en international) ; ingrédient du goût `WOrigin` = écart à la moyenne des candidats. **Choix du mainteneur :
    actif par défaut avec un poids prudent**, exception à la règle « sans gain prouvé, coupé ». Banc hors ligne
    (`offline.run(w=…, home=…)`, comptes tous français) : 0,3 avec 5 titres fictifs fait baisser la part des goûts
    (0,63 → 0,58) et hit@10 ; d'où 0,1 et 2 (`OriginPrior`) : part des goûts inchangée, compte francophile bien
    mieux servi. À revoir sur de vrais historiques.
  - `ListRank.cs` : rang de liste (`ListRanking.Blend`, réglage de chaque section de liste ; défaut `Tmdb`, l'ordre de
    TMDb filtré par les seuils, en attendant la mesure sur un second relevé) : rangs centiles du public (popularité) et de la
    qualité (note fiable) dans la liste lue, mêlés selon `QualityShare`, la meilleure part gardée (`KeepShare`) ; à venir :
    toujours la popularité. Idée du mainteneur (« les x meilleurs mêlés aux x plus regardés plutôt que des seuils »).
  - `Trending.cs` : listes TMDb du moment (intensité 1/√(1 + place), ordre tendance × goût), `KindFilter` (films,
    séries, les deux, séparées), `SplitLayout` (accueil HSS d'un compte quand une rangée est séparée ou réunie).
  - `ListPolicy.cs` (`ListOptions` : filtres communs à tout — genres et étiquettes exclus partout, note et année
    minimales, lus aussi par « Plus comme ceci » et les épinglés — et `Shape`, composition du haut de liste reçue d'une
    section ; la composition d'avant 1.5.0 n'y est plus écrite), `Exploration.cs` (mode étendu :
    sources, bruit du jour, note fiable ; `Top` compte les pistes par œuvre, une saga = une œuvre ; `SharesGenre` filtre
    les filmographies ; `IsThemeKeyword` écarte les mots-clés de fabrication, `IsReEdit` les remontages), `SimilarityIndex.cs` (produits scalaires précalculés), `Cpu.cs` (fils).
  - `HomeActivity.cs` : mesure de l'activité de l'accueil (coupée par défaut) : événements (vu, ouvert, demandé ; rangée,
    place, empreinte des réglages de la section), `Summarize` (par section, tranche de places et jeu de réglages ; lectures
    recoupées : ouvert puis commencé ou fini dans N jours, un titre crédité une fois).
  - `Calibrator.cs` / `ChoiceModel.cs` / `NeuralNet.cs` : calibrage (voir plus bas). `Settings.cs` : `EngineSettings`
    (+ `Sanitized()`, bornes de chaque réglage).
  - `Texts.cs` + `english.json`, `german.json`, `spanish.json` : textes de l'interface (voir Conventions).
- `src/Jellyfin.Plugin.RecoPlus/` : intégration.
  - `Service/RecoService.cs` : calcul complet ou d'un compte (`ComputeCore`), données (`Assemble`), jeu de calibrage,
    aperçu. `RecoWorker.cs` : quand recalculer (activité du compte regroupée, écart minimal, au démarrage).
    `CalibrationService.cs` : tâche de calibrage. `RecoModels.cs` : `UserRecs` (listes, rangées, compositions).
    `RecoService.RegionOf` (pays d'un compte) et `ExtendedFor` (mode étendu coupé par le compte) : à utiliser partout à la
    place de `cfg.ExtendedEnabled` pour ce qui vaut pour un compte.
  - `Integration/` : HSS par réflexion (aucune dépendance de compilation), injection du script dans `index.html`,
    décorateur de « Plus comme ceci » (volet suivant : `Sagas.Next` sur les sagas du dernier calcul,
    `RecoService.SagaCollections`), filtre des suggestions, garde de compatibilité (coupe une partie qui ne colle
    plus à Jellyfin et prévient), notifications (webhook).
  - `Seerr/` : client et service (relevé des demandes et listes de suivi, fiches et listes TMDb en cache, rythme
    borné, disjoncteur après échecs répétés).
  - `Data/` : lecture de l'historique (Jellyfin, Playback Reporting, Jellyfin Enhanced), premiers lancements, titres
    montrés, secrets, journal (`LogTail`), export du jeu de calibrage (`CalibrationExport`).
  - `Api/RecoController.cs` : `RecoPlus/…` ; tout ce qui touche à la configuration exige les droits d'administration.
    Côté utilisateur (session seulement, identité du jeton) : `Extended` (dont `activity` : sortes notées pour ce compte),
    `Impressions` (titres montrés et, si la mesure est active, `Events` de l'activité, datés par le serveur), `Request`,
    `Client` (fuseau et langues du navigateur), `Me` (lire / écrire ses réglages, seulement ceux que l'administrateur
    ouvre ; refus d'être mesuré), `UserPage`. Administration : `Activity/Export` (pseudonymisé, réglages par empreinte),
    `Activity/Erase` (comptes choisis ou tous ; activité, titres montrés, registre des propositions ; tout de suite).
  - Mesure de l'activité (`Data/ActivityStore.cs`, `activite.json`, base `PerUserFile`) : coupée par défaut, déconseillée
    sur un petit foyer ; sortes notées, détail par compte ou totaux seulement (`*`), durée et nombre bornés, comptes et
    sections suivis, refus par l'utilisateur (`UserCanSetActivity`) ; réglages de chaque section gardés une fois par
    empreinte (clé réservée `~settings`, jamais oubliée par `Retain`). Résumé au calcul complet (`EngineStatus.Activity`),
    tableau dans l'onglet État. Plan suivant (mémoire « home activity tracking ») : expériences sur les réglages.
  - Plugins manquants (`Integration/Dependencies.cs`) : Home Screen Sections absent, File Transformation absent alors que
    HSS ou Plugin Pages en a besoin, Plugin Pages absent alors que la page des utilisateurs est active ; dits en grand en
    tête de la page de configuration, sur chaque onglet (`dependencies` de `RecoPlus/Status`, demande du mainteneur), avec le
    dépôt où trouver le plugin ; celui de HSS cite la rangée à part, moins complète.
  - Page de chaque utilisateur : `Integration/PluginPagesIntegration.cs` (déclarée à Plugin Pages par réflexion,
    `PluginInterface.RegisterPage(JObject)`, `IsEnabled(string)` appelé à chaque menu), `Web/userPage.html` (fragment HTML
    que Plugin Pages charge avec la session et insère : scripts exécutés, rien d'inséré comme HTML), `Data/UserPrefsStore.cs`
    (`preferences.json` : pays choisi, mode étendu coupé, fuseau et langues signalés ; valeurs revérifiées à la lecture).
    Un réglage ouvert aux utilisateurs = un interrupteur `UserCanSet…` côté administrateur, coupé = le serveur décide.
  - `I18n.cs` : réglage de langue (`UiLanguage` : celle de Jellyfin, français, anglais), langue et pays des
    métadonnées du serveur (valeurs par défaut de la langue TMDb et du pays des classifications).
  - Entrée « Reco+ » du menu du tableau de bord (`EnableInMainMenu`) : icône Material « style » de Jellyfin, telle
    quelle, comme dans le menu des utilisateurs (choix du mainteneur : ni le logo en couleur, qui détonnait, ni un logo
    monochrome tiré de l'original, qui n'est pas fait pour ça).
  - `Web/ui.js` (servi par `RecoPlus/ui.js`, sans authentification comme `client.js` : du code sans donnée) : ce que
    partagent la page de configuration et la page des utilisateurs — la palette `--rp-*` et le champ à jetons avec sa
    feuille de style ; chaque page le charge avant de se construire (les tests jsdom l'évaluent d'abord).
  - `Web/configPage.html` (page de configuration) et `Web/client.js` (script de l'accueil : titres des rangées
    « Parce que … », titres montrés, titres hors bibliothèque ; sur la fiche d'un titre ouvert depuis une rangée Reco+,
    la raison de la proposition, `Reasons.For` côté moteur). Choix du mainteneur : la raison est discrète, sur la fiche
    seulement, jamais sur les cartes de l'accueil ; aucune raison plutôt qu'une raison vague ou fausse.
- Fichiers dans le dossier de données du plugin : `recommandations.json`, `premiers-lancements.json`, `secrets.json`
  (mode 600), titres montrés, activité de l'accueil (`activite.json`, seulement si mesurée) ; cache Seerr : `fiches.json`, `listes.json`. Tous écrits par fichier temporaire + renommage (`JsonFile.Write`, sauf `secrets.json` créé en 600) et relus bornés en taille (`JsonFile.Read`).
- `assets/` : `logo.svg` (en tête des README) et `logo.png` (même logo en 512 × 512, pour les sites qui refusent le
  SVG : forums, listes de plugins) ; `thumb.svg` est la source de `thumb.png` (image du plugin dans le catalogue et la
  liste des plugins installés) ; `social.svg` est la source de `social.png` (aperçu social du dépôt, 1280 × 640 :
  `thumb.svg` centré sur un fond élargi, rendu avec la police Inter ; déposé à la main dans Settings → Social preview,
  GitHub n'a pas d'API) ; `screenshots/` est refait par le bot (voir Livraison).
- `tests/integration/offline.py` : banc hors ligne (moteur de référence sur la bibliothèque figée du banc et ses
  comptes), à lancer à la main pour mesurer vite une idée ; `run(extra=…)` ajoute des caractéristiques de contenu.
- `README.md` / `README.fr.md` : README classique (présentation, installation, prise en main) ; le détail (moteur,
  mesures, réglages, calibrage) est dans le **wiki** GitHub (dépôt `jellyfin-plugin-recoplus.wiki.git`, pages anglaises et
  pages « …-fr ») ; `docs/how-it-works*.md` n'y renvoient plus que. Un changement de comportement, de valeur par défaut
  ou de réglage met à jour les pages du wiki concernées (les deux langues) dans la même session.
- `tests/RecoPlus.Tests/` (xUnit), `tests/client/*.test.mjs` (jsdom), `prototype/` (moteur Python de référence,
  `golden.py` régénère le jeu synthétique de `golden.json`), `tools/reco-export/` (export lecture seule, pseudonymisé).
- `tests/integration/` + `integration.yml` : vrai Jellyfin (Docker, 12.2 et 12.4) ; matrice calculée par le job `gate` depuis
  `compat.json` (aucune version écrite dans le workflow) : chaque variante sur la plus ancienne et la plus récente version,
  la version du milieu en `full`. Variantes : `reco` (seul), `hss` (+ File Transformation, Plugin Pages), `full` (+ Jellyfin
  Enhanced, Playback Reporting, barre d'IAmParadox27 pour le ticket #50), `eco` (Jellyfin Enhanced, Playback Reporting, vrai
  Media Bar Enhanced de CodeDevMLH avec ses recommandations personnelles, vrai Seerr), `seerr` (Seerr sans HSS : cartes Reco+ de
  l'accueil Jellyfin), `je` (Jellyfin Enhanced sans HSS), `bench` (banc réaliste, pas sur les PR). Bibliothèque de vrais
  titres (fichiers factices, métadonnées figées `nfo/`), comptes simulés (`catalog.py`), tous les points d'accroche
  vérifiés, rapport de pertinence par compte (résumé du job, artifact) à lire en entier à chaque run. `sim.py` vérifie
  aussi : chaque forme de section personnalisée, l'ordre de priorité, les usages, un redémarrage de Jellyfin, « Pour toi »
  coupée, rangée séparée puis réunie, valeurs absurdes, la page de configuration dans Chromium (onglets sans erreur,
  enregistrer sans rien toucher ne change rien, section créée / dupliquée / supprimée, allemand et espagnol), les droits
  (routes d'administration, sans session, clé de Seerr nulle part en clair), webhooks et alertes (récepteur `hook.py`,
  redirection jamais suivie, calcul en échec provoqué), recalcul sur l'activité, « Plus comme ceci », Playback Reporting,
  plugin coupé / compte ignoré / compte supprimé, Seerr arrêté puis relancé, calibrage et reco-export (`full` récente et
  banc), titres montrés et bouton « Demander » dans le navigateur, parcours d'un utilisateur sur l'accueil (chaque rangée Reco+
  jusqu'au bout et à sa taille, clavier, clics, accueil quitté puis retrouvé, téléphone), avertissements de plugins
  manquants, rangée à part sans HSS coupée par défaut, durée et mémoire du calcul (plafond sur le banc). Job
  `upgrade` (`upgrade.py`) : la dernière version publiée de chaque série 1.x réglée et utilisée, remplacée par celle-ci
  (réglages, tableau HSS et choix propre gardés, cache de l'ancienne servi ; accueil identique depuis la version publiée
  juste avant), puis retour à l'ancienne. Job `catalog` (`store.py`, après chaque publication, le lundi, à la main) :
  installation depuis `manifest.json` puis mise à jour par la tâche « Update Plugins ». Sur les PR qui touchent `src/`,
  chaque lundi, à la main ; aucun secret (mots de passe aléatoires, jetons et clés masqués).
- CI (`.github/workflows/ci.yml`) : cohérence des versions, `golden.py`, `build.sh`, compilation contre les derniers paquets
  Jellyfin 12, code répété (jscpd), tests jsdom (Node 24), tests de reco-export (un `ResourceWarning` est une erreur). Publication
  (`release.yml`) : seulement après une CI réussie sur un push vers `main` (`workflow_run`), pour le commit où `main` est
  encore, si la version de `manifest.json` n'a pas encore de release ; un commit du bot remplit ensuite `sourceUrl`,
  `checksum`, `timestamp` (il ne relance pas la CI). Un commit sans nouvelle version ne publie rien.

## Commandes

```
./build.sh                                                     # tests, compilation, paquet (SDK .NET 10)
dotnet test tests/RecoPlus.Tests -c Release
cd tests/client && npm install --no-save jsdom@24.1.3 && node client.test.mjs && node configpage.test.mjs && node userpage.test.mjs
TEST_ONLY='^pays' node configpage.test.mjs                         # seulement les tests dont le nom correspond
npx --yes jscpd@4.0.5 --config .jscpd.json                     # code répété (la CI échoue s'il y en a)
cd prototype && python golden.py ../tests/RecoPlus.Tests/golden.json
cd tools/reco-export && python test_reco_export.py
```

Sans accès NuGet : le moteur et les tests se compilent avec un projet local qui référence `RecoPlus.Engine.csproj`,
inclut les fichiers de `tests/RecoPlus.Tests/` et les fichiers du plugin sans dépendance Jellyfin, avec un petit
substitut de xUnit (`[Fact]`, `Assert`) ; un mode « jeu de données » y lance le calibrage sur un export. Le code du
plugin se vérifie par compilation Roslyn partielle : comparer les diagnostics avant et après le changement (les types
Jellyfin manquants produisent des erreurs en cascade ; seules les nouvelles comptent). La vraie compilation est celle
de la CI.

## Livraison

- Tout passe par `main` (pas de branche de développement) : une branche de travail partant de `origin/main` à jour, PR,
  CI et test d'intégration verts (boucle `gh pr checks` sans `watch` ; échec : `gh run view --log-failed`), rapport
  relu, merge `--rebase`. Une correction après push = un commit de plus sur la même branche avant merge.
- **Charte des numéros de version** :
  - format `1.MINEUR.CORRECTIF.0` : quatre nombres, comme l'attend le catalogue de Jellyfin (le dernier reste 0) ;
  - **correctif** (1.4.1) : un défaut corrigé, rien de nouveau de visible ; **mineure** (1.5.0) : une fonction ou un
    changement visible, la mise à jour garde les réglages et l'accueil ; **majeure** (2.0.0) : seulement une vraie
    rupture — nouvelle version majeure de l'interface des plugins de Jellyfin, ou réglage / comportement abandonné sans
    reprise possible. Une grosse refonte qui ne casse rien reste une mineure (1.5.0, choix du mainteneur) ;
  - **une version publiée = un ensemble cohérent**, pas un changement : les changements intermédiaires se mergent
    **sans** toucher `manifest.json` (rien n'est publié) ; la version se monte une fois l'ensemble fini et mesuré. Un
    correctif qui gêne des utilisateurs sort tout de suite ;
  - historique : 1.0.1 à 1.0.55 = phase de développement (alpha), une version par changement ; versions groupées depuis
    1.1.0. Le catalogue (`manifest.json`) ne liste que la série groupée (depuis 1.5.0) ; les 1.0.x restent dans les
    releases GitHub (le test de montée de version les y télécharge) ;
  - pas de préversion publique : les essais passent par les branches `sim-*` et les PR ;
  - texte du catalogue (`meta.json`, en anglais, Markdown : Jellyfin le rend avec `MarkdownBox` dès 12.2) : une ligne
    « 1.MINEUR.CORRECTIF (Jellyfin A to B): » et le résumé, puis 3 à 6 points courts, puis « Settings are kept » et le
    lien des notes complètes ; environ 80 mots (l'administrateur le lit avant de mettre à jour).
- Monter une version : `Version`, `AssemblyVersion`, `FileVersion` du csproj, `meta.json` (version, texte du catalogue)
  et, dans `CHANGELOG.md`, la section « Unreleased » renommée `## [1.x.y] - AAAA-MM-JJ` (une phrase « Jellyfin A to B.
  résumé » en tête) avec sa référence de comparaison en bas, et une section « Unreleased » vide au-dessus.
  **`manifest.json` ne se touche pas** : la publication y ajoute l'entrée (texte du catalogue et `targetAbi` de
  `meta.json`, adresse, somme, date) une fois le zip publié. Avant 1.3.0, la PR de version ajoutait l'entrée vide : la
  version apparaissait dans le catalogue de Jellyfin quelques minutes avant de pouvoir s'installer. La CI vérifie le
  format, l'ordre décroissant du catalogue, qu'il ne contient que des versions publiées et rien de plus récent que
  `meta.json`, et la section datée de la version dans `CHANGELOG.md` (`tools/changelog.py check`).
- Publication automatique (`release.yml`) : release « Reco+ 1.x.y » ; notes composées par `tools/changelog.py notes` :
  badge de la fenêtre Jellyfin (`compat.json`), section de la version dans `CHANGELOG.md`, lien de comparaison.
- **Charte des notes de version** : `CHANGELOG.md` au format [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) —
  « Unreleased » en tête, rempli à partir des lignes `Changelog:` des PR mergées (`tools/changelog.py collect`, relu ;
  une seule source, pas de conflit entre PR parallèles), versions datées, rubriques Added / Changed /
  Fixed / Security et Upgrading (réglages gardés, retour en arrière), références de comparaison en bas ; la release GitHub
  reprend la section de sa version ; le catalogue a son texte court (ci-dessus). Écrit pour un administrateur : ce qu'il
  voit, pas comment c'est fait. Ton neutre et professionnel, sans émojis ni effets. Les versions publiées gardent leur
  texte du catalogue (`manifest.json` intouchable) ; leurs notes GitHub et le CHANGELOG ont été mis à ce format le
  2026-12-07.
- **Charte des badges** (shields.io, style par défaut ; texte alternatif anglais qui dit le fait en entier ; aucun badge
  de suivi ou de service tiers qui collecte) : un badge = un fait utile d'un coup d'œil, que rien d'autre au même endroit
  ne dit déjà (ni le titre, ni un libellé de GitHub comme « Latest » ou « Pre-release ») ; jamais une décoration, trois au
  plus par endroit, le texte qui suit donne le détail. En tête du README (release, CI, Jellyfin, licence) ; en tête des
  notes d'une release : la fenêtre Jellyfin (généré par `release.yml` ; le titre reste court, « Reco+ 1.x.y », sans la
  répéter), et un statut qui la distingue des autres (version de développement, première version groupée) ; pas de badge
  « au catalogue », vrai de toutes les versions groupées. Ni commits, ni PR, ni wiki. Couleurs à sens fixe, les mêmes que l'interface : bleu
  Jellyfin `00a4dc` = compatibilité ; bleu = information neutre (licence) ; vert = état bon ou étape (CI,
  `release: first grouped`) ; orange = à prendre avec précaution (`build: development (alpha)`, même sens que la pastille
  « expérimental » de la page) ; gris = absence sans jugement (`catalogue: not listed`).
- **Versions de développement** : les 1.0.x (phase alpha, une version par changement) sont marquées « Pre-release » sur
  GitHub, titre « (development build) », badges orange et gris et une phrase qui renvoie à la dernière version ; 1.1.0
  porte le badge vert « first grouped release » (la borne). Rien de nouveau dans cette catégorie : pas de préversion
  publique (voir la charte des numéros de version).
- Une version publiée ne se modifie pas : une correction est une nouvelle version.
- PR des contributeurs extérieurs : la CI et le test d'intégration les vérifient, **seul le mainteneur** les valide et les
  merge (jamais moi, sauf demande explicite). Mes PR et celles du mainteneur : je merge moi-même une fois tout vert. PR de
  Dependabot : je les vérifie (CI verte, nombre de tests inchangé dans le journal, intégration verte si `src/` change ;
  une dépendance fournie par Jellyfin à l'exécution ne dépasse jamais la version qu'il embarque), je merge les saines, je
  ferme les autres avec la raison et j'empêche leur retour dans `dependabot.yml` ; je ne les laisse pas attendre.
  Modèles : `.github/ISSUE_TEMPLATE/` (formulaires bug et idée), `.github/pull_request_template.md` (checklist),
  `CONTRIBUTING.md` ; à tenir à jour avec ces règles.
- Captures du README et du wiki (`assets/screenshots/`) : refaites par `integration.yml` après chaque publication (job
  `gate` : seulement si `assets/screenshots/VERSION` n'est pas la dernière release), commit direct du bot sur `main`.
  À la main : pousser une branche `sim-*` (`SIM_SHOTS`, artifact `integration-12.4-eco`, dossier `shots/`).
- Commits, titres et descriptions de PR : anglais. Auteur : `crocodile13 <134718087+crocodile13@users.noreply.github.com>`.
- **Nommage des PR et des commits** ([Conventional Commits](https://www.conventionalcommits.org/)) : `type(domaine):
  résumé`, minuscule après les deux-points, 72 caractères au plus. Types : `feat`, `fix`, `perf`, `security`, `refactor`,
  `test`, `ci`, `docs`, `build`, `chore` ; domaines : `engine`, `home`, `config-page`, `user-page`, `seerr`, `hss`,
  `lists`, `calibration`, `i18n`, `integration`, `ci`, `release`, `docs`, `deps`, `repo` (liste de `tools/pr_check.py`,
  CONTRIBUTING et le modèle de PR la répètent : les changer ensemble). Description : se termine par `Changelog: …` (une
  phrase pour l'administrateur, que `collect` range dans « Unreleased ») ou `Changelog: none` ; exigée quand `src/`
  change.
  Vérifié par `.github/workflows/pr.yml` (relancé quand le titre change), qui pose aussi l'étiquette du type ; robots
  exemptés ; contributeur extérieur : avertissement seulement. Les titres d'avant le 2026-12-07 restent tels quels.

## Conventions

- Commentaires et docs XML : français, phrases complètes. Interface : français (langue source), anglais, allemand,
  espagnol.
- Par défaut, tout ce qui sort du plugin est en anglais : journaux du serveur, changelog, catalogue (`manifest.json`,
  `meta.json`), image du plugin, textes de repli du script de l'accueil, noms de fichiers exportés. Seule la langue de
  l'interface suit Jellyfin (réglage « celle de Jellyfin »).
- Traduction (`Texts`, `english.json`, `german.json`, `spanish.json` dans le moteur) : le texte français est la clé,
  chaque fichier sa traduction ; un texte absent en allemand ou en espagnol se rabat sur l'anglais (`Texts.T`, et
  `RecoPlus/I18n` envoie à la page le dictionnaire complété). Un nouveau texte se traduit dans les trois langues (test
  `GermanAndSpanishCoverEveryTextWithTheSamePlaceholders`). Page : virgule décimale et « 50 % » hors anglais (`comma()`),
  guillemets propres à chaque langue (`quote`). Ton : vouvoiement dans la page (Sie, usted), tutoiement dans les
  rangées de l'accueil (du, tú). Langues de `UiLanguage` ajoutées en fin d'énumération (valeurs enregistrées stables).
  - Un texte affiché passe par `Texts.Pack` (message avec paramètres `{0}`, rendu plus tard dans la langue du lecteur ;
    `Texts.Pack("texte")` sans paramètre marque un texte simple), `Texts.T` (rendu tout de suite), `Texts.Translatable`
    (paramètre à traduire lui aussi) ; jamais de `$"…"` ni de concaténation pour un texte affiché.
  - Un état ou une erreur gardé en mémoire reste emballé ; il est rendu à la frontière : `RecoController` (`L`, `Msg`,
    langue = réglage du plugin, sinon `?lang=`, sinon Accept-Language, sinon serveur), notifications et journal
    d'activité (langue du serveur), journaux du serveur (anglais, `Render(…, "en")`).
  - Côté page : `t('…')` / `tf('…', x)` pour chaque texte construit, `translateDom` pour le HTML statique ; chaque appel
    à l'API porte `lang`. Côté accueil : textes fournis par `RecoPlus/Extended` (`texts`).
  - Les tests vérifient que chaque texte (sources C#, page, libellés du moteur) a sa traduction, avec les mêmes
    paramètres. Une donnée (titre, genre TMDb) n'est jamais traduite. Ligne à ignorer : commentaire `i18n:skip`.
  - Pas de « .en. » dans le nom d'une ressource : MSBuild en ferait un assembly satellite (d'où `english.json`).
- `TreatWarningsAsErrors` : un avertissement casse la CI (attention aux `cref` ambigus entre surcharges).
- Dans l'espace de noms `Jellyfin.Plugin.RecoPlus`, `RecoPlus.Engine.X` se résout mal (CS0234) : `using RecoPlus.Engine;`.
  Une méthode ne porte pas le nom d'un type qu'elle renvoie (`BuildCalibrationOptions`, pas `CalibrationOptions`).
- Aucun secret dans le code, la configuration XML ou les journaux : magasin de secrets à part ; un secret enregistré
  n'est envoyé qu'à l'URL enregistrée ; le journal masque ce qui ressemble à un secret ; l'interface n'en montre que
  les 4 derniers caractères.
- Valeurs automatiques : des fonctions continues (√n, log, interpolation…) plutôt que des paliers (« 5 à partir de 10 »).
- Toute nouveauté du moteur est mesurée (calibrage, validation croisée par comptes) avant de fixer sa valeur par
  défaut ; sans gain prouvé, elle reste coupée ou neutre. Ne jamais annoncer « plus pertinent » sans mesure.
- Le moteur reste déterministe (mêmes entrées → mêmes listes) ; `golden.json` vérifie la parité avec le prototype au
  1e-9 : un changement de calcul se fait des deux côtés.
- Calcul parallèle : un `Context` par fil (`ctx.Fork()`, seule la tranche horaire est propre au fil) ; rien de
  modifiable partagé entre comptes ; les appels Jellyfin et HSS se font avant la boucle parallèle.
- Mémoire bornée partout (index, caches) : un serveur Jellyfin modeste ne doit pas tomber à cause d'un calcul.
- Ce qui vient de l'extérieur (Seerr, TMDb, autres plugins) passe par des garde-fous : délais, disjoncteur, données
  validées (chemins d'images TMDb, identifiants), jamais de HTML inséré tel quel côté client (`textContent`).

## Calcul

- `ComputeCore` : bibliothèque, historiques (tous les comptes non ignorés), relevé Seerr, `Assemble` (titres, votes
  TMDb du cache, demandes et listes de suivi, avis et masquages de Jellyfin Enhanced), exploration Seerr (comptes
  actifs ; budget de 8 min par calcul complet, `ExplorationBudget` : au-delà, les comptes restants gardent leurs titres
  hors bibliothèque et restent dus — réglages poussés à leurs maximums : 33 min mesurées sur le banc), vecteurs, puis chaque compte en parallèle : candidats (ni vus ni déjà connus), tranches horaires si
  l'heure de la journée est active, rangées, titres hors bibliothèque et composition des rangées.
- Sections d'accueil (1.5.0, demande du mainteneur : les rangées préréglées sont des sections ordinaires) :
  `PluginConfiguration.HomeSections`, dans l'ordre de priorité (= ordre des cartes ; la première prend ses titres
  d'abord). Les sections par défaut (`HomeSection.Presets`) gardent les identifiants d'avant (`PourToi`, `Tendances`,
  `Populaires`, `Sorties`, `AVenir`, `Nouveautes`, `ParceQue1`-`3`, `Suite` dont les moitiés restent `Films` et
  `Series`) : le tableau de HSS et le choix de chaque compte ne bougent pas. Section par défaut nouvelle (1.7.0 :
  `Meilleurs`, « Les mieux notés de tous les temps », découverte triée par note avec le minimum de votes de la section
  envoyé à TMDb) : `AddNewPresets` (`PresetsVersion`) l'ajoute une fois, active sur une nouvelle installation (aucune
  configuration enregistrée : `Plugin.Migrate` le regarde avant de la lire), coupée sinon (l'accueil ne change pas) et
  retirée de `SectionsOffered` (allumée, elle entre dans HSS comme une section nouvelle) ; supprimée, elle ne revient pas.
  Les sections converties d'avant 1.5.0 n'en ont jamais (`MigrateSections` ne connaît que `LegacyRows`). Une section ajoutée : « Perso<n> »,
  `NextCustomId` jamais réutilisé. « Parce que tu as aimé … » n'est pas une source : c'est l'ancrage (`Anchored`), possible
  pour toute source (règle simple pour une source autre que le classement : sa réserve filtrée par la ressemblance, ordre
  ressemblance × part + goût × reste ; **à mesurer en phase 3**). Un réglage d'une carte propre aux films ou aux séries
  (`…Movies`, `…Series`) est grisé dans une section d'une seule sorte (`kindOff`). Anciens réglages (rangées, `CustomSections`,
  `SectionOrder`, listes, mélange, reprises, `RequestArrivedWhere`) : `PluginConfiguration.Legacy.cs`, nullables, lus une
  fois par `MigrateSections` (`SectionsVersion` 0 → 1 ; une nouvelle installation passe par le même chemin), jamais réécrits.
  Test : un vrai XML de 1.4.0 (`config-1.4.0.xml`, test d'intégration « upgrade ») et la répartition de 1.4.0 gardée comme
  référence (`Legacy140.cs`) : mêmes rangées sur 300 accueils tirés au hasard. Seule différence voulue : une rangée
  « Parce que » masquée par HSS au-dessus d'une montrée ne prend plus de titre aimé.
- Calcul d'une section : `RowOptionsOf` (sections actives → `SpecOf`), puis par compte `Complete` (liste du moment lue
  pour cette section, filtres, graine du jour) ; une section de liste n'existe que si sa liste a été lue (Seerr).
- Composition du haut de liste (hasard du jour, minimums de films et de séries, haut de liste ; onglet Listes et commune
  avant 1.5.0) : réglage de la source « classement du compte » de chaque section (`TopWindow`, `TopRandomPercent`,
  `TopMinMovies`, `TopMinSeries` ; sans effet pour une section ancrée ou rangée autrement, `ComposesTop`). La liste
  présentée du compte (`UserRecs.Ranked`, lue telle quelle par « Pour toi » et les suggestions) a celle de la première
  section active qu'elle concerne (`PluginConfiguration.MainTop`) ; elle ordonne aussi les nouveautés. Une section du
  classement d'une autre composition a sa propre liste présentée (`SectionSpec.Presented` / `Ordered`, une par
  composition) ; un usage qui lit une telle section la calcule seule (`ReadsRankedList` faux). Migration : les valeurs
  d'avant dans chaque section du classement (haut de liste automatique = la taille de la section), test sur le vrai XML
  de 1.4.0. Onglet Listes dissous (demande du mainteneur : pas de réglages de l'accueil dispersés) : filtres, exclus partout,
  diversité et sagas dans « Réglages communs à toutes les sections ».
  `TmdbListsAsync` lit une liste par section active ou lue par un usage (réglages de lecture identiques : une lecture) ; la
  tendance de la popularité (`Dataset.Trending`) est celle de la première section de tendances, sinon la semaine aux
  réglages par défaut. `ListPools` : une réserve hors bibliothèque par section ; `PlaceExternals` : tout vient de la
  section (filtres, seuils TMDb, mélange, taille, ancrage). Sans section à épinglés montrée, les épinglés passent en tête
  des autres. Raison d'un titre (`Reasons.For`) : selon la source de sa section, ou son titre aimé.
- Une section coupée (`Enabled`) n'est pas déclarée à HSS (`Sections`), sa méthode renvoie vide, elle n'est ni calculée ni
  lue sur TMDb (sauf pour un usage ou la popularité). HSS n'a pas de retrait : déclarée, elle reste jusqu'au redémarrage
  (vide, donc masquée). `SyncSectionRows` : une section nouvelle (ajoutée, dupliquée, recréée) est ajoutée au tableau de
  HSS une fois (`SectionsOffered` ; les sections d'avant 1.5.0 comptent comme proposées) ; supprimée, elle sort du tableau,
  du choix des comptes et des sections proposées (recréée, elle est nouvelle) ; `OfferedRows.Apply(…, alive)` de même
  pour chaque compte. `ReconcileSplits` : toutes les sections.
- Usages (onglet Accueil, « Ce que Reco+ remplit », une carte chacun avec ses réglages) : `SuggestionsSection`
  (une section, ou « ParceQue » = les sections ancrées à tour de rôle), `MovieRecsSection` (« ParceQue » = les
  catégories `MovieCategories` d'avant, « Ancrees » = une catégorie par section ancrée, `UserRecs.AnchoredCategories`, ou
  une section = une catégorie), « Plus comme ceci » (`OverrideSimilar`, `SimilarPersonalization`). Un usage garde les
  filtres et l'ordre de sa section ; section supprimée : Jellyfin répond (`FeedOf`, `FeedMissing`, dit sur la carte).
  La liste présentée (`Ranked`) seulement pour une section du classement à épinglés sans filtre ni autre ordre
  (`ReadsRankedList`) ; sinon calcul à part (`FeedSections`, `FeedOptions` : seulement ses sections, 60 titres, sans
  reprise). En tête (`PinsFor`) : tous les épinglés avec une section à épinglés ou les titres aimés, sinon les demandes
  arrivées ; chaque usage choisit d'y mettre les demandes arrivées (`SuggestionsArrivedFirst`, `MovieRecsArrivedFirst`),
  l'accueil aussi (`HomeArrivedFirst`) ; `UserRecs.Pinned` = tous les épinglés.
- Listes du moment : « Les plus populaires de tous les temps » (`Populaires`) = découverte Seerr triée par `vote_count.desc`
  (la popularité du moment doublait Tendances). Renouvellement du jour par liste (`…Rotation`, `Trending.Daily` : clé en
  logarithme + Gumbel(compte, jour, rangée, titre) × renouvellement, même graine dans `Trending.Order` et `PlaceExternals`) ;
  réservoir lu plus large (× (1 + 2 r)). `ListsLongAgoWatched` / `ListsLongAgoYears` : un titre vu il y a très longtemps peut
  revenir dans les listes (coupé par défaut). **Piège Seerr** : sur `/discover/movies` et `/discover/tv`, le paramètre
  `language` est le filtre de langue ORIGINALE (la langue d'affichage est celle du compte Seerr) : toujours `language=all`
  (`SeerrClient.ListAsync`, exploration) ; avec la langue du serveur, un serveur français n'avait que des séries françaises.
- Demande arrivée (`Pins.Arrived`, `RequestArrivedDays` 3 ; accueil et chaque usage : leur propre case) : en tête
  quelques jours puis classée comme les autres (`IntentFactor` = 1 une fois arrivée ; choix du mainteneur). Avant l'arrivée,
  une demande reste un signal de goût (0,6, demi-vie 21 j, coupée à 90 j) et n'est proposée nulle part pendant une demi-vie.
- Reprises entre rangées (par section : `RepeatPercent`, 0 = jamais, défaut ; commun : `RowRepeatMax` 3) :
  chaque source de rangée garde tous ses titres dans son ordre propre (ne pas filtrer `used` d'avance) ; `Take` prend un
  titre déjà montré seulement parmi les premiers de la rangée, jamais de la rangée juste au-dessus (`above`), jamais de
  `forbid` (la suite ne reprend pas « Pour toi », dont elle est la continuation), dans la limite de rangées par titre ;
  `Interleave` les éloigne de la première carte et les sépare. Coupé par défaut : sur le banc, 25 % ne change presque
  rien (accueil 33 % → 35 % dans les goûts). Piège : une première mesure à 37 % → 50 % venait de la suite qui répétait
  « Pour toi » ; relire les listes, pas seulement les chiffres.

## Calibrage

- Données : exactement celles du calcul (`BuildCalibrationDatasetAsync`, Seerr en cache seulement, comptes ignorés
  exclus). `Calibrator.Snapshot` ne laisse rien passer du futur (titre en cours à la date du cas, demande seulement
  après sa date). Un titre voulu avant d'être regardé (demandé, en liste de suivi) n'est pas un cas.
- Mesure : gain de rang 1/log2(1 + rang) sur tous les candidats, cas pondérés (historique déjà connu, comptes
  équilibrés).
- Méthodes : recherche par curseurs (grille + section dorée, deux moitiés de comptes en garde-fou), modèle de choix
  (logit conditionnel régularisé vers l'actuel), réseau (correction non linéaire, expérimental) ; automatique = toutes.
- Validation croisée par comptes à k groupes (`FoldCount` : √comptes ; méthodes longues `SlowFoldCount` : √(2k)) ;
  chaque méthode donne un chemin, l'étape retenue suit la règle 1-SE (réglable : `CalibrationOptions`) ; recommandé
  seulement si l'IC95 bootstrap par compte est au-dessus de zéro et le gain au-dessus du minimum. Gain annoncé et
  recommandation : `HonestSelection` (choix du pas et de la méthode refait sans chaque groupe, jugé sur lui, à partir
  des mesures hors échantillon `MethodResult.Oof`, sans réapprendre) : sinon « malédiction du gagnant ».
- Mémoire et durée : `SimCache` (index par jeu de vecteurs, borné), `ContextCache` (une version, budget en entrées :
  `Budget`, 6 millions ; au-delà, recalculé au lieu d'être gardé), `ChoiceModel.FeatureCache` (réglage de départ
  seulement, budget de 32 millions de valeurs), avancement pondéré par le coût mesuré de chaque étape. Le `Context` d'un
  cas ne garde que ce que lit le classement de son compte (`Context(…, onlyFor)` : lignes « vus ensemble » de ses titres
  aimés vers ce qu'il n'a pas vu) : 4,3 Go → 1,2 Go sur un serveur MovieLens, mêmes résultats (tests `CalibrationTests`).
- Le bouton « Exporter le jeu de calibrage » produit le format lu par `ParityTests.LoadDataset` (comptes u01, u02…).

## Page de configuration (`configPage.html`)

- Chaque réglage : une ligne du tableau `F` (clé, libellé, type, aide, pas, min, max, groupe, cible, défaut affiché).
  Le test `configpage.test.mjs` vérifie que chaque clé existe côté serveur.
- Aide au survol pour chaque réglage, valeur par défaut indiquée ; « 0 = automatique » quand il y a un mode auto.
- Un réglage sans effet dans la configuration actuelle : choisir le plus parlant pour la situation, valeur toujours
  gardée et enregistrée.
  - **Grisé et désactivé, avec la raison** (`WHY` / `reason`) quand il dépend d'un autre réglage que l'on peut changer
    (Seerr coupé, mode étendu coupé, facteur coupé, rangée en bibliothèque seule…) : l'utilisateur doit voir qu'il
    existe et ce qui le rallume. Une raison commune à toute une boîte est dite une fois en tête.
  - **Masqué** seulement quand il n'a aucun sens dans la forme choisie et réapparaît à côté du choix qui le fait
    exister (sous-lignes des moitiés d'une rangée séparée) : jamais ailleurs que juste sous ce choix.
- Avant d'ajouter un réglage, relire **toute** la page (tous les onglets) :
  - pas de doublon ni de chevauchement avec un réglage existant (même effet, ou l'un qui annule l'autre) : étendre
    l'existant, ou dériver la valeur automatiquement (« 0 = comme … ») ;
  - même vocabulaire, même unité, même sens de lecture que les réglages voisins et ceux des autres onglets (« goût
    minimal », « part des goûts », « votes TMDb minimum » veulent dire la même chose partout) ;
  - à sa place logique : avec ce qu'il règle (onglet de la fonction, boîte de la rangée), le courant visible, le fin
    au niveau expert dans la boîte de ce qu'il règle (une source d'exploration : ses réglages juste sous son
    interrupteur, `.rp-src-adv` ; une liste du moment : ses filtres sous elle), le diagnostic en mode développeur.
    Pas de menu dépliant « Réglages avancés » : il doublait le sélecteur de niveau ; chaque boîte a un titre ;
  - aide au survol qui dit l'effet concret, les bornes, la valeur par défaut, et ce qui le rend sans effet ;
  - compréhensible sans lire le code : si l'explication demande plus de deux phrases, revoir le réglage.
- Pas de réglage obsolète : un réglage retiré est migré (`Plugin.Migrate`) puis supprimé de la page. **Une mise à jour ne
  perd jamais un réglage** : l'ancienne propriété devient `bool?` / nullable (lue dans le XML enregistré, absente d'une
  nouvelle installation), sa valeur passe au nouveau réglage, puis elle est mise à null et n'est plus écrite
  (`ShouldSerialize…`) ; test qui relit un vrai XML de l'ancienne version (`SectionFeedTests`). Un nouveau réglage a pour
  défaut le comportement d'avant.
- Onglet Accueil : « Ce que Reco+ remplit » (une petite carte par usage, ses réglages dessous), « Réglages communs à toutes
  les sections » (filtres et exclus partout, basiques ; diversité et sagas, taille, rangées au plus par titre, vus il y a
  longtemps, épinglés, avancés), puis une carte par section
  (`#rpSections`, `renderSections`) dans l'ordre de priorité, **repliée par défaut** : en-tête sur une ligne (↑↓,
  interrupteur et titre, résumé `secChips` : source · sortes · contenu · ancrée, Dupliquer, Supprimer, bouton déplier
  `aria-expanded`) ; dépliage retenu par navigateur (`recoplus.sections.open`, jamais dans la configuration ; une carte
  ajoutée ou dupliquée s'ouvre dépliée) ; l'enregistrement lit le modèle `SECS`, pas le DOM : une carte repliée garde
  tout. Corps : groupes Source (ses réglages propres seulement quand ils existent, `SF[10]` : part des goûts et
  renouvellement sous une liste du moment, composition du haut de liste sous le classement), Films ou séries, Affichage,
  Ordre, Filtres, Titres hors bibliothèque, chacun dans un cadre titré (`fieldset.rp-sgroup`) ; ses sous-ensembles dans
  un cadre plus léger sous ses réglages (`SEC_SUB` : haut de liste, ancrage, années et note, seuils TMDb ; un filtre =
  sa boîte, inclure et exclure côte à côte) ; chaque réglage a son niveau (`SF[8]`) et sa raison s'il est sans effet
  (`sfWhy`) ; en bas d'une carte dépliée, « Plus de réglages au niveau avancé (n) ou expert (m) » et un lien pour les
  afficher (`levelHints`). « Modifier plusieurs sections » (`BULK`, `renderBulk`) : une case de choix par carte et des
  raccourcis ; l'éditeur (`#rpBulkHost`, hors de `#rpSections`) construit son corps avec la même fonction que les cartes
  (`secBody`) sur une section virtuelle (valeur commune, sinon « valeurs différentes ») ; seul ce qui est touché est
  appliqué, au clic sur « Appliquer » ; jetons : ajoutés et retirés, jamais remplacés (pointillé : présent chez certaines) ;
  titres jamais modifiés ensemble (`BULK_SKIP`) ; en mode de choix, une carte n'est qu'une case à cocher nommée par son titre,
  avec son résumé (`headChips` : « coupée » à la place de l'interrupteur), sans ses outils (ordre, dupliquer, supprimer,
  déplier), qui reviennent à la fin du mode (demande du mainteneur : « Choisir » sur chaque carte chevauchait l'en-tête). Réglages d'une section : tableau `SF` (même forme que `F`, niveau à la place de la cible). « Ajouter une
  section » depuis un modèle et « Remettre les sections par défaut » : `RecoPlus/Sections/Presets` (une seule source de
  vérité, `HomeSection.Presets`) ; modèle vierge en tête : `RecoPlus/Sections/Blank` (`HomeSection.Blank`). Les listes déroulantes des usages proposent les sections par leur titre.
- Un `enum:` absent de la configuration reçue prend sa première option (sa valeur par défaut) : la mettre en premier.
- Le formulaire est en `novalidate` : un champ grisé (désactivé, donc non validé) qui redevient actif, ou une valeur écrite
  par le calibrage hors du pas, bloquait l'enregistrement sans message (ticket #44). Le serveur borne chaque valeur ;
  `configpage.test.mjs` vérifie que chaque défaut respecte min / max / pas, et soumet le formulaire pour de vrai
  (`requestSubmit`, pas un événement `submit` qui contourne la validation).
- Trois niveaux d'affichage (`data-level` sur onglets, panneaux, boîtes et sections ; sélecteur `#rpLevel`, retenu par
  navigateur) : 1 basiques (par défaut : ce qu'il faut pour que tout marche), 2 avancés (Moteur, Calibrage, listes du
  moment, mélange, tête de liste, sources de découverte), 3 experts (réglages fins du moteur, de l'exploration, statistiques
  du calibrage). Un réglage caché garde sa valeur et reste enregistré. Mode développeur à part (outils, pas réglages :
  Journal, export, chemin du calibrage, apport des sources ; case de la boîte « Diagnostic » de l'onglet État). Un nouveau réglage : choisir son niveau en se demandant
  « faut-il le toucher pour que ça marche ? » (1), « pour ajuster ? » (2), sinon 3.
- Aperçu : `RecoService.PreviewCards` compose chaque rangée comme le script de l'accueil (`Layouts` : « » = carte
  suivante de la bibliothèque), avec la raison de chaque titre ; la page la montre en affiches (`renderCards`, affiche
  TMDb seulement d'un chemin d'image valide). `items` / `rows` restent dans la réponse : le test d'intégration les lit.
- Onglet État : résumé de santé et mise en route (`renderHealth`) — chaque point dit ce qui manque et propose l'action
  (premier calcul, rangées dans HSS par `RecoPlus/HomeSections/Setup`, Seerr). Après Enregistrer : bandeau « recalculer
  et voir l'aperçu ».
- Les réglages du calibrage s'enregistrent dès qu'ils changent (eux seuls), comme la méthode.
- Audace des découvertes (`ExtendedBoldness`, type `slider`) : un préréglage de la page, pas un réglage lu par le calcul.
  Le curseur écrit `ExtendedMinVotes`, `ExtendedMinRating`, `ExtendedGemGenres`, `ExtendedNoise` (courbe `BOLD`, deux
  moitiés, 50 = leurs défauts) ; un de ces champs changé à la main affiche « réglée à la main ». Même courbe dans
  `tests/integration/sim.py` (`bold_values`, arrondi comme `Math.round`) ; expérience sur les branches `sim-*`
  (`SIM_BOLDNESS`).
- Relevé TMDb : `tests/integration/tmdb_stats.py` (branche `sim-*`, `SIM_TMDB_STATS`, eco 12.4) écrit les titres bruts de
  chaque liste dans l'artifact (`tmdb-stats.json`) pour choisir les seuils ; l'analyse se fait à part.
- Construction après le chargement de la langue (`__rpReady`) ; une variable locale ne s'appelle jamais `t`.
- Une option de liste `enum:` ne contient pas de virgule dans son libellé (séparateur des options).

## Charte de l'interface (page de configuration, page des utilisateurs, script de l'accueil)

Demandée par le mainteneur : une interface cohérente d'un onglet à l'autre, où la forme d'un réglage dit ce qu'il est. Vérifiée
par `configpage.test.mjs` (type de chaque réglage d'après ses bornes, libellés, tri, structure des listes déroulantes).

- **Style de Jellyfin d'abord.** Composants et classes de Jellyfin (`emby-input`, `emby-select`, `emby-checkbox`,
  `emby-button`, `selectContainer`, `inputContainer`, `checkboxContainer`,
  `fieldDescription`…) et variables de son thème (`--jf-palette-*`, avec une valeur de repli) ; aucune couleur en dur
  hors repli. Avant d'écrire une règle CSS : chercher dans les sources de jellyfin-web (version la plus ancienne prise en
  charge) si une classe le fait déjà. Notre CSS ne fait que la mise en page (grilles, cartes, bulles d'aide) et reste
  préfixée `#RecoPlusConfigPage`, en CSS plat : pas d'imbrication native (jsdom, qui fait tourner les tests de la page,
  ne la lit pas et ignore alors toute la feuille) ; une seule requête `@media` par largeur, valeurs répétées en
  variables `--rp-*`. Exception justifiée : le libellé d'une case de Jellyfin a une hauteur fixe (une ligne) ; la page la
  rend minimale pour un libellé sur plusieurs lignes. Jamais le CSS d'un autre plugin : il change sans prévenir et peut être absent (seule
  exception : les cartes de Jellyfin Enhanced, réutilisées entières quand il est là).
- **Une forme par sorte de réglage** :
  - activer / couper : case à cocher (`emby-checkbox`), libellé positif (« Utiliser… », pas « Ne pas… ») ;
  - choisir parmi des options nommées : liste déroulante, première option = défaut ;
  - **une part, un dosage, une force** (borné, sans unité : 0 à 1, pourcentage d'un tout, multiplicateur) : curseur
    natif (`input type=range`, couleur d'accent du thème ; `emby-slider` de Jellyfin est fait pour le lecteur et n'est
    pas chargé à coup sûr sur le tableau de bord), valeur affichée à côté du libellé (« 60 % », « ×1,5 ») ; type `share`
    (0–1, affiché en %) ou `pct` (0–100). La valeur enregistrée reste celle reçue tant qu'on n'y touche pas (le curseur
    l'arrondirait à son pas) ; une valeur écrite par la page (préréglage) passe par `setValue` ;
  - **un nombre qui compte ou mesure** (titres, jours, votes, minutes, note sur 10, année) : champ numérique, unité entre
    parenthèses dans le libellé (« (jours) », « (sur 10) ») sauf si le libellé nomme déjà ce qu'il compte (« Titres par
    rangée », « Pages lues par titre aimé »), « 0 = automatique » dans l'aide s'il y a un mode automatique ; un même
    réglage à deux niveaux (commun et par section, ou un par usage) porte le même libellé ;
  - texte libre (titre, adresse) : champ texte, valeur par défaut en filigrane ; secret : champ masqué + état « …1234 » ;
  - un pays parmi ceux que connaît le serveur : liste déroulante (type `country`, défaut en premier, valeur inconnue
    gardée et signalée) ;
  - **plusieurs valeurs libres ou proposées** (genres, étiquettes, personnes, studios, pays, langues, bibliothèques,
    comptes — affichés par leur nom, enregistrés par leur identifiant —, pays des comptes — type `countries`, notation
    reçue gardée tant qu'on n'y touche pas —) : propositions **triées par ordre alphabétique** (`localeCompare` dans la
    langue de la page) ;
    champ à jetons `tokenField` (un seul composant : une saisie qui cherche et ajoute, propositions de la bibliothèque
    par `<datalist>` triée, Entrée ou clic sur une proposition ajoute, × nommé « Retirer … » retire, Retour arrière dans le
    champ vide retire le dernier, texte laissé en quittant le champ ajouté, valeur inconnue gardée, doublon ignoré sans
    tenir compte de la casse, ordre de saisie). Un filtre de liste d'une section = deux champs à jetons, « Inclure (au
    moins un) » et « Exclure », sous le nom du filtre (`SF[11]`, nom accessible = filtre + libellé) ; genres et étiquettes
    sont toujours deux filtres distincts.
- **Libellés** : groupe nominal, majuscule au premier mot seulement, même vocabulaire partout (« goût minimal », « part
  des goûts », « votes TMDb minimum », « note TMDb minimale », « note du public » — jamais « de la communauté » —,
  « renouvellement chaque jour », « titres lus par sorte », « force de … »). **Section** = ce qui se règle (une carte de
  l'onglet Accueil) ; **rangée** = ce que Home Screen Sections affiche (une section séparée en donne deux) : les aides de
  la page parlent de sections, celles qui décrivent l'accueil vu par un compte (page des utilisateurs) de rangées. Un nom
  qui ne dit pas l'effet (« pénalité de redondance ») se renomme.
  Chaque liste déroulante a un libellé **visible** au-dessus (`selectLabel`) : le style de Jellyfin place la flèche en
  dessous d'un libellé (`.selectArrow { margin-top: 1.2em }`) ; dans une barre d'outils, `selectContainer-inline` avec
  son libellé à gauche. Jamais de libellé caché pour un champ visible.
- **Structure** : onglet → boîte (`rp-box` : titre, au plus deux phrases d'explication, contenu) → groupe (intertitre)
  → grille de réglages. Chaque boîte se replie par son titre (bouton dans le `h3`, `aria-expanded`, `foldBoxes`) :
  dépliée par défaut, repliage retenu par navigateur (`recoplus.boxes.folded`), jamais dans la configuration ; repliée,
  ses réglages restent enregistrés. Une carte de section a la même logique, repliée par défaut (elles sont nombreuses).
  Replier n'est pas un niveau : pas de menu « Réglages avancés » dépliant, le sélecteur de niveau s'en charge. Un groupe logique = **une seule grille** (pas deux grilles pour deux niveaux d'affichage : le
  niveau se met sur le réglage), colonnes régulières. Un réglage fin vit **sous ce qu'il règle** (facteur du moteur,
  source d'exploration, section d'accueil), en retrait, et se grise avec lui ; jamais dans une boîte à part.
- **Aide au survol** : l'effet concret d'abord, en une phrase ; ensuite seulement la valeur par défaut, les bornes, ce
  qui le rend sans effet, et une phrase par option d'une liste. Le détail d'un calcul (formule, référence, mesure) va dans
  le wiki, pas dans la bulle.
- **Renvois** : un texte qui renvoie ailleurs nomme l'onglet et le titre exact (« onglet Général, « Ce qui est lu en plus
  de l'historique » ») ou dit « juste dessous » ; un réglage déplacé ou renommé : chercher son ancien nom et son ancien
  endroit dans toutes les aides, les raisons (`WHY`, `sfWhy`), les textes des boîtes, la page des utilisateurs et le wiki.
- **Cartes de section** : un cadre titré par groupe (`fieldset`), un cadre plus léger par sous-ensemble et par filtre
  (inclure et exclure côte à côte) ; en bas d'une carte dépliée, une ligne discrète dit combien de réglages les autres
  niveaux ajoutent, avec un lien pour les afficher.
- **Pas de chevauchement** : un libellé long passe à la ligne et sa ligne grandit (jamais de hauteur fixe) ; un réglage
  fin sous un autre ne touche pas le trait du dessus ; vérifié sur les captures, à la largeur d'un écran courant et d'un
  téléphone.
- **Sans effet** : grisé et désactivé avec la raison ; masqué seulement quand il n'a aucun sens dans la forme choisie et
  réapparaît juste sous ce choix (voir « Page de configuration »).
- **Expérimental** (demande du mainteneur) : un réglage dont le gain n'est pas prouvé par une mesure (règle du moteur : sans gain
  prouvé, coupé ou neutre) porte une pastille « expérimental » à côté de son libellé (`.rp-exp`, couleur d'avertissement du
  thème, aucune couleur en dur) et sa raison en fin de bulle d'aide (« Expérimental : … ») ; une seule liste, `EXPERIMENTAL`
  (clé → raison) dans `configPage.html`, lue par `control()` et les facteurs. Une option expérimentale d'une liste
  déroulante le dit dans son libellé (« (expérimental) »). Un réglage mesuré avec gain sort de la liste ; sans gain, il
  reste marqué ou part. Ne pas confondre avec le niveau d'affichage (expert = réglage fin, pas forcément expérimental).
- **Niveaux** : basique, avancé, expert (sélecteur de la barre des onglets). Le mode développeur n'est pas un niveau :
  c'est une case de la boîte « Diagnostic » en bas de l'onglet État (journal, export, chemin du calibrage).
- **Nombres** : virgule décimale et « 50 % » hors anglais ; dates et heures au format du navigateur.
- **Accessibilité** : chaque contrôle a un nom accessible, chaque texte un contraste AA (audit axe du test d'intégration),
  tout se fait au clavier (bulles d'aide comprises).
- **Icône** du menu du tableau de bord : l'icône Material « style » de Jellyfin (cartes en éventail), comme dans le menu
  des utilisateurs (Plugin Pages) ; le logo en couleur reste pour le catalogue et les README.
- Avant une refonte d'interface : présenter le plan au mainteneur et attendre son accord ; captures de chaque onglet ouvertes
  et relues avant de les montrer.

## Faits utiles (vérifiés dans les sources des autres plugins)

- HSS : une section de plugin a une instance (Limit 1, Min/Max ignorés) ; les sections de même ordre sont mélangées ;
  une section sans élément est masquée ; rangées de plugin en paysage par défaut. Classes DOM `RecoPlus<Rangée>`.
- HSS, ce qui est affiché : les sections du tableau de l'administrateur (`SectionSettings` de sa configuration : ordre,
  `Enabled`, `AllowUserOverride`, affichage) croisées avec le choix du compte. Une section déclarée mais absente du
  tableau n'est jamais montrée (sa page ne l'ajoute qu'à l'enregistrement). Choix des comptes :
  `plugins/configurations/Jellyfin.Plugin.HomeScreenSections/ModularHomeSettings.json` ; un compte sans entrée suit les
  sections actives du tableau ; `AllowUserOverride` coupé impose l'état `Enabled` à tous.
- Un compte qui a enregistré son propre choix garde la liste de ce moment-là : une rangée ajoutée ensuite au tableau n'y
  est pas cochée et il ne la voit jamais (ticket #80). HSS ne retient que les sections cochées, pas celles proposées :
  Reco+ retient les rangées proposées à chaque compte (`rangees-proposees.json`, `OfferedRows`) et coche une fois celles
  jamais proposées (`EnableNewRows` : au démarrage, à chaque enregistrement, dans l'assistant) ; décochée, elle le reste.
  L'aperçu dit quelles rangées HSS ne montre pas au compte. Une section sans élément est créée masquée (`hide`) : le
  script de l'accueil la remplit et la démasque quand elle ne vit que hors bibliothèque.
- **Piège HSS 3.0** (`HomeScreenSectionService.GetCachedSectionsForUser`) : les places (`OrderIndex`) du tableau doivent se
  suivre après la place 0 ; un écart juste après elle et HSS ne sert plus **aucune** section à personne (accueil vide,
  « Il n'y a rien ici »). Supprimer une section retire son entrée du tableau : `SyncSectionRows` referme la place laissée vide
  (`OfferedRows.CloseGaps`) ; le test d'intégration vérifie que HSS sert encore des sections après une suppression.
- Rangée séparée ou réunie (`ReconcileSplits`) : le tableau de l'administrateur est mis à jour (la nouvelle forme
  reprend les réglages de l'ancienne, à sa place), puis seulement les comptes qui ont leur propre choix. Enregistrer
  le choix d'un compte qui suit le tableau le figerait.
- jellyfin-web (`homeSections.pause`, en quittant l'onglet Accueil) appelle `pause()` sur chaque `.itemsContainer` sans
  vérifier qu'elle existe (`resume()` vérifie) : un `itemsContainer` créé par le script a un `pause()` vide (ticket #123,
  tekac ; test de contrat jsdom). Pas `emby-itemscontainer` pour des cartes hors bibliothèque (sélection multiple, menu
  contextuel, rafraîchissement supposent des titres de la bibliothèque) ; `emby-scroller` oui (flèches, molette, glisser,
  focus TV), activé par jellyfin-web d'après l'attribut `is`, repli natif avec barre visible s'il ne l'est pas.
- Sans Home Screen Sections : rangée à part de titres hors bibliothèque (`StandaloneRow`, coupée sur une nouvelle
  installation, gardée par une mise à jour : `MigrateStandaloneRow`) ; seulement les titres trouvés selon les goûts
  (`ExternalRec.HomeRow` : sans ceux des listes du moment, source `ExternalRec.ListSource`), à la taille de la section
  principale. Choix du mainteneur : HSS est la vraie forme de l'accueil ; la page avertit en tête quand il manque.
- Les titres hors bibliothèque n'existent que dans le client web (script) ; les applications TV ne voient que la
  bibliothèque.
- Media Bar Enhanced (CodeDevMLH, assembly `Jellyfin.Plugin.MediaBarEnhanced`) : n'utilise Reco+ que si son option
  « Personalized Recommendations » (`UseRecommendations`) est active (`/Movies/Recommendations`, `/Users/{id}/Suggestions`) ;
  bibliothèque seulement ; vérifié dans un vrai navigateur (variante `eco`). La barre d'IAmParadox27
  (`Jellyfin.Plugin.MediaBar`) est un autre plugin, sans cette option ni appel à ces routes. Media Bar Enhanced 3.12 insère
  le titre (sans logo) et les genres d'un titre comme du HTML (`innerHTML` ; le résumé passe par `textContent`) : un script
  placé dans les métadonnées s'y exécute (trouvé par la bibliothèque piégée du test, 2026-11-30 ; signalement au projet : à la main du mainteneur). Le test
  attribue un script exécuté sur l'accueil en rechargeant sans ses scripts.
- Jellyfin Enhanced : cartes et fiche Seerr réutilisées s'il est présent et relié à Seerr ; sinon cartes Reco+. Depuis
  1.7.0, les cartes Reco+ s'affichent tout de suite (le serveur envoie tout) et chacune est remplacée à sa place dès que sa
  fiche Jellyfin Enhanced arrive (`upgradeCards`, 8 à la fois, fiches gardées 10 minutes) : avant, la rangée attendait
  toutes les fiches (quelques secondes). Un titre sorti entre-temps laisse sa place à la carte de bibliothèque suivante. Depuis
  12.17, son module Seerr n'est chargé que sur ses pages : `client.js` le demande par son chargeur public
  (`JE.loader.ensure(['seerr-api', 'seerr'])`, une fois). Le test d'intégration le vérifie dans un vrai navigateur.

## Travail propre (avant chaque livraison)

- Clé TMDb « movie:123 » (ou « tmdb:movie:123 ») : toujours `Exploration.TryTmdbKey` (lecture invariante, sorte
  vérifiée, clé mal formée ignorée), jamais un `Split(':')` à la main. Bootstrap par compte : `BootstrapByAccount`.
- **Factoriser intelligemment, partout** (C#, JavaScript, CSS, Python, tests, workflows ; règle du mainteneur) : une même
  idée écrite deux fois devient une fonction, une variable, une classe ou une règle partagée ; une valeur répétée (couleur,
  marge, seuil, liste) a un seul nom. Sans tomber dans l'abstraction gratuite : on factorise ce qui change ensemble, pas ce
  qui se ressemble par hasard. Avant d'écrire, chercher ce qui existe (`grep`) ; en relisant un fichier, retirer le code
  mort (classes CSS, fonctions, réglages sans lecteur). **Vérifié par la CI** : jscpd (`.jscpd.json`, tout le dépôt, tests
  et workflows compris) échoue dès qu'un bloc est répété ; la réponse est de factoriser, jamais de relever le seuil. Seule
  exception : une copie figée gardée exprès comme référence (`Legacy140.cs`, répartition de 1.4.0), ignorée nommément.
  À lancer avant chaque livraison : `npx --yes jscpd@4.0.5 --config .jscpd.json`. Ce qui existe déjà et se réutilise :
  fichiers JSON du plugin `Data/JsonFile` (écriture atomique, lecture bornée), registres par compte écrits en différé
  `Data/PerUserFile<T>`, choix des comptes dans HSS `EditSavedUsers` / `UserSettingsApi` / `SaveTable`, contrôles de la
  page `control()`, stockage du navigateur `stored` / `store` / `storedIds`, nombres saisis `numberOf`, rapport d'un run
  d'intégration `sim.publish` / `sim.problem_lines`, tests jsdom `harness.mjs` (`test`, `wait`, `finish`, `repoText`),
  configuration XML des tests `ConfigXml`.
- Une seule source de vérité : sections (`PluginConfiguration.Sections()` / `Section(row)`, sections par défaut
  `HomeSection.Presets`, listes `HomeRows.ListRows`), titres (`HomeScreenSectionsIntegration.DisplayTitle` /
  `DefaultTitle`), réglages d'une rangée = ceux de sa section (`SourceOf` / `KindOf` / `RowSizeOf` / `RowOn`) ; aucun
  `switch` par identifiant de section préréglée dans le calcul : une section se reconnaît à ses réglages (seuls les titres
  par défaut et les identifiants historiques de HSS — moitiés `Films` et `Series` de la suite, méthodes — en dépendent). Avant d'écrire une liste, un `switch` par rangée ou un petit utilitaire, chercher s'il existe déjà
  (`grep`) ; deux copies d'un même calcul = le factoriser.
- API Jellyfin : seulement des appels déjà utilisés dans le plugin (copier l'usage existant) ou vérifiés dans les
  sources de la plus ancienne version prise en charge. La compilation partielle ne voit pas un membre Jellyfin
  inexistant (`IUserManager.Users` n'existe pas : `GetUsers()`). Réflexion sur un autre plugin : vérifiée dans ses
  sources, et protégée (`try`/`catch` ciblé, rien si la forme n'est pas celle attendue).
- Vérifications, toutes, avant de livrer : tests du moteur (projet local, `RECOPLUS_ROOT` pointant le dépôt), tests
  jsdom (`client`, `configpage`), diagnostics Roslyn du plugin comparés à la base, `golden.py` régénéré puis tests de
  parité, cohérence des versions (csproj, `meta.json`, `manifest.json`), traductions, docs fr/en, ce fichier ; test
  d'intégration vert sur la PR, et son rapport relu (pertinence de chaque rangée, hors bibliothèque compris).
- Le projet de tests référence `Jellyfin.Controller` et `Jellyfin.Model` (le plugin les compile sans les copier) et voit
  les membres `internal` du plugin (`InternalsVisibleTo`) : la configuration et les fonctions statiques du calcul se
  testent directement (`RowSwitchTests`).
- Tout nouveau comportement a son test (moteur : xUnit ; page : jsdom), y compris le cas sans Seerr, sans HSS et la
  langue anglaise. Un changement ou un retrait met à jour, dans le même commit, **tous** les tests qui le touchent :
  xUnit, jsdom (`client`, `configpage`, `userpage`), intégration (`sim.py`, `browser.py`, `shots.py`, `upgrade.py`,
  `store.py`), outils (`reco-export`, `compat.py`) et workflows ; chercher (`grep`) chaque identifiant, classe, route,
  texte ou réglage modifié dans `tests/` et `.github/` avant de livrer. Tests sans `[Theory]` (le substitut local de xUnit ne connaît que `[Fact]`).
- Ce fichier se met à jour dans le même commit qu'un changement d'organisation, de convention ou un nouveau piège.
- Ne jamais annoncer qu'une chose est faite, publiée ou testée sans l'avoir vérifiée.

## Versions de Jellyfin

- À chaque session, avant le reste : dernière version de Jellyfin (releases GitHub, paquets NuGet, images Docker),
  ses notes de version, et mise à jour de compatibilité si elle dépasse `TestedTo` ; de même pour les plugins et services
  utilisés (tableau ci-dessous) : notes de version, et test d'intégration (`integration.yml`) avec leur dernière version.
- Fenêtre de compatibilité : les 3 dernières versions mineures de Jellyfin, écrite une seule fois dans `compat.json`.
  `python tools/compat.py check` (CI) vérifie chaque endroit qui la répète (csproj, `meta.json`, `Plugin.TestedFrom/To`,
  README fr/en, ce fichier, ABI de l'entrée en tête de `manifest.json`) ;
  `set 12.3 12.5` les réécrit tous ; `latest` (workflow `jellyfin-watch.yml`, chaque lundi) échoue quand une version
  mineure plus récente sort, avec la marche à suivre. Un nouvel endroit qui cite la fenêtre = une règle de plus dans
  `RULES`. Une nouvelle version entre, la plus ancienne sort : `JellyfinVersion` (donc `targetAbi`) remonte, ses
  chemins de repli et ses tests partent, le changelog dit « nécessite Jellyfin ≥ … ». Les anciennes entrées de `manifest.json` restent : un serveur plus ancien garde la dernière
  version de Reco+ qui lui convient. Une nouvelle majeure (ABI des plugins) ouvre une nouvelle ligne de versions.
- Suivis (dernière vérification 2026-11-30) :

  | Projet | Ce que Reco+ en utilise | Version |
  |---|---|---|
  | Jellyfin | API des plugins, base (`UserData`), contrôleurs | 12.4 |
  | Home Screen Sections (+ File Transformation, Plugin Pages) | réflexion : `RegisterSection`, `GetUserSettings`, `UpdateUserSettings`, `SectionSettings`, `ModularHomeSettings.json` | 3.0.4.0 (3.0.3.0, 3.0.3.0) |
  | Jellyfin Enhanced | `hidden-content.json`, `reviews.json`, cartes et proxy Seerr côté client | 12.18.0.0 |
  | Playback Reporting | base SQLite `PlaybackActivity` | v19 |
  | Media Bar Enhanced (CodeDevMLH ; ne pas confondre avec la barre d'IAmParadox27, sans cette option) | option « Personalized Recommendations » : `/Movies/Recommendations`, `/Users/{id}/Suggestions` | 3.12.0.0 |
  | Seerr | API v1 (demandes, listes de suivi, découverte, fiches) | v3.5.2 |
- Test d'intégration : plugins tiers et Seerr aux versions verrouillées de `tests/integration/versions.json` sur les PR et
  les pushs (une nouvelle version d'un autre projet ne casse pas une PR sans rapport), les dernières le lundi et à la main
  (`LATEST`), le résumé du run disant quels verrous sont dépassés ; tout passe par `tests/integration/fetch.sh` (nouveaux
  essais espacés : une 502 de GitHub faisait échouer un run). Monter un verrou = une PR, après un run du lundi vert.
- `Plugin.TestedFrom` / `TestedTo` : intervalle testé (avertissement hors intervalle). `targetAbi` et les paquets
  restent sur la plus ancienne (`JellyfinVersion` du csproj) ; la CI compile aussi contre les derniers paquets 12.x.
- Nouvelle version de Jellyfin : lire ses notes de version (changements d'API, de base de données, de plugins), CI
  verte contre ses paquets, points d'accroche verts sur un serveur réel, puis élargir `TestedTo` (README, badge).

## Règles générales (erreurs déjà faites ou faciles à faire)

À relire avant d'écrire ou de livrer, quel que soit le sujet. Chacune vient d'une erreur réelle.

- **Fonctionnement**
  - Couper ou rendre conditionnelle une étape : chercher qui consommait ses sorties (« Pour toi » masquée faisait
    disparaître les titres épinglés, qui n'existaient que là).
  - Changer la source d'une donnée : relire ce qui s'y ajoutait implicitement avant (les épinglés en tête de chaque
    usage passaient outre les filtres d'une section).
  - Chaque réglage a un test qui montre son effet, activé contre coupé (« vus il y a longtemps » n'avait aucun effet).
  - Un cache dit exactement ce qui l'invalide ; jamais de cache sur un objet modifiable sans clé de contenu (sinon
    copie périmée invisible).
  - Rien au démarrage (constructeur, migration) ne peut lever une exception sur une donnée enregistrée : `TryParse`,
    bornes cohérentes avec le type (un identifiant à 11 chiffres débordait un `int` et empêchait le plugin de démarrer).
  - Une valeur qui répète une source de vérité (fenêtre Jellyfin, version) se calcule depuis elle, jamais en dur.
  - Deux conditions liées (client Seerr créé seulement si Seerr répond) : n'en tester qu'une, et dire laquelle ; les
    tester ensemble cache une branche morte (l'état « désactivé » n'était jamais affiché).
- **Écritures et concurrence**
  - Chaque fichier : un verrou d'écriture qui englobe la préparation du contenu, l'écriture et le renommage. Lister
    tous les appelants (minuterie, arrêt, requêtes, calculs parallèles). Préparer le contenu sous verrou puis écrire
    dehors ne suffit pas : même fichier temporaire, et un contenu ancien peut être écrit après un récent.
  - Oublier une donnée personnelle (compte supprimé) s'écrit tout de suite, pas à la prochaine minuterie.
  - Une écriture qui échoue prévient (alerte), elle ne se contente pas d'un journal.
  - Avant d'affirmer « protégé » ou « sous verrou », relire le code exact de chaque appel.
- **Sécurité**
  - Toute entrée est hostile : requête d'un compte, réponse de Seerr ou TMDb, métadonnées de la bibliothèque,
    fichiers des autres plugins, journal du serveur. Bornes de taille avant lecture (corps de requête, réponse HTTP),
    délais, types vérifiés, rien d'interprété parce qu'il « ressemble » à un format interne.
  - Une regex sur du texte non maîtrisé : quantificateurs bornés et délai.
  - Un secret est lié à son destinataire ; ce lien ne s'établit jamais à partir d'une valeur de la requête (un secret
    sans lien se liait à la première adresse demandée, donc à celle d'un test).
  - Requête qui porte un secret : aucune redirection suivie, outils annexes compris ; aucun journal qui écrive l'adresse
    complète.
  - Workflow GitHub : jamais de `${{ … }}` collé dans un script `run:` ; la valeur passe par `env:` et le script lit la
    variable (une valeur insérée est exécutée comme du code). Une valeur lue d'un fichier du dépôt est vérifiée (format)
    avant usage.
  - Alertes de sécurité (CodeQL, AI Scan, Dependabot, secrets) : relevées à chaque session et sur chaque PR, corrigées
    dans le code ; une vraie fausse alerte est fermée par le mainteneur (je ne ferme rien moi-même), avec sa raison.
- **Interface**
  - Un champ n'est jamais réécrit pendant la frappe : valeur retenue telle quelle, nettoyée à l'enregistrement.
  - Ne jamais figer une traduction dans une donnée : un texte par défaut reste vide et se rend dans la langue du lecteur.
  - Enregistrer sans rien changer ne change aucune valeur : l'implicite reste implicite (ordre vide = ordre par défaut).
  - Chaque contrôle a un nom accessible, chaque texte un contraste suffisant (audit axe dans le test d'intégration).
  - Suivre la charte de l'interface (section dédiée) ; une exception se justifie dans un commentaire.
  - Aucune donnée réelle d'un serveur (nom de compte, adresse, titre regardé) dans une capture, un test ou un exemple, même
    reçue du mainteneur : comptes fictifs du test d'intégration seulement.
- **Tests**
  - Un test imite l'usage réel : frappe caractère par caractère, vraie durée d'une lecture, vraie mise à jour
    (installer, utiliser, remplacer, redémarrer), sinon il passe à côté du défaut.
  - Un test qui ne peut pas prouver ce qu'il annonce le dit dans le rapport, il ne passe pas en silence.
  - **Un test du navigateur fait ce que fait un utilisateur**, pas seulement charger et compter : quitter la page et y
    revenir, faire défiler chaque rangée jusqu'au bout (flèches, molette), tout atteindre au clavier, cliquer ce qui
    promet un clic, la même page sur un téléphone (`browser.journey`, `browser.phone`, jugés par `judge_journey` et
    `phone_check`). Charger et compter n'avait vu ni « pause is not a function » en quittant l'accueil (ticket #123), ni
    une rangée impossible à faire défiler à la souris, ni une rangée de 98 cartes.
  - **Chaque nombre du rapport a sa borne** (taille d'une section, nombre attendu) : hors borne, c'est un problème qui
    fait échouer le run. Un nombre sans borne passe en vert même faux (« cartes Reco+ : 98 », plusieurs semaines).
  - **Contrat avec jellyfin-web** : un élément du script qui porte les classes d'un composant de Jellyfin (`itemsContainer`,
    `card`, défileur) est traité comme le sien ; il supporte ce que jellyfin-web appelle dessus (relu dans ses sources de la
    plus ancienne version prise en charge), vérifié par un test de contrat jsdom.
  - Une erreur relevée est toujours jugée : jamais un compteur qui monte sur un run vert. Le test d'intégration classe les
    erreurs du navigateur (`classify_home_errors`, liste `KNOWN_HOME_ERRORS` : chaque entrée dit d'où elle vient) et du
    journal du serveur (`server_log_check`) : celles de Reco+ ou inconnues font échouer, celles d'ailleurs sont listées
    avec leur raison. Une nouvelle entrée « connue » ne s'ajoute qu'après l'avoir attribuée.
  - Vérifier une structure (alias, identifiants), pas la présence d'un mot dans un texte (faux positifs : un nom de compte
    est aussi un genre).
  - Une erreur trouvée : chercher le même schéma ailleurs dans le code avant de la dire corrigée.

## Pièges rencontrés

- Une recherche qui garde un index par valeur essayée épuise la mémoire : tout cache par réglage doit être borné.
- Un test jsdom qui dépend d'une minuterie (journal toutes les 2 s) devient instable si la page ralentit : garder
  les recalculs de la page bon marché (éléments mis en cache, rien à refaire quand rien ne change).
- Le dépôt n'accepte que les fusions par rebase (ni squash ni commit de fusion), et le force-push m'est refusé : une
  branche de PR en retard sur `main` ne se met **jamais** à jour en y fusionnant `main` (le commit de fusion empêche le
  rebase, #117 et #119). La remettre à jour par `git rebase origin/main` en local, puis la pousser sous un nouveau nom
  et remplacer la PR (fermée avec la raison) ; un commit « en cours » se regroupe (`merge --squash`) avant.
- `pkill -f motif` tue aussi le shell dont la ligne de commande contient le motif (`pgrep -f` + `kill <pid>`).
- `UpdateUserSettings` de HSS appelé pour tous les comptes : ceux qui suivaient le tableau ont été figés. Seulement
  les comptes présents dans `ModularHomeSettings.json`.
- `<input type=number min=30 step=30>` avec un défaut de 365 : invalide pour le navigateur, invisible tant que le champ
  est désactivé (voir Page de configuration).
- `git stash` avec le lien `tests/client/node_modules` (anciennement suivi) supprimé : le lien revient à la place du
  dossier installé. Le lien n'est plus suivi ; `npm install --no-save` dans `tests/client` suffit.
- `i18n.en.json` comme ressource incorporée : MSBuild y voit la culture « en » et la sort de l'assembly (satellite).
- `QueueIfNotRunning` ignore une demande quand la tâche tourne déjà : un « Recalculer maintenant » pendant un calcul
  complet était perdu (réglages ou Seerr pris au calcul suivant). `RecoWorker` garde la demande (`_dueAll`) tant que
  `FullRunActive`. Côté test, attendre un calcul **démarré après** la demande (`sim.recompute`).
- Une fenêtre jsdom jamais fermée garde ses minuteries (journal relu toutes les 2 s) et sa mémoire : la série de la page
  de configuration a fini par épuiser la mémoire de Node. Chaque fenêtre d'un test passe par `track(w)` (`harness.mjs`),
  fermée à la fin du test (série 4 fois plus rapide).
- jsdom n'exécute pas les scripts d'un fragment de `createContextualFragment` (un navigateur, si : Plugin Pages en dépend) :
  `userpage.test.mjs` les réinsère.
- `index.html` réécrite (Reco+, Jellyfin Enhanced) sans `ETag` ni date : un navigateur gardait l'ancienne page, donc
  l'ancien script, après une mise à jour (#50, réglé en vidant le cache). La page réécrite porte `Cache-Control: no-cache`.
