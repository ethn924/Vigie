# État du projet

Mis à jour : 2026-12-09 (v1.6.0).

## Fait et testé

- Cœur transactions (inspection, sauvegarde, application, vérification, retour arrière, simulation, journal, défaire).
- Collecteurs matériel et système (inventaire avec source et couverture, journaux, sécurité, démarrage, jeux, réseau).
- 18 opérations en liste blanche, élévation ponctuelle par `Vigie.Elevated` (UAC par transaction).
- Moteur de recommandation, scores de santé, parcours « Optimiser » en 9 étapes.
- App WPF : 16 pages, mises à jour vérifiées par SHA-256, export masqué.
- Service Windows en lecture seule (LibreHardwareMonitor, SMART, démarrages).
- Benchmarks processeur, mémoire, stockage (DiskSpd téléchargé à la demande), images par seconde (PresentMon).
- Release : `build/build-release.ps1` produit `artifacts/Vigie-Setup-x.y.z.exe` (autonome) et `SHA256SUMS.txt`.
- v1.0.1 : mise à niveau silencieuse, compteurs de fiabilité des disques, message explicite quand le journal de
  démarrage est vide (service DPS désactivé) au lieu d'une liste vide ; une fenêtre Vigie ouverte est fermée par
  l'installateur au lieu d'annuler l'installation.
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
- v1.2.0 (après un second tour d'avis de deux autres modèles et une recherche sur les outils de migration) :
  - page « Nouveau PC » : profil de ce PC (22 réglages Windows en liste blanche, plan d'alimentation, réglages de jeu,
    préférences GPU, programmes coupés au démarrage, applications winget, réglages de Vigie), comparaison avec le PC
    qui l'ouvre, application des réglages cochés, installation des applications cochées une par une, liste
    « à faire vous-même » (applications par défaut, Wi-Fi, fichiers, pilotes, programmes hors catalogue) ;
  - opérations `windows.setPreference` et `apps.install` (pilotes refusés, une transaction par application) ;
  - Processus : recherche par nom, éditeur ou PID ; le changement de priorité vérifie que le numéro désigne toujours
    le même programme, au moment d'appliquer comme au moment de défaire ; masque d'affinité borné aux cœurs présents ;
  - Nettoyage : la vérification relit le dossier au lieu d'annoncer un succès sans contrôle.
- v1.3.0 : icône dans la zone de notification (ouvrir, quitter, état au survol) ; alertes toutes les 30 secondes
  (températures, mémoire, espace libre, santé des disques), une fois par problème, seuils dans Paramètres, alerte de
  test, liste des alertes de la session ; la croix garde Vigie en veille ; lancement avec Windows en option
  (`vigie.setAutostart`, réduit, sans analyse) ; un clic sur une alerte ouvre la page concernée.
- v1.4.0 : refonte visuelle (fond propre, surfaces, typographie, transitions, courbes, tuiles avec icônes, menu
  aligné) ; processeur bridé sous charge (tableau de bord et alerte) ; désinstallation par winget depuis la liste des
  applications (`apps.uninstall`) ; bilan automatique hebdomadaire quand le PC est calme.
- v1.5.0 : refonte visuelle v2 (fond à trois lueurs, surfaces en verre, chiffres en Bahnschrift, jauges en dégradé
  avec halo, marque dans la barre de titre, titres de groupe du menu visibles à nouveau) ; page **Mises à jour**
  (`apps.upgrade` : tout ou une par une, chacune indépendante, défaire réinstalle la version d'avant ; pilotes à part) ;
  fichier d'hibernation récupérable depuis Espace disque (`power.setHibernation`, administrateur, réversible) ; durée
  d'allumage et redémarrage en attente sur le tableau de bord ; mises à jour comptées dans le bilan hebdomadaire.
- v1.6.0 : applications préinstallées superflues (liste blanche de 33 entrées, `apps.removePreinstalled`, pour le
  compte courant, défaire réinstalle depuis les fichiers gardés par Windows, sinon lien Microsoft Store) dans
  Démarrage et applications ; le profil « Nouveau PC » note celles gardées et propose de retirer les autres.

## En cours

- Rien : v1.6.0 en publication.

## À vérifier (installation réelle, demande l'UAC)

- Refus d'UAC sur une action d'administration.
- Fonctionnement hors ligne (pas de mise à jour, DiskSpd indisponible proprement, winget absent proprement).
- Désinstallation : service supprimé, fichiers retirés, question sur les données.
- Bouton « Installer la mise à jour » de l'app.
- Mise à jour réelle d'une application par winget, et retour à la version d'avant (testés en simulation seulement).
- Retrait réel d'une application préinstallée et sa réinstallation depuis ses fichiers (testés en simulation seulement).
- Hibernation réellement coupée puis réactivée (testée en simulation seulement).
- Notification réellement affichée par Windows (lancement réduit vérifié sans écran : processus actif, aucune erreur).
- « Nouveau PC » sur un second PC réel : installation réelle d'applications par winget (testée en simulation seulement).

## Limites connues

- Installateur non signé : SmartScreen avertit au premier lancement.
- Interface en anglais partielle (menus et termes communs) ; pages en français.
- Exécutable d'un jeu Steam deviné (plus gros programme du dossier), marqué « probable ».
- PresentMon exige l'UAC à chaque mesure d'images par seconde.
- Certains réglages de la barre des tâches et de l'Explorateur n'apparaissent qu'à la prochaine ouverture de session.

## Prochaine action

Essayer « Nouveau PC » de bout en bout sur un second PC, puis dérouler le reste de la liste « À vérifier ».
