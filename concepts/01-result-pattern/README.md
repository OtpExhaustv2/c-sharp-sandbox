# 01 · Result pattern

`Result<T, TError>` pour rendre les échecs explicites dans la signature, au lieu de `null`, de booléens ou d'exceptions.
Composition fonctionnelle avec `Map`, `Bind`, `Match`, `Traverse`, `Partition`, etc.

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.Results/` | `Result<T, TError>` et ses helpers |
| `samples/Sandbox.Results.Demo/` | Exemples : bases, collections, cas avancés, extensions, wrapping de libs tierces |
| `tests/Sandbox.Results.Tests/` | Smoke tests |
| `docs/graph-api-example.md` | Application du pattern à des appels Graph API |

```bash
dotnet run --project concepts/01-result-pattern/samples/Sandbox.Results.Demo -- [basics|collections|advanced|extensions|third-party]
```

Voir aussi le [showcase Web API](../../showcases/web-api), qui utilise le pattern dans des repositories.
