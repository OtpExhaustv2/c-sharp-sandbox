# 06 · Source generator

Un générateur de source Roslyn incrémental : on marque un type `partial` avec `[GenerateRowMapper]`, et le
compilateur écrit lui-même le code qui construit ce type à partir d'une ligne de `DbDataReader`.
Pas de réflexion à l'exécution, pas de boxing, pas de dictionnaire intermédiaire.

```csharp
[GenerateRowMapper]
public partial record Product(int Id, string Name, decimal? Price);

List<Product> products = reader.ReadAll<Product>();
```

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.RowMapping/` | Les attributs, `IRowMappable<T>` (membres `static abstract`), `RowReader`, et `ReflectionRowMapper<T>` comme point de comparaison |
| `src/Sandbox.RowMapping.Generator/` | Le générateur (netstandard2.0) : `Parser` (symboles → modèle), `Emitter` (modèle → source), diagnostics |
| `samples/Sandbox.RowMapping.Demo/` | Lignes typées, puis comparaison dictionnaire (concept 03) / réflexion / généré |
| `tests/Sandbox.RowMapping.Tests/` | Comportement des mappers générés, sortie et diagnostics du générateur, preuve d'incrémentalité |
| `docs/` | Spec de conception |

```bash
dotnet run -c Release --project concepts/06-source-generator/samples/Sandbox.RowMapping.Demo
```

Le code généré pour la démo est écrit dans `samples/Sandbox.RowMapping.Demo/obj/generated/` après un build.

## Ce qu'il faut retenir

- **Un générateur ajoute du code, il n'en modifie pas** : d'où le `partial`, et le diagnostic `ROWMAP001` s'il manque.
- **Le pipeline est en deux étapes** : `Parse` extrait un modèle *équatable* (records, `EquatableArray`), `Emit`
  ne tourne que si ce modèle a changé. Sans ça, le générateur tourne à chaque frappe dans l'IDE.
- **Le modèle ne garde ni symbole ni syntaxe** : ils ne se comparent pas par valeur et retiennent toute la compilation
  en mémoire. Même les diagnostics sont stockés sous forme de données (`DiagnosticInfo`).
- **`static abstract`** dans l'interface permet à du code générique d'appeler `T.FromRow(...)` directement.

## Conventions de mapping

- Le constructeur public le plus large est utilisé (le constructeur primaire pour un record positionnel), puis
  les propriétés publiques avec `set` ou `init` restantes.
- Colonne = nom de la propriété, ou `[Column("nom")]`. `[IgnoreColumn]` exclut une propriété.
- Types nullables : test `IsDBNull`. Types connus : getter typé (`GetInt32`, `GetString`...). Autres : `GetFieldValue<T>`.

| Diagnostic | Sens |
|------------|------|
| `ROWMAP001` | Le type (ou un type englobant) n'est pas `partial` |
| `ROWMAP002` | Rien à mapper (avertissement) |
| `ROWMAP003` | Type générique, non supporté |
| `ROWMAP004` | Aucun constructeur public |
