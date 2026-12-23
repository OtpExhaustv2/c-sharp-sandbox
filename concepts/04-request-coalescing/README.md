# 04 · Request coalescing (single-flight)

Quand N appelants demandent la même chose en même temps, une seule exécution a lieu et tous partagent le résultat.

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.RequestCoalescing/` | `SingleFlight` (primitive générique) et `CoalescingExecutor` (décorateur d'`ISqlExecutor`) |
| `samples/Sandbox.RequestCoalescing.Demo/` | 10 appels concurrents → 1 exécution |
| `tests/Sandbox.RequestCoalescing.Tests/` | Annulation, départ du dernier appelant, fautes, compteurs, clés anti-collision |
| `docs/` | Spec de conception et plan |

Dépend de [03 · LINQ to SQL](../03-linq-to-sql) pour `ISqlExecutor`.

```bash
dotnet run --project concepts/04-request-coalescing/samples/Sandbox.RequestCoalescing.Demo
```

## Annulation

- Un appelant qui annule ne fait que se détacher : les autres reçoivent leur résultat.
- Quand le **dernier** appelant part, le travail partagé est annulé : la requête SQL ne tourne pas pour personne.
- Un appelant qui arrive juste après ne rejoint jamais l'exécution annulée, il en démarre une nouvelle.
- Le délégué reçoit le jeton du travail partagé. Il faut utiliser celui-là, jamais le `RequestAborted` du premier
  appelant ni un `DbContext` scoped à sa requête : le premier peut partir alors que les autres attendent encore.
  Avec EF Core, créer un scope (ou un contexte via `IDbContextFactory`) dans le délégué.

## Durée maximale

`new SingleFlight<K, V>(maxDuration: TimeSpan.FromSeconds(30))` limite la durée d'une exécution partagée, comptée depuis
son début. Au-delà, elle est annulée, ses appelants reçoivent une `TimeoutException` et le suivant repart de zéro. Sans
limite (par défaut), une exécution bloquée reste rejointe tant que quelqu'un l'attend. Un appelant arrivé tard a donc
moins de temps devant lui : choisir une limite nettement supérieure à la durée normale.

## Après une écriture

`ForgetInFlight()` est à appeler après une écriture, pour qu'une lecture qui la suit ne rejoigne pas une lecture
commencée avant.
