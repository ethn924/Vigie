# Vigie — consignes projet

Reprise : lire `docs/ETAT.md` (fait, testé, en cours, prochaine action) avant tout. Plan : `docs/PLAN.md`.
Mettre `docs/ETAT.md` et `docs/TESTS.md` à jour à chaque fin d'étape ; décisions structurantes dans `docs/DECISIONS.md`.

## Commandes
- Build : `dotnet build Vigie.slnx -c Debug -v q`
- Tests : `dotnet test Vigie.slnx -v q` (unitaires) ; intégration réelle : `--filter Category=Machine`
- Release + installateur : `pwsh build/build-release.ps1`
- Dépendances tierces (SHA-256 épinglés) : `build/fetch-deps.ps1`

## Invariants (ne jamais casser)
- Aucune valeur affichée sans `Source` + `Coverage` ; absence = `NotAvailable`, jamais une valeur par défaut.
- Lecture (`Vigie.Collectors`) et écriture (`Vigie.Operations`) séparées. Le service ne fait que lire.
- Toute opération implémente Inspect/Plan/Backup/Apply/Verify/Rollback/Simulate et a un test aller-retour.
- Aucune commande libre : opérations en liste blanche, arguments validés.
- Dépôt public : jamais de numéro de série, MAC, nom d'utilisateur ou chemin perso dans le code, les tests ou les docs
  versionnées. Données de la machine de dev : `docs/local/` (ignoré).
- Ne jamais modifier un test pour le faire passer.
