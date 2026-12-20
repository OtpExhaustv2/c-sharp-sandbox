# 05 · Plugin system

Charger des plugins dans un `AssemblyLoadContext` collectible isolé, les exécuter sans laisser une exception
casser l'hôte, puis les décharger et prouver que le contexte a bien été collecté.

| Dossier | Contenu |
|---------|---------|
| `src/Sandbox.Plugins.Abstractions/` | Le contrat `IPlugin`, partagé entre hôte et plugins |
| `src/Sandbox.Plugins.Hosting/` | `PluginHost`, `PluginLoadContext`, `PluginException` |
| `samples/Sandbox.Plugins.SampleGreeter/` | Assembly de plugins d'exemple (greeter, reverse, throwing) |
| `samples/Sandbox.Plugins.Demo/` | Charge, exécute et décharge les plugins |
| `tests/Sandbox.Plugins.Tests/` | Tests du host, dont la preuve de déchargement |
| `docs/` | Spec de conception et plan |

L'assembly d'exemple est compilée mais jamais référencée directement : elle est copiée dans le dossier `plugins/` en sortie
de la démo et des tests, pour n'être atteignable que via le contexte de chargement.

```bash
dotnet run --project concepts/05-plugin-system/samples/Sandbox.Plugins.Demo
```
