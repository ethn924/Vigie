# Tests

## Automatiques

`dotnet test Vigie.slnx -v q` (tout) ; `--filter "Category!=Machine"` pour les tests sans effet sur la machine.

| Projet | Contenu |
|---|---|
| `Vigie.Core.Tests` (25) | Transactions : application, vérification, retour arrière en ordre inverse, annulation, simulation, journal, défaire un élément précis d'une transaction. |
| `Vigie.Platform.Tests` (Category=Machine) | Collecteurs réels (inventaire, journaux, sécurité, processus), moteur sur l'analyse réelle de la machine, opérations en aller-retour réel (préférence GPU, démarrage, priorité de processus), DiskSpd réel sur le lecteur système. |
| `Vigie.Platform.Tests` (unitaires) | Liste blanche des 13 opérations, refus (processus critiques, défrag SSD, chemins hors zone), 15 règles du moteur sur instantanés synthétiques, statistiques des benchmarks (marge à 95 %, verdicts), lecture des rapports DiskSpd et PresentMon, validation des noms de processus, détection de l'exécutable d'un jeu. |

## Vérifications manuelles faites

- Interface : les 13 pages rendues hors écran (`Vigie.exe --capture <dossier>`, build Debug) sans erreur ; captures
  relues (tableau de bord, optimiser, démarrage, jeu, maintenance, benchmarks).
- Service en console (utilisateur standard) : commandes `info`, `sensors` (LibreHardwareMonitor), `disks`, `boots`
  répondent ; commande inconnue refusée. Sans droits système, les compteurs de fiabilité et le journal de démarrage
  sont signalés indisponibles (comportement attendu).
- Simulation complète du plan d'optimisation sur la machine de développement : Windows inchangé.

## Restant à vérifier sur une installation réelle

Voir `docs/ETAT.md`, section « À vérifier ».
