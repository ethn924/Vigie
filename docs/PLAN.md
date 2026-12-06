# Vigie — plan de référence

## Vision
Vigie : centre de contrôle local d'un PC Windows. Il mesure, explique, recommande et n'agit que sur preuve.
Trois promesses : **aucune donnée inventée** (chaque valeur a une source, une fiabilité, ou est marquée non disponible),
**aucune action sans retour arrière** (ou signalée irréversible), **aucune optimisation sans bénéfice démontrable**.
Gratuit, sans compte, sans télémétrie, sans pub. Français par défaut, i18n prête. Public sur GitHub, installable chez un ami.

## Machine de référence
Inventaire détaillé de la machine de dev : `docs/local/MACHINE.md` (non versionné, dépôt public).
L'application ne suppose aucun matériel : tout est détecté à l'exécution.

## Architecture
```
Vigie.App (WPF, utilisateur standard)  ──pipe nommé, lecture seule──►  Vigie.Service (LocalSystem)
   │  lecture directe sans admin : WMI, compteurs perf, NVML,           capteurs LibreHardwareMonitor (+PawnIO),
   │  registre, journaux, NetworkInformation                            SMART, TPM/BitLocker, PresentMon (ETW)
   │
   └─UAC ponctuelle─► Vigie.Elevated.exe : exécute une transaction d'opérations en liste blanche,
                      requête passée en argument (pas de fichier modifiable), progression via pipe privé.
```
Projets : `Vigie.Core` (modèles, couverture, scores, moteur de recommandation, contrats d'opération, journal —
sans dépendance Windows), `Vigie.Collectors` (lecture seule), `Vigie.Operations` (écritures, chacune avec
Inspect / Plan / Backup / Apply / Verify / Rollback / Simulate), `Vigie.Service`, `Vigie.Elevated`, `Vigie.App`,
tests xUnit. Lecture et écriture séparées par projet. Un fournisseur qui échoue = couverture « Erreur de lecture »,
jamais un crash.

## Technologies retenues
| Besoin | Choix | Alternatives écartées |
|---|---|---|
| Langage/UI | C# .NET 10 + WPF, thème WPF-UI 4.3 (MIT, Mica, sombre) | WinUI 3 (déploiement non packagé fragile, tests UI durs), Electron (150 Mo RAM : contraire à « léger »), Tauri (Rust absent, accès matériel pauvre), Qt/C++ (vitesse de dev) |
| MVVM | CommunityToolkit.Mvvm 8.4 (MIT) | — |
| Graphes | Sparklines maison (StreamGeometry, zéro dépendance) ; ScottPlot 5 (MIT) pour historiques/benchs | LiveCharts2 (plus lourd en temps réel) |
| Capteurs | LibreHardwareMonitorLib 0.9.6 (MPL-2.0) + pilote PawnIO (signé, remplace WinRing0 vulnérable) | WinRing0 (signalé par Defender), HWiNFO SDK (propriétaire) |
| GPU NVIDIA | NVML (nvml.dll fournie par le pilote, sans admin) | NVAPI seul |
| Historique | SQLite (Microsoft.Data.Sqlite, MIT), agrégats par minute, rétention réglable | fichiers CSV |
| Stockage bench | DiskSpd 2.3 (Microsoft, MIT) | CrystalDiskMark (non redistribuable en CLI) |
| FPS/frametime | PresentMon 2.6.1 (Intel, MIT, ETW, sans injection, compatible anti-cheat) | injection d'overlay (exclu) |
| CPU bench | 7-Zip intégré `7z b` si présent + charge thermique Vigie (pas de score maison présenté comme référence) | Cinebench (non redistribuable : détecté et lancé s'il est installé) |
| Installateur | Inno Setup 6.7 : machine, service, raccourcis Bureau + Démarrer, désinstallation, case PawnIO | MSIX (service et pilote compliqués), Velopack (pas de service) |
| Mises à jour | GitHub Releases + manifeste SHA-256, installateur vérifié avant lancement | mise à jour silencieuse (exclue) |
| Rapports | HTML autonome + JSON + CSV ; PDF via impression HTML | QuestPDF (licence commerciale au-delà d'un seuil) |

## Modules (navigation)
Dashboard · Optimisation · Matériel (CPU, GPU, RAM, carte mère, stockage, périphériques, couverture) ·
Performances (benchmarks, avant/après) · Pilotes & firmwares · Windows · Réseau · Refroidissement · Gaming ·
Diagnostic · Sécurité · Applications · Historique · Paramètres.
CPU/GPU/RAM/Stockage sont des onglets de « Matériel » plutôt que 4 entrées : navigation plus courte, même profondeur.

## Opérations en liste blanche (v1)
Plan d'alimentation (Windows intégré, sauvegarde du GUID précédent) · applications au démarrage (StartupApproved,
comme le Gestionnaire des tâches) · préférence GPU par application · ReTrim SSD / optimisation HDD · nettoyage des
fichiers temporaires avec aperçu (irréversible signalé) · point de restauration · SFC / DISM (ScanHealth puis
RestoreHealth) · CHKDSK /scan (lecture) · Game Mode / HAGS (évalués, redémarrage signalé) · priorité/affinité de
processus (non persistante) · vidage cache DNS. Rien d'autre ne peut s'exécuter : pas de commande libre.

## Ce qui n'est pas garanti
Températures CPU et ventilateurs : seulement avec PawnIO. Timings RAM détaillés : non exposés par les API publiques
(ZenTimings lit le SMU, non intégré). PBO/Curve Optimizer : lecture partielle au mieux, réglage uniquement via BIOS
ou Ryzen Master (redirection). Télémétrie d'alimentation PSU : aucune sans PSU numérique. SMART des disques USB :
dépend du pont USB. Pilotes : comparaison automatique fiable seulement pour NVIDIA ; AMD chipset et BIOS ASUS via
API publiques des sites constructeurs, sinon lien officiel. Pilotage des ventilateurs : phase avancée, retour au
contrôle BIOS garanti à la fermeture ou en cas d'erreur.

## Risques
Pilote noyau (PawnIO) : installé seulement avec consentement. Service LocalSystem : protocole lecture seule, ACL du
pipe, aucune écriture possible par ce canal. Opérations admin : UAC par transaction, arguments validés, journal.
Binaire non signé (pas de certificat) : avertissement SmartScreen documenté, jamais de faux certificat.

## Roadmap et critères de validation
1. **Socle** — solution, Core, collecteurs sans admin, couverture. ✔ quand l'inventaire réel s'affiche avec source et
   statut pour chaque champ, tests unitaires verts.
2. **Opérations** — moteur transactionnel, journal, sauvegarde, rollback, simulation, Elevated. ✔ quand chaque
   opération passe apply → verify → rollback → état initial identique, en réel et en simulation.
3. **UI** — shell, dashboard temps réel, modules. ✔ quand chaque bouton a un effet vérifié, aucune donnée factice.
4. **Service + capteurs** — LHM/PawnIO, SMART, PresentMon. ✔ températures CPU réelles après installation.
5. **Recommandations + Optimiser** — 9 étapes, catégories séparées, « rien à optimiser » possible. ✔ sur ce PC.
6. **Benchmarks, historique, régressions, rapports.**
7. **Installateur, mises à jour, release GitHub publique.** ✔ install → lancement hors IDE → désinstallation propre.
