# Tests

## Automatiques

`dotnet test Vigie.slnx -v q` (tout) ; `--filter "Category!=Machine"` pour les tests sans effet sur la machine.

| Projet | Contenu |
|---|---|
| `Vigie.Platform.Tests` (applications préinstallées) | Essentiels et paquets inconnus refusés (Store, Photos, Calculatrice, Xbox, codecs, pilotes, Spotify…), extras acceptés, chaque entrée avec libellé et raison, motif strict du nom complet (refus d'une injection), profil : extras absents de l'ancien PC proposés au retrait et rien d'autre, ancien profil sans liste ne propose rien. Sur la machine : vraie liste du Store lue, retrait simulé puis défait. |
| `Vigie.Platform.Tests` (mises à jour, hibernation) | Lecture de `winget upgrade` (français, version bornée, colonne source, fins de ligne Windows, rien d'inventé depuis un message), version installée, versions exactes seules redemandées, refus des outils de pilotes, refus de défaire vers une version bornée, paramètre on/off validé. Sur la machine : vraie liste winget lue, mise à jour simulée puis défaite (version d'avant), hibernation basculée en simulation puis rétablie. |
| `Vigie.Platform.Tests` (profil « Nouveau PC ») | Format du profil (aller-retour, refus d'un autre fichier ou d'une version plus récente), chemins écrits relativement au dossier de l'utilisateur, lecture des sorties de winget (identifiants, noms par identifiant même avec des caractères larges, programmes hors catalogue), liste à réinstaller à la main filtrée, refus des paquets de pilote et des identifiants malformés, liste blanche des réglages Windows. Sur la machine : profil de ce PC identique à ce PC et sans nom de machine ni dossier personnel, réglage différent appliqué en simulation seulement, réglage réel écrit puis défait à l'identique, installation d'application simulée puis défaite sans lancer d'installateur. |
| `Vigie.Platform.Tests` (alertes) | Capteur absent ou illisible : aucune alerte ; température annoncée seulement si elle dure, une fois par heure ; pic bref ignoré ; mémoire pleine plus longue à confirmer ; disque presque plein vers la page Espace disque, deux fois par jour au plus ; santé disque seulement sur mesure (erreurs, usure, réserve, température), source citée ; lancement avec Windows refusé pour tout autre programme que Vigie.exe ; processeur bridé signalé sous charge seulement ; désinstallation refusée pour les composants partagés (VCRedist, .NET, WebView2…), les pilotes et les identifiants malformés. Sur la machine : désinstallation simulée puis défaite d'une application réellement installée, sans rien retirer. Sur la machine : lancement avec Windows écrit puis défait à l'identique. |
| `Vigie.Core.Tests` (25) | Transactions : application, vérification, retour arrière en ordre inverse, annulation, simulation, journal, défaire un élément précis d'une transaction. |
| `Vigie.Platform.Tests` (Category=Machine) | Collecteurs réels (inventaire, journaux, sécurité, processus), moteur sur l'analyse réelle de la machine, opérations en aller-retour réel (préférence GPU, démarrage, priorité de processus), DiskSpd réel sur le lecteur système. |
| `Vigie.Platform.Tests` (unitaires) | Lignes d'un outil rapportées une à une (sortie et erreur simultanées), message du journal de démarrage vide (DPS), liste blanche des 18 opérations, refus (processus critiques, défrag SSD, chemins hors zone), 15 règles du moteur sur instantanés synthétiques, statistiques des benchmarks (marge à 95 %, verdicts), lecture des rapports DiskSpd et PresentMon, validation des noms de processus, détection de l'exécutable d'un jeu. |

## Vérifications manuelles faites

- Interface : les 13 pages rendues hors écran (`Vigie.exe --capture <dossier>`, build Debug) sans erreur ; captures
  relues (tableau de bord, optimiser, démarrage, jeu, maintenance, benchmarks).
- Service en console (utilisateur standard) : commandes `info`, `sensors` (LibreHardwareMonitor), `disks`, `boots`
  répondent ; commande inconnue refusée. Sans droits système, les compteurs de fiabilité et le journal de démarrage
  sont signalés indisponibles (comportement attendu).
- Simulation complète du plan d'optimisation sur la machine de développement : Windows inchangé.
- Installation réelle v1.0.0 (silencieuse, UAC acceptée) : service `VigieService` en LocalSystem, démarrage différé,
  en cours ; PawnIO en cours ; raccourcis et fichiers présents ; canal du service : `info`, `sensors` (225 capteurs,
  température et puissance processeur grâce à PawnIO), `disks` (température, usure et données écrites NVMe), `boots`.
- Trouvé en LocalSystem et corrigé en v1.0.1 : compteurs de fiabilité jamais associés au disque (lecture directe de la
  classe au lieu de l'association) ; journal de démarrage vide sans explication (service DPS désactivé sur la machine).
- Mise à niveau silencieuse avec Vigie ouvert : annulée par la question « fermer l'application ? » (code 5) ;
  corrigé par `CloseApplications=force`.
- Analyse réelle après un nettoyage de 34,8 Go : la suggestion de nettoyage disparaît (reste 152 Mo sous le seuil).
- Mise à niveau silencieuse 1.0.0 vers 1.0.1 (UAC acceptée) : code 0, service redémarré en 1.0.1 (LocalSystem),
  compteurs de fiabilité Windows associés aux deux disques, journal de démarrage vide expliqué (DPS désactivé).
  Windows ne fournit ni heures de fonctionnement ni erreurs pour ces disques (vérifié aussi en administrateur).
- Contrôle qualité v1.1.0 : 15 pages en trois tailles (45 contrôles) ; s'ajoutent la détection de toute erreur de
  liaison WPF (le détecteur se vérifie d'abord sur une liaison volontairement fausse) et une vraie analyse de dossier
  dans la page Espace disque. Listes longues : la molette tourne jusqu'au bout de la liste avant de juger la page.
- Arrêt de processus (Category=Machine) : arrêt réel d'un processus de test, simulation sans effet, numéro réutilisé
  par un autre programme refusé, processus vital et Vigie refusés. Analyse d'espace disque (unitaire) : tailles par
  dossier, ordre, plus gros fichiers, annulation.
- Contrôle qualité de l'interface (v1.0.5), automatique, hors écran (`Vigie.exe --capture <dossier>`, build Debug) :
  13 pages en 1440x900, 1920x1080 et 1024x700. Pour chaque page et chaque taille : molette simulée comme Windows
  (aperçu puis événement) au-dessus du contenu, et 40 crans au-dessus d'une liste à un point fixe (la page doit prendre
  le relais au bout de la liste) ; débordement à gauche ou à droite des cartes, boutons et champs ; curseur main sur
  tout contrôle cliquable. Résultat : 39 pages contrôlées, 29 défilements et 9 listes OK (10 pages plus courtes que la
  fenêtre), aucun débordement, main partout. Ce contrôle a trouvé le défilement bloqué de la v1.0.4 (9 pages).
- Curseur (v1.0.3) : la capture hors écran parcourt chaque page et vérifie que tout contrôle cliquable visible et actif
  affiche la main : 13 pages, 408 contrôles, aucun écart (ligne par page dans `capture-report.txt`).
- Optimisation réelle (TRIM de C: via l'UAC) : message d'erreur « invalid JSON literal » alors que la transaction était
  validée ; cause reproduite par un test (sorties et erreurs d'un outil rapportées en même temps), corrigée en v1.0.4.
- Analyse réelle après TRIM manuel : la suggestion TRIM ne revient plus (date lue dans le journal Defrag).
- Interface v1.0.1 rendue hors écran : 13 pages sans erreur, page Optimiser relue (carte mise en avant, « Ignorer »).

## Restant à vérifier sur une installation réelle

Voir `docs/ETAT.md`, section « À vérifier ».
