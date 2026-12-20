# 04 · Request coalescing (single-flight)

Quand N appelants demandent la même chose en même temps, une seule exécution a lieu et tous partagent le résultat.

| Dossier | Contenu |
|---------|---------|
| `Sandbox.RequestCoalescing/` | `SingleFlight` (primitive générique) et `CoalescingExecutor` (décorateur d'`ISqlExecutor`) |
| `Sandbox.RequestCoalescing.Demo/` | 10 appels concurrents → 1 exécution |
| `Sandbox.RequestCoalescing.Tests/` | Annulation, fautes, compteurs, clés anti-collision |
| `docs/` | Spec de conception et plan |

Dépend de [03 · LINQ to SQL](../03-linq-to-sql) pour `ISqlExecutor`.

```bash
dotnet run --project concepts/04-request-coalescing/Sandbox.RequestCoalescing.Demo
```
