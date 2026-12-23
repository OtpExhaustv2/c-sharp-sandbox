# 08 · HTTP coalescing

Le single-flight du concept 04, appliqué à de vrais appels HTTP : N appels identiques en même temps donnent un seul
appel réseau, et une seule requête SQL. Y compris pour un POST de recherche dont le corps est un filtre traduit en `WHERE`.

```csharp
var client = new HttpClient(new CoalescingHandler(new SocketsHttpHandler())) { BaseAddress = api };

await client.GetAsync("/products/1", ct);              // GET, HEAD, QUERY : regroupés d'office

var search = new HttpRequestMessage(HttpMethod.Post, "/products/search") { Content = JsonContent.Create(filter) };
await client.SendAsync(search.WithCoalescing(), ct);   // POST : seulement si on affirme que c'est une lecture
```

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.HttpCoalescing/` | `CoalescingHandler` (`DelegatingHandler`), clé d'une requête HTTP, `AdoNetExecutor` |
| `src/Sandbox.HttpCoalescing/Filtering/` | Filtre JSON → arbre validé → forme normalisée → `SELECT ... WHERE` paramétré |
| `samples/Sandbox.HttpCoalescing.Demo/` | Une API locale (Kestrel + SQLite en mémoire) appelée en HTTP réel, avec le compte des appels et des requêtes SQL |
| `tests/Sandbox.HttpCoalescing.Tests/` | Handler face à un faux réseau, filtres exécutés sur SQLite |
| `docs/` | Spec de conception |

Dépend de [04 · Request coalescing](../04-request-coalescing) (`SingleFlight`, `CoalescingExecutor`) et, à travers lui,
de [03 · LINQ to SQL](../03-linq-to-sql) (`CompiledSql`, `ISqlExecutor`).

```bash
dotnet run --project concepts/08-http-coalescing/samples/Sandbox.HttpCoalescing.Demo
```

## Deux étages, deux clés

| | Côté client : `CoalescingHandler` | Côté serveur : `CoalescingExecutor` |
|---|---|---|
| Regroupe | les appels d'un même `HttpClient` | les requêtes SQL de tous les clients |
| Clé | méthode + URL + en-têtes + corps JSON canonique | SQL + paramètres |
| Ignore | espaces, ordre des propriétés | en plus : ordre des conditions, doublons, `50` ou `50.0` |

Le client compare du JSON sans savoir ce qu'il veut dire. Le serveur comprend le filtre, donc il regroupe davantage :
`price < 50 AND category = 'Tools'` et la même chose à l'envers font 2 appels HTTP mais 1 requête SQL.

## Quand l'appelant quitte la page

`AbortController` (React) → connexion fermée → `HttpContext.RequestAborted` → `SingleFlight`. Chaque départ détache un
appelant ; la requête SQL n'est annulée qu'au départ du dernier. Le travail partagé ne doit donc rien emprunter à la
requête du premier appelant : `CoalescingHandler` envoie une copie du message, `AdoNetExecutor` ouvre sa propre connexion.

## Ce qu'il faut retenir

- **Le critère est « lecture seule », pas « idempotent ».** Un POST n'est regroupé qu'avec `WithCoalescing()`. La
  méthode `QUERY` ([RFC 10008](https://datatracker.ietf.org/doc/html/10008)) est faite pour ces recherches avec corps.
- **Une clé trop précise fait rater un regroupement ; trop large, elle montre à Alice les données de Bob.** Tous les
  en-têtes comptent, sauf une courte liste d'en-têtes de traçage.
- **Côté serveur, la clé SQL ne connaît pas l'utilisateur.** Si le résultat dépend de lui (tenant, droits), cela doit
  être un paramètre du `WHERE`.
- **On ne partage pas un `HttpResponseMessage`** : chaque appelant reçoit sa propre copie, faite depuis un tampon.
- **Après une écriture**, `ForgetInFlight()` évite de rejoindre une lecture commencée avant.
- **Les valeurs sont des paramètres SQL, les noms de colonnes viennent d'une liste fermée** (`FilterSchema`).

## Limites assumées

- Par processus : deux serveurs font deux requêtes, et une écriture faite ailleurs n'est pas vue.
- La réponse est mise en mémoire en entier. Pour un gros téléchargement : `WithCoalescing(false)`.
- La durée d'un appel partagé est limitée (100 s par défaut, `new CoalescingHandler(inner, maxDuration)`), car
  `HttpClient.Timeout` ne détache que son propre appelant. Qui rejoint un appel tard hérite du temps restant.
- Une écriture détache toutes les lectures en cours du handler, pas seulement celles qu'elle concerne.
