# 09 · DataLoader batching

Chaque appelant demande **une** clé ; le loader regroupe les clés demandées à peu près en même temps dans une seule
requête `WHERE Id IN (...)`, puis rend à chacun sa valeur.

```csharp
var products = new WhileBusyBatchLoader<int, Product>(db.GetByIdsAsync);   // (ids, ct) → dictionnaire

await Task.WhenAll(lines.Select(line => products.LoadAsync(line.ProductId, ct)));   // 50 appels, 2 requêtes
```

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.Batching/` | `BatchLoader` (file, doublons, annulation, limites), `BatchMetrics` et ses deux stratégies : `WindowBatchLoader`, `WhileBusyBatchLoader` |
| `samples/Sandbox.Batching.Demo/` | Requêtes et latences comparées, sur SQLite en mémoire avec une durée simulée |
| `tests/Sandbox.Batching.Tests/` | Départ des lots, annulation, erreurs, surcharge, avec une horloge simulée ; un test de chaos en temps réel ; une vraie API appelée en HTTP (déconnexions, 503, 504) |
| `docs/` | Spec de conception |

```bash
dotnet run -c Release --project concepts/09-dataloader-batching/samples/Sandbox.Batching.Demo   # environ 20 s
```

## Quand le lot part-il ?

- **Fenêtre** (`WindowBatchLoader`) : quand la première clé a attendu quelques millisecondes.
- **Tant que c'est occupé** (`WhileBusyBatchLoader`) : la première clé part tout de suite. Celles qui arrivent pendant sa
  requête partent ensemble quand elle se termine, ou après 20 ms si elle traîne.

Dans les deux cas, un lot plein part aussitôt, et jamais plus de `MaxParallelBatches` requêtes ne tournent à la fois.

Une exécution de la démo sous Linux : requête simulée de 8 ms quel que soit le nombre d'ids, 10 connexions au plus.
Requêtes envoyées, puis latence médiane / 95ᵉ centile en ms :

| Scénario | Sans regroupement | Fenêtre de 2 ms | Occupé, 20 ms au plus | Occupé, sans maximum |
|----------|---|---|---|---|
| Appels isolés (30) | 30 · 8,6 / 8,8 | 30 · **13,0** / 13,3 | 30 · 8,7 / 8,8 | 30 · 8,7 / 8,9 |
| Une commande de 50 lignes | 50 · 25,4 / 43,5 | **1** · 13,6 / 13,7 | 2 · 17,3 / 17,4 | 2 · 17,3 / 17,3 |
| Trafic calme (100/s) | 155 · 8,2 / 9,3 | 96 · 12,2 / 12,9 | 116 · 8,4 / 16,0 | 113 · 8,4 / 16,1 |
| Trafic soutenu (1 000/s) | 1524 · 8,5 / 12,8 | 363 · 12,1 / 12,8 | 189 · 9,2 / 13,0 | 189 · 9,2 / 12,8 |
| Au-delà des connexions (2 000/s) | 3019 · **468 / 953** | 375 · 12,4 / 12,7 | 189 · 11,4 / 12,9 | 189 · 9,3 / 12,9 |
| Pendant une requête lente (500 ms) | 101 · 8,0 / 9,1 | 57 · 11,5 / 12,8 | 18 · 20,5 / 30,8 | 2 · **209 / 389** |
| En HTTP réel : 200 utilisateurs, 10 `GET` chacun | 2000 · **180 / 188** | 30 · 11,8 / 15,1 | 24 · 13,0 / 20,7 | 25 · 15,1 / 22,1 |

- **La fenêtre** gagne quand les appels arrivent ensemble (une seule requête), mais tout le monde paie l'attente. Une
  fenêtre de 2 ms en a coûté ici environ 4, faute d'une horloge assez fine. Sous Windows, elle a une
  [résolution d'environ 15 ms](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.delay) : à mesurer
  avant de choisir une valeur.
- **« Tant que c'est occupé »** ne coûte rien au repos et ses lots grossissent avec la charge. L'attente maximale est ce
  qui l'empêche de s'enliser derrière une requête lente (dernière ligne). La choisir un peu au-dessus de la durée
  habituelle d'une requête : plus bas, on envoie des lots plus petits ; plus haut, on attend davantage.
- **Sans pénurie de connexions, regrouper n'accélère presque rien** : cela épargne la base. La latence ne s'effondre qu'une
  fois les connexions épuisées.

## Qui partage un lot ?

Tous ceux qui appellent la même instance. C'est donc sa durée de vie qui décide :

| Enregistrement | Regroupe | À savoir |
|---|---|---|
| `AddScoped` | les appels d'une même requête HTTP (le N+1) | Un seul utilisateur. Un `foreach` qui attend chaque appel ne regroupe rien, il faut `Task.WhenAll` |
| `AddSingleton` | les appels de tout le monde | Le lot n'a pas d'« utilisateur courant » : données publiques, droits vérifiés ligne par ligne, ou un loader par tenant |

## En production

| Situation | Ce qui se passe | Réglage (défaut) |
|---|---|---|
| Une requête est lente | Les autres clés partent sans elle | `maxWait` (20 ms) |
| Toute la base est lente | Le nombre de requêtes simultanées est plafonné ; les lots grossissent | `MaxParallelBatches` (8) |
| La base ne suit plus | Les nouvelles clés sont refusées tout de suite : `BatchQueueFullException`, à traduire en 503 | `MaxQueuedKeys` (10 000) |
| La base ne répond pas | `TimeoutException`, attente dans la file comprise ; la requête est annulée quand plus personne n'attend | `LoadTimeout` (30 s) |
| Un appelant quitte la page | Lui seul se détache. Une clé que plus personne n'attend n'est pas demandée | — |
| Tous les appelants d'un lot partent | La requête est annulée, et la file ne l'attend plus | — |
| La requête échoue | Tous les appelants de ce lot reçoivent l'erreur, les autres lots non. Aucun nouvel essai automatique | — |
| La fonction de lot s'annule elle-même | Une erreur, et non une annulation qu'ASP.NET Core prendrait pour un départ du client | — |

```csharp
builder.Services.AddSingleton(services =>
{
    var contexts = services.GetRequiredService<IDbContextFactory<ShopContext>>();
    return new WhileBusyBatchLoader<int, Product>(async (ids, ct) =>
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
    }, options: new() { Name = "products", LoadTimeout = TimeSpan.FromSeconds(5) });
});
```

À respecter dans la fonction de lot :

- **Honorer son `CancellationToken`.** Une requête qui l'ignore occupe une place jusqu'à sa vraie fin, même abandonnée.
  Si toutes les places sont prises ainsi, le loader ne sert plus rien.
- **Ne rien emprunter à une requête HTTP** : ni son `DbContext`, ni son `RequestAborted`. Un `DbContext` ne sert qu'une
  requête à la fois, or les lots se chevauchent : `IDbContextFactory`, ou `MaxParallelBatches = 1`.
- **Rendre des objets en lecture seule** : deux appelants de la même clé reçoivent la même instance.
- **Ne pas appeler le loader depuis sa propre fonction de lot** : elle pourrait attendre une place qu'elle occupe.

À surveiller : le `Meter` `Sandbox.Batching` publie la taille des lots, leur durée, l'attente dans la file, les refus et les
expirations, par loader (`Name`). Avec OpenTelemetry : `AddMeter(BatchMetrics.MeterName)`. Une taille proche de 1 dit que
le regroupement ne sert à rien ; une attente qui grimpe, que la base ne suit plus.

## Ce qu'il faut retenir

- **Single-flight (04) fusionne des appels identiques, un loader rassemble des clés différentes.** Un filtre arbitraire
  (08) ne se regroupe pas : deux `WHERE` différents ne forment pas un `IN`.
- **On ne rejoint jamais un lot déjà parti**, même pour une clé qu'il contient : une lecture qui suit une écriture ne peut
  pas recevoir une valeur lue avant elle.
- **Les lots ont une taille maximale** (100 par défaut) : SQL Server refuse au-delà d'environ 2 100 paramètres.

## Limites assumées

- Par processus, comme 04 et 08 : `MaxParallelBatches` vaut pour une instance du loader, pas pour toute l'application.
- Aucun cache, aucun nouvel essai, aucun disjoncteur : ils se placent dans la fonction de lot (EF Core, Polly).
- La trace distribuée de l'appelant ne suit pas dans la requête SQL, qui appartient à plusieurs appelants.
