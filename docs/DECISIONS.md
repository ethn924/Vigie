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
