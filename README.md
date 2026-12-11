# Leonida Launcher

Lanceur universel des portages PC de GTA VI (version Xbox 1.0.2.1) : **LarpCity**, **VODKA** et **CNF**.
Il remplace LarpCityLauncher : mêmes fonctions, plus le choix du portage, le téléchargement, les sauvegardes
et le conseil selon la carte graphique.

**Un seul fichier : `LeonidaLauncher.exe`**, à prendre dans les
[versions publiées](https://github.com/Stenda-Group/LeonidaLauncher/releases/latest). Il se copie et se lance seul, sans DLL ni dossier à côté
(.NET est dedans ; il lui faut seulement WebView2, livré avec Windows 11).

Le jeu lui-même n'est jamais téléchargé : on indique son dossier (celui qui contient `game_scarlett_master.exe`).

![Accueil](docs/home.png)

## Ce qu'il fait

| Onglet | Contenu |
|---|---|
| **Jouer** | Bouton Jouer, console simulée (Series X / S), profil de données (`data`, `data-leonida`…), vidéos d'intro, dossier du jeu, génération d'images par **NGX** ou **Streamline**, options **MFG Unlocker** et **Intel XeSS**, conseil pour la carte graphique, ligne de lancement et journal. |
| **Portages** | Portages trouvés sur le PC (recherche sur tous les disques, ajout d'un dossier), mises à jour depuis GitHub (vérifier, installer, automatique, revenir à la version précédente), portages à télécharger avec celui conseillé pour la carte. |
| **Réglages** | Tous les réglages que le portage expose : `options.ini`, `menu_style.ini` et les 105 clés de `settings.ini`, avec la description écrite par le portage. Recherche, copie de secours avant chaque écriture. |
| **Sauvegardes** | Par profil (« Principal » pour `data`, « Leonida » pour `data-leonida`) : titre de la mission, avancée de l'histoire (%), jeu complet (%), temps de jeu, date. Activer, mettre de côté, importer. Rien n'est modifié ni supprimé. |
| **Commandes** | Éditeur de `controls.ini`. |

Interface en français, anglais, espagnol, italien et russe ; langue du système par défaut.

Autres captures : [sans portage](docs/welcome.png), [portages](docs/ports.png), [réglages](docs/settings.png),
[sauvegardes](docs/saves.png), [commandes](docs/controls.png), [VODKA](docs/home-vodka.png), [russe](docs/home-ru.png).

## Comment il s'adapte à chaque portage

Rien n'est inventé : le lanceur lit ce que le portage fournit.

- **LarpCity** (et tout portage livré avec `bin\launch.ps1`) : il lance ce script, exactement comme
  `series-x.cmd` / `series-s.cmd`, avec les interrupteurs que le script déclare (`-SeriesS`, `-Intro`).
  Le dossier du jeu est celui de `game-dir.txt`.
- **VODKA, CNF** (pas de script) : il appelle le programme lui-même,
  `vodka.exe run "<jeu>\game_scarlett_master.exe" --execute [--console series-s] [--stream-budget N] -- -skipToIIS`,
  et pose `LARP_GAME_DIR`, `LARP_DLSS_PATH`, `LARP_FSR_PATH`, `LARP_STREAMLINE_DIR` quand les dossiers existent.
- **Profil de données** autre que `data` : une copie du script du portage où seul le dossier de données change
  (`bin\launch-profile.ps1`).
- **Génération d'images** : `fg_backend` de `menu_style.ini` (NGX ou Streamline). Streamline demande les fichiers de
  NVIDIA ; s'ils manquent, le lanceur les télécharge chez NVIDIA (≈ 260 Mo) et vérifie leur signature.

## Options : MFG Unlocker et Intel XeSS

Aucun portage ne livre ces fichiers (leurs licences l'interdisent). Le lanceur les prend chez leur éditeur, sur
demande, et compare chaque fichier au SHA-256 que le script de VODKA fixe pour la même version.

- **MFG Unlocker 1.7.3** ([dashdogy/MFG-Unlocker](https://github.com/dashdogy/MFG-Unlocker), fichier non signé) :
  rangé dans `mfg\` à côté du programme du portage ; Streamline est téléchargé avec lui s'il manque.
  L'interrupteur écrit `mfg_unlocker` dans `menu_style.ini` pour LarpCity (son réglage F10 « MFG Unlocker ») ; pour
  VODKA il passe `LARP_MFG_UNLOCKER=<fichier>` au lancement. Sur RTX 40/50, LarpCity débloque lui-même 3x à 6x :
  l'interrupteur suffit, sans fichier. Sur RTX 20/30, LarpCity demande en plus OptiScaler, que le lanceur
  n'installe pas.
- **Intel XeSS 3.0.2** ([intel/xess](https://github.com/intel/xess)) : rangé dans `xess\` ; seul VODKA le lit
  (mise à l'échelle et génération d'images), LarpCity 1.3.0 non. Il se choisit ensuite dans Réglages.

## Téléchargements et mises à jour

- **LarpCity** : paquet complet de la dernière version stable, variante selon la carte (NVIDIA, AMD ; Intel Arc
  n'existe qu'en version de test). Mises à jour par le paquet « UPDATE », avec copie de secours, reprise après
  une coupure et retour à la version précédente.
- **VODKA** : `vodka-win64.zip` de la dernière version ; ses composants (Direct3D, DLSS, FSR, SDL3, Streamline) sont
  téléchargés par son propre script `scripts\get-runtimes.ps1`.
- **CNF** ne publie que son code source : rien à télécharger, un dossier déjà présent est détecté.
- Chaque archive vient de la page GitHub du projet et son SHA-256 est comparé à celui que GitHub publie.
- Une mise à jour automatique attend que le jeu soit fermé.

## Mise à jour du lanceur

Le lanceur se met à jour seul. À chaque ouverture il demande à GitHub la dernière version publiée de ce dépôt
(quatre secondes au plus : sans réseau il s'ouvre comme d'habitude). S'il y en a une plus récente, une petite fenêtre
s'affiche avant l'application : elle télécharge le nouvel exe, compare son SHA-256 à celui que GitHub publie, le met
à la place de l'ancien et le lance. Échap abandonne la mise à jour pour cette fois. Un échec (dossier en lecture
seule, coupure) laisse l'exe en place et s'inscrit dans `launcher.log`.

## Conseil selon la carte graphique

Tiré de la documentation des projets :

| Carte | Portage | Console | Génération d'images |
|---|---|---|---|
| GeForce RTX 50 | LarpCity NVIDIA (VODKA possible) | Series X dès 16 Go de mémoire vidéo, sinon Series S | DLSS 2x à 6x |
| GeForce RTX 40 | LarpCity NVIDIA (VODKA possible) | idem | DLSS 2x (3x à 6x avec MFG Unlocker) |
| RTX 20/30, GTX | LarpCity NVIDIA (VODKA : RTX seulement) | idem | FSR 2x ou MVFG |
| Radeon | LarpCity AMD | idem | FSR 2x ou MVFG |
| Intel Arc | LarpCity Arc (version de test) | idem | FSR 2x ou MVFG |

## Compiler

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1
```

Il faut le SDK .NET 9 (ou plus récent) et le dossier voisin `..\LeonidaSaveEditor\Format` : la lecture des
sauvegardes est celle de Leonida Save Editor, liée et non recopiée. La compilation intermédiaire (un exe entouré de
DLL) se fait dans `%TEMP%\LeonidaLauncher-build`, hors du projet : le seul exe à utiliser est celui de `dist`.

Contrôles, sans jeu : `dist\LeonidaLauncher.exe --self-test rapport.txt` (44 contrôles sur des dossiers jetables).
Avec `LEONIDA_TEST_PORT=<dossier d'un portage>`, réglages et sauvegardes sont essayés sur des copies de ses vrais
fichiers ; avec `LEONIDA_TEST_NET=1`, les portages, MFG Unlocker et XeSS sont réellement téléchargés, vérifiés et
installés dans un dossier jetable. `LEONIDA_APP_FOLDER=<dossier>` ouvre une seconde instance d'essai, avec ses
propres préférences ; `tools\cdp.js` la pilote et la capture par le port de débogage de WebView2.

## Publier une version

Monter `<Version>` dans `app\LeonidaLauncher.csproj`, puis :

```powershell
powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Notes "Ce qui change"
```

Le script compile, rejoue les contrôles, commite ce qui reste, pose l'étiquette `vX.Y.Z`, pousse, crée la version
sur GitHub avec l'exe et vérifie que le SHA-256 publié est bien celui du fichier. Les lanceurs déjà installés se
mettent à jour à leur ouverture suivante.

## Où il écrit

- `%LOCALAPPDATA%\LeonidaLauncher\` : ses préférences, son journal, les copies de secours.
- À côté de lui-même : `LeonidaLauncher.exe.new` puis `.old`, le temps d'une mise à jour.
- Dans le portage : seulement les fichiers de réglages modifiés, `game-dir.txt`, `bin\launch-profile.ps1`,
  les fichiers Streamline, `mfg\` et `xess\` si on les demande, et les fichiers d'une mise à jour.
- Sauvegardes : une sauvegarde désactivée va dans `saves-disabled\` à côté de `saves\`.

## Limites connues

- Intel Arc et les versions de test (`-rc`) ne se mettent pas à jour seules.
- Un LarpCity AMD installé hors du lanceur, avec des scripts différents de ceux d'origine, voit sa mise à jour
  suspendue plutôt qu'écrasée.
- MFG Unlocker et XeSS sont figés aux versions 1.7.3 et 3.0.2 ; OptiScaler n'est pas installé.
- Le réglage `mfg_unlocker` est lu dans le programme et la documentation de LarpCity ; il n'a pas été vu écrit par le jeu.
- La signature des fichiers Streamline est contrôlée par le nom du signataire (NVIDIA), pas par la chaîne complète.
- Un outil d'affichage greffé sur les jeux (RivaTuner, MSI Afterburner) peut faire planter le navigateur intégré
  au démarrage : le lanceur le relance seul, trois fois au plus.
- L'exe n'est pas signé : Windows peut demander confirmation au premier lancement, et sa mise à jour ne repose que
  sur le SHA-256 publié par GitHub.
- Les sauvegardes ne se suppriment pas depuis le lanceur.
- Les descriptions des réglages restent dans la langue du portage (anglais).

Le dessin de fond et l'icône sont originaux ; aucun contenu du jeu ni code des portages n'est embarqué.
