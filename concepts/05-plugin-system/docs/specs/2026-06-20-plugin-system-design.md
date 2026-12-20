# Plugin System (Collectible AssemblyLoadContext) — Design

**Date:** 2026-06-20
**Status:** Approved (pending spec review)

## Problem

Demonstrate a real, isolated plugin system in .NET: load a plugin from a separate
on-disk assembly the host was never compiled against, discover and run its
capabilities through a shared contract, isolate its failures, and — the meaty part —
**unload** it so its assembly is actually collected. This exercises reflection,
`AssemblyLoadContext`, the contract-assembly type-identity gotcha, and the documented
unload-verification dance.

This is a standalone learning concept, unrelated to the existing Result / Specification /
SQL subsystems.

## Goals

- A shared contract assembly so `IPlugin` has a single type identity across host and plugin.
- A host that loads a plugin assembly by path into its own **collectible**
  `AssemblyLoadContext`, discovers `IPlugin` implementations via reflection, and runs them.
- Real unload, verified by a `WeakReference` to the load context going dead.
- Failure isolation: a throwing plugin cannot crash the host.
- Deterministic tests that need no external/manual build step.

## Non-Goals (YAGNI)

- No hot-reload / file-system watching.
- No plugin manifest, versioning, or capability negotiation.
- No dependency injection into plugins, no host-services callback interface.
- No security sandbox / permission boundary (collectible ALC is isolation, not a trust boundary).
- No coupling to `Result<T,TError>` or any existing subsystem — failures use a plain exception type.

## Projects (3 new)

| Project | Responsibility | References |
|---|---|---|
| `Sandbox.Plugins.Abstractions` | The `IPlugin` contract. Loaded in the **default** ALC; shared by both sides. | none |
| `Sandbox.Plugins.Hosting` | `PluginLoadContext` + `PluginHost` (load / discover / run / unload). | `Sandbox.Plugins.Abstractions` |
| `Sandbox.Plugins.SampleGreeter` | A loadable sample plugin assembly. The host is **not** referenced to it. | `Sandbox.Plugins.Abstractions` |

All target `net10.0`, `Nullable` enabled, block-namespace style (matching the repo).
The new projects are added to `Sandbox.slnx`.

## Design

### 1. Contract — `Sandbox.Plugins.Abstractions`

```csharp
namespace Sandbox.Plugins.Abstractions
{
    /// <summary>A unit of host-discoverable, host-invocable behavior.</summary>
    public interface IPlugin
    {
        /// <summary>Stable identifier used to select the plugin.</summary>
        string Name { get; }

        /// <summary>Runs the plugin against an input string and returns its output.</summary>
        string Execute(string input);
    }
}
```

Minimal on purpose — the spotlight is the loading/isolation mechanics, not the contract.

### 2. `PluginLoadContext` — `Sandbox.Plugins.Hosting`

```csharp
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginPath)
        : base(isCollectible: true)              // collectible → unloadable
        => _resolver = new AssemblyDependencyResolver(pluginPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Resolve the contract (and anything already in Default) to the host's copy so
        // IPlugin has ONE type identity. Returning null falls back to the default ALC.
        if (assemblyName.Name == typeof(IPlugin).Assembly.GetName().Name)
            return null;

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }
}
```

The contract-assembly fallback is the crux: if the plugin's ALC loaded its own copy of
`Sandbox.Plugins.Abstractions`, the plugin's `IPlugin` would be a *different* type than
the host's and casts would fail. Resolving it to `null` (→ default ALC) prevents that.

### 3. `PluginHost` + `LoadedPlugin` — `Sandbox.Plugins.Hosting`

```csharp
public sealed class PluginHost
{
    public LoadedPlugin Load(string assemblyPath);   // see below
}

public sealed class LoadedPlugin
{
    public IReadOnlyList<IPlugin> Plugins { get; }    // discovered instances (empty after Unload)
    public bool IsUnloaded { get; }                   // true once the ALC is collected
    public void Unload();                             // trigger-only; caller polls GC (see §4)
}
```

- **Load:** create `PluginLoadContext(assemblyPath)`, `LoadFromAssemblyPath` the plugin
  assembly, reflect over its public, non-abstract types that implement `IPlugin` and
  have a public parameterless constructor, and `Activator.CreateInstance` each. The host
  keeps a `WeakReference` to the load context (not a strong one) for unload verification,
  plus a strong reference only until `Unload`.
- **Discovery details:** types are taken from the loaded assembly's `GetTypes()`; a type
  with no public parameterless ctor is skipped (not an error). Zero `IPlugin` types is a
  valid (empty) load.
- **Invocation isolation:** `PluginHost` exposes a safe call path that wraps a plugin's
  `Execute` in try/catch and throws `PluginException(pluginName, inner)` on failure, so a
  throwing plugin surfaces as a typed, attributable error rather than an unhandled crash.
  (Implemented as a small helper / extension so callers opt into the guarded call.)

