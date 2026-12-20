# 02 · Specification pattern

Des règles métier encapsulées dans des `Specification<T>` basées sur des `Expression<Func<T, bool>>`,
combinables (`And`, `Or`, `Not`) et évaluables en mémoire ou traduisibles par un provider LINQ.

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.Specifications/` | `Specification<T>`, `Specification<T, TResult>`, `SpecificationEvaluator`, combinaison d'expressions |
| `samples/Sandbox.Specifications.Demo/` | Démo console sur un catalogue de gadgets |
| `tests/Sandbox.Specifications.Tests/` | Tests unitaires |
| `docs/` | Spec de conception et plan d'implémentation |

```bash
dotnet run --project concepts/02-specification/samples/Sandbox.Specifications.Demo
```
