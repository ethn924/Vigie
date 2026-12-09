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
