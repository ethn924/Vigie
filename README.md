# Vigie

Suite de diagnostic, de surveillance, d'optimisation et de maintenance pour Windows 10 et 11 (64 bits).

Vigie mesure avant de proposer, explique chaque changement, le sauvegarde et peut le défaire. Quand il n'y a rien d'utile
à faire, il le dit : « Aucune optimisation supplémentaire pertinente détectée ».

## Installer

1. Ouvrez la page [Releases](https://github.com/ethn924/Vigie/releases) et téléchargez `Vigie-Setup-x.y.z.exe`.
2. Lancez-le. Windows SmartScreen peut afficher « Windows a protégé votre ordinateur » : l'installateur n'est pas signé
   par un certificat payant. Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**.
3. L'installateur pose Vigie, ses raccourcis (Bureau et menu Démarrer) et le service Vigie (lecture seule des capteurs).
   La case **PawnIO** (cochée ou non, au choix) installe le pilote signé qui donne accès aux températures de la carte mère
   et du processeur ; il est téléchargé depuis sa page officielle et son empreinte SHA-256 est vérifiée.

Tout est inclus (runtime .NET compris) : rien d'autre à installer. Vérification facultative de l'installateur :

```powershell
Get-FileHash .\Vigie-Setup-1.0.0.exe -Algorithm SHA256
```

Le résultat doit être identique à la ligne de `SHA256SUMS.txt` publiée avec la version.

Désinstallation : Paramètres Windows > Applications > Vigie. Le service et les fichiers sont retirés ; Vigie demande si vos
réglages et votre historique doivent être supprimés aussi. PawnIO reste installé (d'autres logiciels peuvent s'en servir) ;
il se désinstalle à part.

## Ce que fait Vigie

- **Tableau de bord temps réel** : courbes de la dernière minute (processeur, carte graphique, mémoire, températures,
  disque, réseau) avec minimum et maximum, score de santé par domaine expliqué au survol (chaque point retiré et pourquoi).
- **Optimiser mon PC au maximum** : diagnostic, détection, évaluation, plan, présentation, préparation, exécution,
  vérification, bilan. Les corrections sûres sont pré-cochées ; le reste est à examiner, avec le gain attendu, le risque et
  la manière de revenir en arrière. Point de restauration avant tout changement système.
- **Nouveau PC** : sur l'ancien PC, Vigie écrit un profil (thème, barre des tâches, Explorateur, souris, clavier,
  confidentialité, plan d'alimentation, réglages de jeu, programmes coupés au démarrage, liste des applications). Sur le
  nouveau, Vigie compare le profil avec le PC, ne propose que ce qui diffère et installe les applications cochées une par
  une depuis le catalogue officiel winget. Le profil ne contient ni mot de passe, ni numéro de série, ni nom de compte ;
  les pilotes ne sont jamais installés ; chaque changement se défait depuis l'Historique.
- **Matériel** : inventaire détaillé, avec pour chaque valeur sa source, sa fiabilité et sa couverture (détectée,
  partielle, non disponible, non prise en charge, erreur). Aucune valeur n'est inventée.
- **Diagnostic** : écrans bleus expliqués, réinitialisations du pilote graphique, erreurs disque, périphériques en
  défaut, durées de démarrage.
- **Processus** : ce qui tourne, avec recherche, trié par processeur ou mémoire, rafraîchi en continu ; priorité, et arrêt d'un processus
  choisi par vous après confirmation (fermeture normale d'abord). Les processus vitaux de Windows et Vigie sont refusés.
- **Démarrage et applications** : programmes au démarrage (désactivables, réactivables), services tiers, applications
  installées avec désinstallation par winget (composants partagés et pilotes refusés ; défaire = réinstaller), suites
  « d'optimisation » qui se contredisent.
- **Espace disque** : fichier d'hibernation récupérable sur un PC fixe (souvent plus de 10 Go), remplissage de chaque disque, poids de chaque dossier, plus gros fichiers, ouverture dans
  l'Explorateur. Lecture seule : Vigie mesure, vous décidez quoi supprimer.
- **Applications préinstallées** : retrait, pour votre compte, des extras ajoutés par Windows (actualités, astuces,
  jeux, Cortana, Widgets…) sur une liste fermée ; réversible. « Nouveau PC » refait sur le nouveau PC les retraits de l'ancien.
- **Mises à jour** : toutes les applications à jour depuis un seul endroit (winget), une par une ou en un clic,
  chacune réversible vers sa version d'avant ; les pilotes restent à part.
- **Jeu** : Mode Jeu, planification GPU matérielle, enregistrement en arrière-plan, préférence GPU par jeu.
- **Réseau** : latence, gigue et pertes vers la box et Internet, temps de réponse DNS.
- **Maintenance** : TRIM des SSD, défragmentation des disques durs seulement, santé SMART, SFC, DISM, CHKDSK, nettoyage
  d'emplacements sûrs avec aperçu, point de restauration.
- **Sécurité** : état de l'antivirus, du pare-feu, de Secure Boot, du TPM, de BitLocker, de Windows Update.
- **Benchmarks avant/après** : processeur, mémoire, stockage (Microsoft DiskSpd), images par seconde (Intel PresentMon),
  avec marge d'erreur ; Vigie ne parle d'amélioration que si l'écart dépasse le bruit de mesure.
- **Alertes en arrière-plan** : icône dans la zone de notification ; toutes les 30 secondes, Vigie vérifie les
  températures (processeur, carte graphique, disques), la mémoire, l'espace libre et la santé des disques, et prévient
  une fois par problème, avec la mesure et sa source. Seuils réglables. Lancement avec Windows en option (réduit,
  sans analyse). Aucune alerte sans mesure réelle. Processeur bridé sous charge (compteur Windows « limite de
  performance ») signalé. Bilan automatique chaque semaine, quand le PC est calme : Vigie dit ce qu'il a trouvé, sans
  rien changer.
- **Historique** : chaque changement est journalisé et peut être défait. Export HTML, JSON et CSV, données sensibles masquées.

## Ce que Vigie refuse de faire

Pas de « nettoyeur de RAM », pas de défragmentation de SSD, pas de nettoyeur de registre, pas de désactivation de
Defender, du pare-feu, de Windows Update ou des protections, pas de réglages TCP « miracles ». Jamais de mise à jour
de BIOS, d'installation de pilote, de tension ou d'overclocking automatiques, jamais d'arrêt de processus de lui-même
(seulement celui que vous choisissez, après confirmation).
Ces refus sont expliqués dans la page Sécurité.

## Architecture

| Programme | Droits | Rôle |
|---|---|---|
| `Vigie.exe` | utilisateur | Interface (WPF, .NET 10). |
| `Vigie.Service.exe` | service LocalSystem | Lecture seule : capteurs (LibreHardwareMonitor), SMART, journaux de démarrage. |
| `Vigie.Elevated.exe` | administrateur, à la demande (UAC) | Exécute une transaction validée : opérations en liste blanche, arguments vérifiés, aucune commande libre. |

Chaque opération suit le cycle inspection, sauvegarde, application, vérification, et revient en arrière en cas d'échec.
Le mode simulation montre ce qui changerait sans rien modifier.

## Compiler

Prérequis : SDK .NET 10, Inno Setup 6 (pour l'installateur).

```powershell
dotnet build Vigie.slnx -c Debug -v q
dotnet test Vigie.slnx -v q --filter "Category!=Machine"
powershell -ExecutionPolicy Bypass -File build/build-release.ps1
```

`build/fetch-deps.ps1` télécharge PresentMon et DiskSpd depuis leurs pages officielles, empreintes SHA-256 épinglées.

## Licences

Vigie : licence MIT (`LICENSE`). Composants tiers : voir `installer/licenses/THIRD-PARTY-NOTICES.txt`.
