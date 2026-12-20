# 07 · Unit of work + change tracking

Le pendant « écriture » du concept 03. On charge des entités, on les modifie comme de simples objets, et
`SaveChangesAsync` retrouve ce qui a changé et l'écrit dans une seule transaction : tout passe, ou rien.

```csharp
var unitOfWork = new UnitOfWork(connection, model, SqlDialect.Sqlite);

var bolt = await unitOfWork.FindAsync<Product>(1);
bolt.Price = 5.75m;                                   // aucun appel au tracker
unitOfWork.Add(new Product { Name = "Washer" });

await unitOfWork.SaveChangesAsync();                  // INSERT + UPDATE [Price] seulement, 1 transaction
```

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.ChangeTracking/` | `ChangeTracker` (snapshots + identity map), `UnitOfWork`, `CommandBuilder`, `ModelBuilder`, `SqlDialect` |
| `samples/Sandbox.ChangeTracking.Demo/` | Parcours complet sur SQLite en mémoire, dont un save qui échoue puis est rejoué |
| `tests/Sandbox.ChangeTracking.Tests/` | Tracker seul, SQL généré, et boucle complète sur SQLite en mémoire |
| `docs/` | Spec de conception |

Dépend de [03 · LINQ to SQL](../03-linq-to-sql) pour `CompiledSql` et `RowMaterializer` : une requête construite
avec `SqlQuery.From(...).Where(...).ToSql()` peut être passée à `QueryAsync<T>` pour obtenir des entités suivies.

```bash
dotnet run --project concepts/07-change-tracking/samples/Sandbox.ChangeTracking.Demo
```

## Ce qu'il faut retenir

- **Snapshot** : au chargement, le tracker copie les valeurs des colonnes. `DetectChanges` compare l'entité à cette
  copie. Les entités restent des POCO sans classe de base ni notification, et le coût est payé une fois, au save.
- **Identity map** : une ligne = une seule instance par unit of work. Deux `FindAsync(1)` rendent le même objet,
  et le second ne touche pas la base.
- **États** : `Added` → INSERT, `Modified` → UPDATE des seules colonnes modifiées, `Deleted` → DELETE,
  `Unchanged` → rien. Un `Remove` sur une entité `Added` l'oublie simplement.
- **Atomicité** : le tracker n'est mis à jour (clés générées, snapshots, états) qu'après le commit. Si une commande
  échoue, rollback, et le tracker est intact : on corrige et on rejoue.
- **Concurrence optimiste minimale** : un UPDATE ou DELETE qui ne touche pas exactement 1 ligne lève
  `ConcurrencyException`.

## Limites assumées

- Pas de relations ni d'ordonnancement par clés étrangères : les commandes partent en INSERT, UPDATE, DELETE.
- Clé simple (une colonne), immuable une fois l'entité suivie.
- La comparaison au snapshot utilise `Equals` : une propriété de type référence mutable (`byte[]`, liste) modifiée
  en place n'est pas détectée.
- Le dialecte SQL Server (`OUTPUT INSERTED`) est couvert par les tests de génération de SQL, mais seul SQLite est
  exécuté pour de vrai dans les tests.
