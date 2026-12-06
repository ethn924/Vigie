# État du projet

Mis à jour : 2026-12-06.

## Fait et testé

- Cœur transactions (inspection, sauvegarde, application, vérification, retour arrière, simulation, journal, défaire).
- Collecteurs matériel et système (inventaire avec source et couverture, journaux, sécurité, démarrage, jeux, réseau).
- 13 opérations en liste blanche, élévation ponctuelle par `Vigie.Elevated` (UAC par transaction).
- Moteur de recommandation, scores de santé, parcours « Optimiser » en 9 étapes.
- App WPF : 13 pages, mises à jour vérifiées par SHA-256, export masqué.
- Service Windows en lecture seule (LibreHardwareMonitor, SMART, démarrages) : testé en console.
- Benchmarks CPU, mémoire, stockage (DiskSpd téléchargé à la demande), images par seconde (PresentMon).
- Release : `build/build-release.ps1` produit `artifacts/Vigie-Setup-1.0.0.exe` (47 Mo, autonome) et `SHA256SUMS.txt`.

## En cours

- Étape 11 : dépôt GitHub public `ethn924/Vigie`, publication v1.0.0 (installateur + SHA256SUMS.txt).

## À vérifier (installation réelle, demande l'UAC)

- Installation : service créé et démarré en LocalSystem, raccourcis Bureau et Démarrer, case PawnIO.
- Service en LocalSystem : compteurs de fiabilité des disques et journal de démarrage lisibles.
- Premier lancement sans droits administrateur ; action d'administration (UAC) ; refus d'UAC.
- Fonctionnement hors ligne (pas de mise à jour, DiskSpd indisponible proprement).
- Désinstallation : service supprimé, fichiers retirés, question sur les données.
- Mise à jour depuis la v1.0.0 vers une version suivante (à faire à la prochaine publication).

## Limites connues

- Installateur non signé : SmartScreen avertit au premier lancement.
- Interface en anglais partielle (menus et termes communs) ; pages en français.
- Exécutable d'un jeu Steam deviné (plus gros programme du dossier), marqué « probable ».
- PresentMon exige l'UAC à chaque mesure d'images par seconde.

## Prochaine action

Créer le dépôt public, pousser, publier la v1.0.0 avec `artifacts/Vigie-Setup-1.0.0.exe` et `artifacts/SHA256SUMS.txt`,
puis installer sur la machine de développement et dérouler la liste « À vérifier ».
