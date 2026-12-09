# Décisions d'architecture

Format : date — décision — raison — conséquence.

- 2026-12-06 — **C# .NET 10 + WPF (+ WPF-UI)**. Accès natif WMI/compteurs/ETW/P-Invoke, LibreHardwareMonitor est en .NET,
  publication autonome simple, tests faciles. WinUI 3 écarté (déploiement non packagé fragile), Electron écarté (poids).
- 2026-12-06 — **Trois processus** : App (utilisateur), Service (LocalSystem, lecture seule), Elevated (UAC par
  transaction). Les capteurs CPU exigent un pilote et donc des droits élevés en continu ; les écritures restent
  soumises au consentement UAC explicite, jamais au service.
- 2026-12-06 — **Requête Elevated passée en argument** (base64, signée par un nonce de session), pas par fichier :
  évite la substitution du fichier entre le consentement UAC et la lecture.
- 2026-12-06 — **PawnIO téléchargé à l'installation** depuis le GitHub officiel avec SHA-256 épinglé, case décochable :
  le paquet PawnIO.Setup n'a pas de licence de redistribution.
- 2026-12-06 — **PresentMon redistribué** (MIT, licence jointe). **DiskSpd non redistribué** : le code source est MIT mais
  le binaire publié par Microsoft est sous licence d'utilisation sans droit de redistribution ; l'app le télécharge depuis la
  publication officielle à la première mesure de stockage, avec accord de l'utilisateur et SHA-256 épinglé.
- 2026-12-06 — **Installateur non signé** : pas de certificat de signature de code ; jamais de faux certificat. SmartScreen
  avertit au premier lancement, documenté dans le README. Mises à jour : empreinte SHA-256 publiée avec chaque version.
- 2026-12-06 — **Publication autonome** (runtime .NET inclus) des trois programmes dans un seul dossier : rien à installer
  à part, au prix d'un installateur plus lourd.
- 2026-12-06 — **Pas de Spec Kit** (choix du mainteneur) : 4 fichiers de suivi suffisent.
- 2026-12-06 — **Dépôt GitHub public**, commits signés de l'adresse noreply GitHub ; inventaire perso hors dépôt.
- 2026-12-06 — **Matériel CPU/GPU/RAM/Stockage en onglets de « Matériel »** plutôt qu'entrées séparées de navigation.

## 2026-12-09 — Arrêt de processus au clic (`process.stop`)

La mission interdit l'arrêt automatique de processus, pas l'arrêt demandé par l'utilisateur. L'opération est en liste
blanche avec le cycle complet ; elle est irréversible (un programme arrêté ne se relance pas tout seul), demande une
confirmation, transporte le nom avec le numéro (un numéro réutilisé par un autre programme est refusé), refuse les
processus vitaux de Windows et Vigie lui-même, et demande d'abord au programme de se fermer normalement.

## 2026-12-09 — Espace disque en lecture seule

L'analyseur mesure et ouvre l'Explorateur ; il ne supprime rien. Supprimer des fichiers personnels choisis à la main
n'entre pas dans la liste blanche : l'utilisateur garde la main, avec la corbeille de Windows.

## 2026-12-09 — « Nouveau PC » : profil de réglages et applications winget

Objectif du mainteneur : retrouver ses réglages sur un PC neuf avec Vigie seulement.
- Profil JSON versionné (`vigie-profile`, version 1), écrit par l'utilisateur où il veut. Aucun numéro de série, MAC,
  nom de machine ni nom de compte ; les chemins sont écrits relativement aux dossiers de l'utilisateur (`%LOCALAPPDATA%`…).
- Réglages Windows : liste blanche fixe de 22 réglages par utilisateur (`windows.setPreference`), chacun avec ses valeurs
  autorisées ; « absent » veut dire « défaut de Windows » et se rétablit en supprimant la valeur. Windows est prévenu
  (`WM_SETTINGCHANGE`, `SystemParametersInfo`) pour que le changement se voie sans fermer la session.
- Applications : `winget` à son emplacement fixe, identifiant exact, source `winget` seulement (`apps.install`), une
  transaction par application pour qu'un échec ne défasse pas les autres ; défaire = désinstaller. Les paquets de pilote
  sont refusés (nom ou identifiant) : la règle « jamais d'installation de pilote » reste entière.
- Exclus volontairement : Wi-Fi (`netsh wlan export key=clear` écrirait les mots de passe en clair), applications par
  défaut (protégées par Windows), fond d'écran (chemin personnel), fichiers (OneDrive, sauvegarde Windows) : la page
  renvoie vers les bons écrans de Windows.

