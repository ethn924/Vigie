# État du projet

Mis à jour : 2026-12-06 (v1.0.1).

## Fait et testé

- Cœur transactions (inspection, sauvegarde, application, vérification, retour arrière, simulation, journal, défaire).
- Collecteurs matériel et système (inventaire avec source et couverture, journaux, sécurité, démarrage, jeux, réseau).
- 13 opérations en liste blanche, élévation ponctuelle par `Vigie.Elevated` (UAC par transaction).
- Moteur de recommandation, scores de santé, parcours « Optimiser » en 9 étapes.
- App WPF : 13 pages, mises à jour vérifiées par SHA-256, export masqué.
- Service Windows en lecture seule (LibreHardwareMonitor, SMART, démarrages) : testé en console.
- Benchmarks CPU, mémoire, stockage (DiskSpd téléchargé à la demande), images par seconde (PresentMon).
- Release : `build/build-release.ps1` produit `artifacts/Vigie-Setup-x.y.z.exe` (47 Mo, autonome) et `SHA256SUMS.txt`.
-## En cours

- Publication v1.0.1 et mise à niveau 1.0.0 vers 1.0.1 sur la machine de développement.

## À vérifier (installation réelle, demande l'UAC)

- Mise à niveau 1.0.0 vers 1.0.1 : service arrêté puis redémarré, réglages conservés.
- Compteurs de fiabilité Windows via le service (heures, erreurs) après la 1.0.1.
- Refus d'UAC sur une action d'administration.
- Fonctionnement hors ligne (pas de mise à jour, DiskSpd indisponible proprement).
- Désinstallation : service supprimé, fichiers retirés, question sur les données.
- Bouton « Installer la mise à jour » de l'app (à la prochaine publication après la 1.0.1).

 désactivé) au lieu d'une liste vide ;
  - installateur : une fenêtre Vigie ouverte est fermée au lieu d'annuler l'installation.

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

Publier la v1.0.1, mettre à niveau la machine de développement, relire le canal du service (compteurs de fiabilité),
puis dérouler le reste de la liste « À vérifier ».
