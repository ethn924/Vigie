# Scores de santé

Vigie affiche un score par domaine (processeur, carte graphique, mémoire, stockage, thermique, pilotes, système, réseau, sécurité) et un score global. Le calcul est volontairement simple pour rester vérifiable. Code : `src/Vigie.Operations/Engine/RecommendationEngine.cs` (`Scores`, `Penalty`, `Overall`).

## Par domaine

Chaque domaine part de **100**. Chaque constat du domaine retire des points :

| Gravité   | Points retirés |
|-----------|----------------|
| Critique  | 40 |
| Élevée    | 20 |
| Moyenne   | 10 |
| Faible    | 4  |
| Info      | 0  |

- Un constat de type **hypothèse** (non prouvé) compte pour moitié.
- Un constat répété (`Occurrences`) pèse 10 % de plus par répétition, plafonné à ×2.
- Le score ne descend pas sous 0.

Un domaine **sans données** est « Non évalué ». Il n'est jamais affiché à 100. C'est le cas du thermique sans le service Vigie (pas de capteurs processeur ni carte mère sans droits).

Libellés : 90 et plus « Très bon », 75 à 89 « Bon », 50 à 74 « À surveiller », moins de 50 « Problèmes importants ».

## Score global

`0,7 × moyenne des domaines évalués + 0,3 × pire domaine`, arrondi.

Le pire domaine tire le global vers le bas : un seul problème sérieux ne disparaît pas dans la moyenne.

## Ce que le score n'est pas

- Ce n'est pas une mesure de performance : un PC lent mais sain peut avoir 100.
- Les recommandations de confort (programmes au démarrage, suites tierces) ne retirent aucun point : elles ne sont pas des problèmes de santé.
- Les performances se mesurent dans le module Benchmarks, avant et après chaque optimisation.