## 2026-12-09 — Alertes en zone de notification

- Icône par `System.Windows.Forms.NotifyIcon` (fourni par .NET, aucune dépendance de plus) ; ses espaces de noms ne
  sont pas importés globalement pour éviter les conflits avec WPF.
- Les alertes viennent de l'app, pas du service : le service tourne en session 0 et ne peut rien afficher ; il reste
  en lecture seule et fournit les mesures (températures, SMART).
- Une alerte exige une mesure réelle ; température et mémoire doivent durer plusieurs mesures ; chaque problème est
  annoncé une fois par délai (1 h, 12 h pour l'espace disque, 24 h pour la santé des disques).
- Fermer la fenêtre garde Vigie dans la zone de notification (réglable, expliqué à la première fois).
- Lancement avec Windows : opération en liste blanche `vigie.setAutostart` (entrée Run de l'utilisateur, seul
  Vigie.exe suivi de `--tray`), journalisée et défaisable ; désactivée par défaut, Vigie déconseillant lui-même les
  programmes au démarrage inutiles.

## 2026-12-09 — Refonte visuelle et v1.4.0

- Identité propre au lieu du Mica (teinté par le fond d'écran) : encre bleu nuit avec une lueur sarcelle, surfaces en
  couches de blanc translucide, bordure qui vire au sarcelle au survol, titres en Segoe UI Variable Display avec un
  dégradé blanc vers sarcelle, transitions de page en fondu glissé. Tout passe par les styles partagés : chaque page
  change sans être réécrite.
- Courbes : l'axe du temps reste honnête (la dernière minute, valeur récente à droite) ; quadrillage, dégradé et point
  sur la dernière mesure.
- Désinstallation (`apps.uninstall`) seulement pour les applications que winget reconnaît, jamais les composants
  partagés (runtimes Visual C++, .NET, WebView2, Edge…) ni les pilotes ; défaire réinstalle depuis winget.
- Bridage : compteur Windows « % Performance Limit » ; signalé seulement sous charge (au repos, une limite est le plan
  d'alimentation qui économise).

## 2026-12-09 — v1.5.0 : refonte v2, mises à jour, hibernation

- Chiffres en Bahnschrift (police DIN livrée avec Windows) : aspect d'instrument sans télécharger de police ; le texte
  reste en Segoe UI Variable. Aucune police tierce embarquée.
- Un style implicite sans `BasedOn` remplace tout le gabarit WPF UI : c'est ce qui masquait les titres de groupe du
  menu. Règle : tout style implicite sur un contrôle WPF UI part de son style par défaut.
- Marque dans la barre de titre plutôt qu'en tête du menu : le menu tient en entier à la taille par défaut.
- Mises à jour : `winget upgrade` lu par la droite de chaque ligne (indépendant de la langue et des largeurs) ; fins de
  ligne Windows gérées. Chaque application est une transaction à part, pour qu'un échec n'en défasse pas d'autres.
  Défaire réinstalle la version exacte d'avant ; une version seulement bornée (« < 14.1 ») n'est jamais devinée.
- Hibernation : proposée avec ses vrais effets (démarrage rapide et veille hybride coupés, déconseillé sur portable).

## 2026-12-09 — v1.6.0 : applications préinstallées

- Liste blanche fermée (`PreinstalledApps`) : seulement des extras (actualités, astuces, jeux ajoutés, Cortana, Skype,
  Widgets…). Jamais le Store, le programme d'installation, Photos, Calculatrice, Bloc-notes, Terminal, Paint, Capture
  d'écran, l'application et la surcouche Xbox (les jeux en ont besoin), les codecs, les langues, ni une application
  de pilote. Spotify, WhatsApp ou Netflix ne sont pas listés : souvent installés exprès.
- Retrait pour le compte courant (`Remove-AppxPackage`), sans droits administrateur. Trois commandes PowerShell
  figées ; seuls un nom complet de paquet (motif strict) et un chemin de manifeste sous `WindowsApps` y entrent.
- Défaire : `Add-AppxPackage -Register` depuis les fichiers que Windows garde pour les applications qu'il livre ;
  s'ils ont disparu, le message donne le lien Microsoft Store de l'application.
- Nouveau PC : le profil garde la liste des extras encore présents ; sur le nouveau PC, les autres sont proposés au
  retrait avec la mention « absente de votre ancien PC ». Un ancien profil sans cette liste ne propose rien.
