# État du projet

Mis à jour : 2026-12-09 (v1.1.0).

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

- Rien : v1.1.0 publiée et installée sur la machine de développement.
- v1.0.2 : usure de 0 % d'un pont USB qui ne remplit aucun compteur affichée comme absente.
- v1.0.3 : curseur « main » sur tout ce qui agit au clic (boutons, navigation, en-têtes de cartes, cases, interrupteurs,
  listes déroulantes), posé une fois sur les classes de base ; flèche gardée sur les barres de défilement et les
  contrôles désactivés.
- v1.0.4 :
  - messages de l'assistant administrateur jamais coupés : sorties et erreurs d'un outil Windows rapportées une à une,
    écriture des lignes sous verrou, ligne abîmée ignorée côté app au lieu d'arrêter l'optimisation ;
  - TRIM : la date de dernière optimisation tient compte du journal Windows (Defrag 258), donc d'un TRIM manuel ;
    la suggestion ne revient plus juste après.
- v1.0.5 :
  - molette : une zone qui ne peut plus défiler (page, liste arrivée au bout, champ de texte) passe la molette à la
    première zone parente qui le peut (règle globale) ; plus aucune page bloquée ;
  - plein écran : colonne de contenu limitée à 1240 px et centrée ;
  - titres des suggestions alignés, avec ou sans case à cocher.
- v1.1.0 (après critique par deux autres modèles et recherche sur les outils de référence) :
  - menu regroupé en sections (Performance, Stockage, Système) ; « Couverture » devient « Fiabilité des données » ;
  - page Processus : tri processeur ou mémoire, rafraîchie seulement quand elle est affichée, priorité, arrêt au clic
    (opération `process.stop` en liste blanche, nom vérifié avec le numéro, processus vitaux et Vigie refusés) ;
  - page Espace disque : volumes, poids des dossiers, plus gros fichiers, ouverture dans l'Explorateur (lecture seule) ;
  - tableau de bord : six courbes d'une minute (température comprise) avec minimum et maximum, score expliqué au survol,
    domaines non évalués masqués au lieu d'une jauge vide ;
  - Optimiser : « Rien à corriger automatiquement » quand c'est le cas, programmes au démarrage réunis en une carte ;
  - Démarrage : chemins complets au survol, entrées qui ne lancent rien masquées ;
  - Matériel : couverture en pastille de couleur, source et fiabilité au survol ;
  - diagnostic : les plantages de Vigie lui-même ne sont plus présentés comme un problème du PC.

## À vérifier (installation réelle, demande l'UAC)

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

Dérouler le reste de la liste « À vérifier » (refus d'UAC, hors ligne, désinstallation), puis publier la version suivante.
