# 09 · DataLoader batching

Chaque appelant demande **une** clé ; le loader regroupe les clés demandées à peu près en même temps dans une seule
requête `WHERE Id IN (...)`, puis rend à chacun sa valeur.

```csharp
var products = new WhileBusyBatchLoader<int, Product>(db.GetByIdsAsync);   // (ids, ct) → dictionnaire

await Task.WhenAll(lines.Select(line => products.LoadAsync(line.ProductId, ct)));   // 50 appels, 2 requêtes
```

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.Batching/` | `BatchLoader` (file, doublons, annulation) et ses deux stratégies : `WindowBatchLoader`, `WhileBusyBatchLoader` |
| `samples/Sandbox.Batching.Demo/` | Requêtes et latences comparées, sur SQLite en mémoire avec une durée simulée |
| `tests/Sandbox.Batching.Tests/` | Départ des lots, annulation, erreurs, durée maximale, avec une horloge simulée |
| `docs/` | Spec de conception |

```bash
dotnet run -c Release --project concepts/09-dataloader-batching/samples/Sandbox.Batching.Demo   # environ 20 s
```

## Quand le lot part-il ?

- **Fenêtre + taille maximale** (`WindowBatchLoader`) : la première clé ouvre une fenêtre de quelques millisecondes ; le
  lot part quand elle se ferme, ou dès qu'il est plein.
- **Tant que c'est occupé** (`WhileBusyBatchLoader`) : la première clé part tout de suite. Celles qui arrivent pendant sa
  requête attendent, et partent ensemble quand elle se termine.

Une exécution de la démo sous Linux : requête simulée de 8 ms quel que soit le nombre d'ids, 10 connexions au plus.
Requêtes envoyées, puis latence médiane / 95ᵉ centile en ms :

| Scénario | Sans regroupement | Fenêtre de 2 ms | Tant que c'est occupé | Idem, 4 lots en parallèle |
|----------|---|---|---|---|
| Appels isolés (30) | 30 · 8,6 / 12,6 | 30 · **12,9** / 15,1 | 30 · 8,6 / 10,0 | 30 · 8,5 / 8,8 |
| Une commande de 50 lignes | 50 · 27,1 / 45,2 | **1** · 11,4 / 11,5 | 2 · 17,4 / 17,4 | 5 · 17,6 / 17,6 |
| Trafic calme (100/s) | 155 · 8,2 / 9,3 | 93 · 12,4 / 12,7 | 118 · 8,3 / 15,8 | 153 · 8,2 / 9,2 |
| Trafic soutenu (1 000/s) | 1524 · 8,5 / 13,0 | 189 · 11,4 / 12,7 | 189 · 11,3 / 12,8 | 616 · 8,2 / 9,0 |
| Au-delà des connexions (2 000/s) | 3019 · **468 / 971** | 192 · 11,4 / 12,8 | 189 · 9,2 / 12,8 | 630 · 8,2 / 8,8 |

- **La fenêtre** gagne quand les appels arrivent ensemble (une seule requête), mais tout le monde paie l'attente. Une
  fenêtre de 2 ms en a coûté ici 3 à 4. Sous Windows, l'horloge système a une
  [résolution d'environ 15 ms](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.delay) : à mesurer
  avant de choisir une valeur.
- **« Tant que c'est occupé »** ne se règle pas : rien à payer au repos, des lots qui grossissent avec la charge. Mais une
  clé peut attendre une requête entière qui ne la concerne pas, d'où le 95ᵉ centile du trafic calme.
- **Plusieurs lots en parallèle** réduisent cette attente contre davantage de requêtes, plus petites.
- **Sans pénurie de connexions, regrouper n'accélère presque rien** : cela épargne la base. La latence ne s'effondre qu'une
  fois les connexions épuisées.

## Qui partage un lot ?

Tous ceux qui appellent la même instance. C'est donc sa durée de vie qui décide :

| Enregistrement | Regroupe | À savoir |
|---|---|---|
| `AddScoped` | les appels d'une même requête HTTP (le N+1) | Le choix sûr : un seul utilisateur. Un `foreach` qui attend chaque appel ne regroupe rien, il faut `Task.WhenAll` |
| `AddSingleton` | les appels de tout le monde | Le lot n'a pas d'« utilisateur courant » : données publiques, droits vérifiés ligne par ligne, ou un loader par tenant |

Avec un singleton, la fonction de lot ne doit rien emprunter à une requête HTTP : ni son `DbContext`, ni son
`RequestAborted`. Avec EF Core, créer un contexte par lot avec `IDbContextFactory`. C'est aussi nécessaire en scoped dès
que plusieurs lots peuvent se chevaucher (fenêtre, ou lots parallèles), car un `DbContext` ne sert qu'une requête à la fois.

## Quand l'appelant quitte la page

- Il se détache seul ; le reste du lot continue.
- Une clé que plus personne n'attend avant le départ du lot n'est pas demandée.
- Quand plus aucune clé du lot n'est attendue, la requête est annulée et la file avance.

## Ce qu'il faut retenir

- **Single-flight (04) fusionne des appels identiques, un loader rassemble des clés différentes.** Un filtre arbitraire
  (08) ne se regroupe pas : deux `WHERE` différents ne forment pas un `IN`.
- **On ne rejoint jamais un lot déjà parti**, même pour une clé qu'il contient : une lecture qui suit une écriture ne peut
  pas recevoir une valeur lue avant elle. Pour fusionner aussi ces doublons, placer un `SingleFlight` devant.
- **Un lot, un seul sort** : si la requête échoue, tous ses appelants reçoivent l'erreur.
- **Les lots ont une taille maximale** (100 par défaut) : SQL Server refuse au-delà d'environ 2 100 paramètres.
- **Ils ont une durée maximale** (30 s par défaut), sinon une requête bloquée retiendrait toute la file.

## Limites assumées

- Par processus, comme 04 et 08. Aucun cache : une fois rendue, une valeur est oubliée.
- Les clés texte se comparent comme le dit `KeyComparer`. Si la base ignore la casse, le comparateur et le dictionnaire
  rendu doivent l'ignorer aussi.
