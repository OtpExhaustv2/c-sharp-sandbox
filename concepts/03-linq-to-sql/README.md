# 03 · LINQ to SQL

Un `IQueryProvider` écrit à la main : on écrit du LINQ, l'arbre d'expressions est traduit en SQL paramétré,
exécuté sur SQL Server (en streaming ou non) puis matérialisé en objets.

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.LinqToSql/` | `SqlQueryable`, `SqlQueryProvider`, `SqlTranslator`, `PredicateTranslator`, `RowMaterializer`, `SqlServerExecutor` |
| `samples/Sandbox.LinqToSql.Demo/` | Démo contre une instance SQL Server locale (connexion à adapter dans `SqlServerExamples.cs`) |
| `tests/Sandbox.LinqToSql.Tests/` | Tests de traduction, d'exécution et de matérialisation (sans base réelle) |
| `docs/` | Specs et plans : query builder, contexte exécutable, exécution SQL Server, streaming |

```bash
dotnet run --project concepts/03-linq-to-sql/samples/Sandbox.LinqToSql.Demo
```