### 4. Unload + verification (the meaty part)

The crux of ALC collection is that **no managed reference may remain** to the context, any
assembly it loaded, or any object whose type came from it — *including stack temporaries*.
So unload and collection-proof are split across method boundaries:

- `Unload()` is **trigger-only**: it drops the host's references and requests unload. It does
  **not** poll, because it is called from a frame that may still hold a live plugin reference
  (e.g. the temporary passed to `Execute`), which would pin the context.

  ```csharp
  public void Unload()
  {
      _plugins = Array.Empty<IPlugin>();   // release plugin instances
      _context?.Unload();                  // request unload (idempotent)
      _context = null;                     // drop the last strong ref to the ALC
  }
  ```

- `IsUnloaded => !_contextWeakRef.IsAlive` is a pure check (the context is held only via a
  `WeakReference`).

- The **caller** forces collection *after* the load/run/unload frame has returned — so its
  stack temporaries are gone — then observes `IsUnloaded`:

  ```csharp
  var loaded = LoadRunUnload();            // [MethodImpl(NoInlining)] helper that returns
  for (var i = 0; i < 10 && !loaded.IsUnloaded; i++)
  {
      GC.Collect();
      GC.WaitForPendingFinalizers();
  }
  // loaded.IsUnloaded is now true
  ```

  The `[MethodImpl(NoInlining)]` on the load/run helper keeps the JIT from hoisting its
  locals into the caller's frame. Bounded retries avoid an infinite loop if something
  unexpectedly pins the context (a test then catches it as `IsUnloaded == false`).

### 5. `PluginException` — `Sandbox.Plugins.Hosting`

```csharp
public sealed class PluginException : Exception
{
    public string PluginName { get; }
    public PluginException(string pluginName, Exception inner)
        : base($"Plugin '{pluginName}' threw during Execute.", inner)
        => PluginName = pluginName;
}
```

## Error Handling

- Loading a path that is not a valid assembly throws (surfaced to the caller) — invalid
  input, not a recoverable plugin condition.
- A plugin whose `Execute` throws is caught at the guarded call site and rethrown as
  `PluginException`; other plugins and the host are unaffected.

(Note: we deliberately do **not** test "invoking a plugin after `Unload()` throws" —
holding any callable reference to a plugin instance would pin its ALC and defeat the
unload proof, and an already-JIT-compiled method may still run after unload, so the
behavior is not a reliable assertion.)

## Testing

Tests live in `Sandbox.Tests` under a `Plugins/` folder. The sample plugin is made
available to tests via a **build-only** project reference
(`ReferenceOutputAssembly=false`) so the build produces its DLL without leaking its types
into the test project's default ALC. The test resolves the sample DLL path from the build
output directory.

Test cases:
1. **Discovery + run:** load the sample assembly; the greeter is discovered;
   `Execute("World") == "Hello, World!"`.
2. **Multiple plugins:** an assembly exposing two `IPlugin` types yields both (the sample
   project includes a second trivial plugin to exercise this).
3. **Type identity:** the discovered instance is assignable to the host's `IPlugin`
   (proves the contract-fallback works — a wrong ALC load would fail the cast at discovery).
4. **Failure isolation:** a plugin whose `Execute` throws surfaces as `PluginException`
   carrying the plugin name; the host does not crash.
5. **Unload proven:** after `Unload()`, `IsUnloaded` is true (the `WeakReference` is dead) —
   the assembly was actually collected.

The unload-bearing test routes through a `[MethodImpl(NoInlining)]` helper and holds no
strong reference to plugin types across the unload point.

## Files

- `Sandbox.Plugins.Abstractions/Sandbox.Plugins.Abstractions.csproj`
- `Sandbox.Plugins.Abstractions/IPlugin.cs`
- `Sandbox.Plugins.Hosting/Sandbox.Plugins.Hosting.csproj`
- `Sandbox.Plugins.Hosting/PluginLoadContext.cs`
- `Sandbox.Plugins.Hosting/PluginHost.cs` (PluginHost + LoadedPlugin)
- `Sandbox.Plugins.Hosting/PluginException.cs`
- `Sandbox.Plugins.SampleGreeter/Sandbox.Plugins.SampleGreeter.csproj`
- `Sandbox.Plugins.SampleGreeter/GreeterPlugin.cs` (+ a second sample plugin)
- `Sandbox.Tests/Plugins/PluginHostTests.cs`
- `Sandbox.Tests/Sandbox.Tests.csproj` (build-only ref to the sample)
- `Sandbox.slnx` (add the 3 new projects)
- `Sandbox/examples/PluginExamples.cs` (optional runnable demo, in keeping with the repo habit)
