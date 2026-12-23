# C# Sandbox

Mini-projets pour apprendre des concepts C# / .NET. Chaque concept vit dans son propre dossier,
autonome : sa bibliothèque, une démo exécutable, ses tests et ses docs de conception.

## Concepts

| # | Concept | Ce qu'on y apprend | Dépend de |
|---|---------|--------------------|-----------|
| 01 | [Result pattern](concepts/01-result-pattern) | `Result<T, TError>`, `Map`/`Bind`/`Traverse`, gestion d'erreurs sans exceptions | — |
| 02 | [Specification](concepts/02-specification) | Specification pattern sur des `Expression<Func<T,bool>>` composables | — |
| 03 | [LINQ to SQL](concepts/03-linq-to-sql) | `IQueryProvider` maison : traduction d'expressions en SQL, exécution SQL Server, matérialisation | — |
| 04 | [Request coalescing](concepts/04-request-coalescing) | Single-flight : N appels concurrents identiques → 1 exécution ; décorateur sur l'exécuteur SQL | 03 |
| 05 | [Plugin system](concepts/05-plugin-system) | Chargement isolé via `AssemblyLoadContext` collectible, exécution et déchargement | — |
| 06 | [Source generator](concepts/06-source-generator) | Générateur Roslyn incrémental : mappers `DbDataReader` → objet écrits à la compilation | — |
| 07 | [Unit of work + change tracking](concepts/07-change-tracking) | Snapshots, identity map, états d'entité, sauvegarde transactionnelle | 03 |
| 08 | [HTTP coalescing](concepts/08-http-coalescing) | Un seul appel HTTP pour N appelants identiques, annulation au départ du dernier, filtre JSON d'un POST traduit en `WHERE` paramétré | 03, 04 |
| 09 | [DataLoader batching](concepts/09-dataloader-batching) | N clés demandées une par une → un `WHERE Id IN (...)` ; fenêtre de temps ou regroupement tant qu'une requête tourne, latences et requêtes comparées | — |

## Showcases

Projets qui combinent plusieurs concepts dans un cas concret.

| Showcase | Concepts utilisés |
|----------|-------------------|
| [Web API](showcases/web-api) | 01 Result pattern, 02 Specification |

## Structure d'un concept

```
concepts/NN-nom-du-concept/
├── README.md
├── src/       Sandbox.<Concept>/         # la bibliothèque (le concept lui-même)
├── samples/   Sandbox.<Concept>.Demo/    # console exécutable
├── tests/     Sandbox.<Concept>.Tests/   # tests MSTest
└── docs/                                 # specs et plans de conception
```

Les réglages communs (net10.0, nullable, MSTest pour les `*.Tests`) sont dans `Directory.Build.props`.

## Commandes

```bash
dotnet build Sandbox.slnx
dotnet test Sandbox.slnx
dotnet test concepts/02-specification/tests/Sandbox.Specifications.Tests   # un seul concept
dotnet run --project concepts/04-request-coalescing/samples/Sandbox.RequestCoalescing.Demo
```

## Ajouter un concept

1. Créer `concepts/NN-nom/` avec `src/Sandbox.<Nom>`, `samples/Sandbox.<Nom>.Demo` et `tests/Sandbox.<Nom>.Tests`.
2. Les ajouter dans les dossiers `/NN-nom/src|samples|tests/` de `Sandbox.slnx`.
3. Ajouter une ligne au tableau ci-dessus.
