# Plugin System (Collectible AssemblyLoadContext) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Load a plugin from a separate on-disk assembly into its own collectible `AssemblyLoadContext`, discover and run its `IPlugin` implementations via reflection, isolate failures, and unload it with proof of collection.

**Architecture:** Three projects — a shared contract (`Sandbox.Plugins.Abstractions`), a host/loader (`Sandbox.Plugins.Hosting`), and a loadable sample (`Sandbox.Plugins.SampleGreeter`) the host is never referenced to. The host's `PluginLoadContext` resolves the contract assembly to the host's copy (single type identity) and the plugin's own deps via `AssemblyDependencyResolver`. Unload is verified by a `WeakReference` to the context going dead.

**Tech Stack:** C# / net10.0, `System.Runtime.Loader` (`AssemblyLoadContext`, `AssemblyDependencyResolver`), reflection, MSTest 4.0.2, MSBuild (build-only ProjectReference + copy target).

Spec: `docs/superpowers/specs/2026-06-20-plugin-system-design.md`

---

## File Structure

- `Sandbox.Plugins.Abstractions/` — `IPlugin` contract only.
- `Sandbox.Plugins.Hosting/` — `PluginLoadContext`, `PluginHost` + `LoadedPlugin`, `PluginException`.
- `Sandbox.Plugins.SampleGreeter/` — three sample `IPlugin` types in a separately-built assembly.
- `Sandbox.Tests/Plugins/PluginHostTests.cs` — tests; sample DLL reaches the test via a copy target.
- `Sandbox.slnx` — gains the three new projects.

---

## Task 1: Contract project

**Files:**
- Create: `Sandbox.Plugins.Abstractions/Sandbox.Plugins.Abstractions.csproj`
- Create: `Sandbox.Plugins.Abstractions/IPlugin.cs`
- Modify: `Sandbox.slnx`

- [ ] **Step 1: Create the project file**

Create `Sandbox.Plugins.Abstractions/Sandbox.Plugins.Abstractions.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

</Project>
```

- [ ] **Step 2: Create the contract**

Create `Sandbox.Plugins.Abstractions/IPlugin.cs`:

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

- [ ] **Step 3: Add the project to the solution**

In `Sandbox.slnx`, add this line inside `<Solution>` (after the existing `<Project>` lines):

```xml
  <Project Path="Sandbox.Plugins.Abstractions/Sandbox.Plugins.Abstractions.csproj" />
```

- [ ] **Step 4: Build to verify**

Run: `dotnet build Sandbox.Plugins.Abstractions/Sandbox.Plugins.Abstractions.csproj`
Expected: BUILD SUCCEEDED (Réussi), 0 errors.

- [ ] **Step 5: Commit**

```bash
git add Sandbox.Plugins.Abstractions/ Sandbox.slnx
git commit -m "feat(plugins): add IPlugin contract assembly"
```

---

## Task 2: Sample plugin assembly

**Files:**
- Create: `Sandbox.Plugins.SampleGreeter/Sandbox.Plugins.SampleGreeter.csproj`
- Create: `Sandbox.Plugins.SampleGreeter/GreeterPlugin.cs`
- Create: `Sandbox.Plugins.SampleGreeter/ReversePlugin.cs`
- Create: `Sandbox.Plugins.SampleGreeter/ThrowingPlugin.cs`
- Modify: `Sandbox.slnx`

- [ ] **Step 1: Create the project file**

`EnableDynamicLoading` makes this assembly produce a self-contained `.deps.json` suitable
for being loaded dynamically by the host. Create
`Sandbox.Plugins.SampleGreeter/Sandbox.Plugins.SampleGreeter.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\Sandbox.Plugins.Abstractions\Sandbox.Plugins.Abstractions.csproj" />
  </ItemGroup>

</Project>
```

- [ ] **Step 2: Create the greeter plugin**

Create `Sandbox.Plugins.SampleGreeter/GreeterPlugin.cs`:

```csharp
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class GreeterPlugin : IPlugin
    {
        public string Name => "greeter";
        public string Execute(string input) => $"Hello, {input}!";
    }
}
```

- [ ] **Step 3: Create the reverse plugin**

Create `Sandbox.Plugins.SampleGreeter/ReversePlugin.cs`:

```csharp
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class ReversePlugin : IPlugin
    {
        public string Name => "reverse";
        public string Execute(string input) => new string(input.Reverse().ToArray());
    }
}
```

- [ ] **Step 4: Create the throwing plugin**

Create `Sandbox.Plugins.SampleGreeter/ThrowingPlugin.cs`:

```csharp
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class ThrowingPlugin : IPlugin
    {
        public string Name => "boom";
        public string Execute(string input) => throw new InvalidOperationException("boom");
    }
}
```

- [ ] **Step 5: Add the project to the solution**

In `Sandbox.slnx`, add inside `<Solution>`:

```xml
  <Project Path="Sandbox.Plugins.SampleGreeter/Sandbox.Plugins.SampleGreeter.csproj" />
```

- [ ] **Step 6: Build to verify**

Run: `dotnet build Sandbox.Plugins.SampleGreeter/Sandbox.Plugins.SampleGreeter.csproj`
Expected: BUILD SUCCEEDED. Confirm the output contains
`Sandbox.Plugins.SampleGreeter.deps.json` (proves `EnableDynamicLoading`):
Run: `ls Sandbox.Plugins.SampleGreeter/bin/Debug/net10.0/Sandbox.Plugins.SampleGreeter.deps.json`
Expected: the file exists.

- [ ] **Step 7: Commit**

```bash
git add Sandbox.Plugins.SampleGreeter/ Sandbox.slnx
git commit -m "feat(plugins): add sample plugin assembly (greeter, reverse, throwing)"
```

---

## Task 3: Hosting project — load context, exception, and test wiring

**Files:**
- Create: `Sandbox.Plugins.Hosting/Sandbox.Plugins.Hosting.csproj`
- Create: `Sandbox.Plugins.Hosting/PluginException.cs`
- Create: `Sandbox.Plugins.Hosting/PluginLoadContext.cs`
- Modify: `Sandbox.slnx`
- Modify: `Sandbox.Tests/Sandbox.Tests.csproj`

- [ ] **Step 1: Create the hosting project file**

Create `Sandbox.Plugins.Hosting/Sandbox.Plugins.Hosting.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\Sandbox.Plugins.Abstractions\Sandbox.Plugins.Abstractions.csproj" />
  </ItemGroup>

</Project>
```

- [ ] **Step 2: Create the exception type**

Create `Sandbox.Plugins.Hosting/PluginException.cs`:

```csharp
namespace Sandbox.Plugins.Hosting
{
    /// <summary>Wraps a failure thrown by a plugin so it is attributable and isolated.</summary>
    public sealed class PluginException : Exception
    {
        public string PluginName { get; }

        public PluginException(string pluginName, Exception inner)
            : base($"Plugin '{pluginName}' threw during Execute.", inner)
            => PluginName = pluginName;
    }
}
```

- [ ] **Step 3: Create the load context**

Create `Sandbox.Plugins.Hosting/PluginLoadContext.cs`:

```csharp
using System.Reflection;
using System.Runtime.Loader;
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.Hosting
{
    /// <summary>
    /// A collectible load context for one plugin. Resolves the plugin's own dependencies
    /// from its deps.json, but defers the shared contract assembly to the host's copy so
    /// <see cref="IPlugin"/> keeps a single type identity across the boundary.
    /// </summary>
    public sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath)
            : base(isCollectible: true)
            => _resolver = new AssemblyDependencyResolver(pluginPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Returning null defers to the default context. Do that for the contract so the
            // plugin's IPlugin is the SAME type as the host's (otherwise casts would fail).
            if (assemblyName.Name == typeof(IPlugin).Assembly.GetName().Name)
                return null;

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
```

- [ ] **Step 4: Add the hosting project to the solution**

In `Sandbox.slnx`, add inside `<Solution>`:

```xml
  <Project Path="Sandbox.Plugins.Hosting/Sandbox.Plugins.Hosting.csproj" />
```

- [ ] **Step 5: Wire the test project**

Modify `Sandbox.Tests/Sandbox.Tests.csproj`. Add a reference to the hosting project, a
**build-only** reference to the sample (so it builds first but its types do NOT leak into
the test's default load context), and a target that copies the sample's output into a
`plugins/` subfolder of the test output. Add these two `ItemGroup`/`Target` blocks before
the closing `</Project>`:

```xml
  <ItemGroup>
    <ProjectReference Include="..\Sandbox.Plugins.Hosting\Sandbox.Plugins.Hosting.csproj" />
    <ProjectReference Include="..\Sandbox.Plugins.SampleGreeter\Sandbox.Plugins.SampleGreeter.csproj">
      <ReferenceOutputAssembly>false</ReferenceOutputAssembly>
      <Private>false</Private>
    </ProjectReference>
  </ItemGroup>

  <Target Name="CopySamplePlugin" AfterTargets="Build">
    <ItemGroup>
      <SamplePluginFiles Include="$(MSBuildThisFileDirectory)..\Sandbox.Plugins.SampleGreeter\bin\$(Configuration)\$(TargetFramework)\Sandbox.Plugins.SampleGreeter.*" />
    </ItemGroup>
    <Copy SourceFiles="@(SamplePluginFiles)"
          DestinationFolder="$(OutDir)plugins"
          SkipUnchangedFiles="true" />
  </Target>
```

- [ ] **Step 6: Build the solution and verify the plugin is copied**

Run: `dotnet build Sandbox.Tests/Sandbox.Tests.csproj`
Expected: BUILD SUCCEEDED.
Run: `ls Sandbox.Tests/bin/Debug/net10.0/plugins/Sandbox.Plugins.SampleGreeter.dll`
Expected: the file exists (the copy target ran).

- [ ] **Step 7: Commit**

```bash
git add Sandbox.Plugins.Hosting/ Sandbox.slnx Sandbox.Tests/Sandbox.Tests.csproj
git commit -m "feat(plugins): add PluginLoadContext, PluginException, and test wiring"
```

---

## Task 4: PluginHost + LoadedPlugin (load, discover, run, unload)

**Files:**
- Create: `Sandbox.Plugins.Hosting/PluginHost.cs`
- Create: `Sandbox.Tests/Plugins/PluginHostTests.cs`

- [ ] **Step 1: Write the failing tests**

Create `Sandbox.Tests/Plugins/PluginHostTests.cs`:

```csharp
using Sandbox.Plugins.Abstractions;
using Sandbox.Plugins.Hosting;

namespace Sandbox.Tests.Plugins
{
    [TestClass]
    public class PluginHostTests
    {
        private static string SamplePluginPath =>
            Path.Combine(AppContext.BaseDirectory, "plugins", "Sandbox.Plugins.SampleGreeter.dll");

        [TestMethod]
        public void Load_DiscoversAndRunsGreeter()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            var greeter = loaded.Plugins.Single(p => p.Name == "greeter");
            Assert.AreEqual("Hello, World!", greeter.Execute("World"));
        }

        [TestMethod]
        public void Load_DiscoversAllPlugins()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            var names = loaded.Plugins.Select(p => p.Name).ToHashSet();
            Assert.IsTrue(names.IsSupersetOf(new[] { "greeter", "reverse", "boom" }));
        }

        [TestMethod]
        public void DiscoveredPlugin_IsHostIPlugin()
        {
            // Proves the contract-assembly fallback worked: a wrong-ALC load would have made
            // the plugin's IPlugin a different type and discovery's cast would have thrown.
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            Assert.IsInstanceOfType<IPlugin>(loaded.Plugins.First());
        }

        [TestMethod]
        public void Execute_ThrowingPlugin_SurfacesPluginException()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);
            var boom = loaded.Plugins.Single(p => p.Name == "boom");

            var ex = Assert.ThrowsExactly<PluginException>(() => loaded.Execute(boom, "x"));
            Assert.AreEqual("boom", ex.PluginName);
        }
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~PluginHostTests"`
Expected: BUILD FAIL — `PluginHost` does not exist.

- [ ] **Step 3: Write the host implementation**

Create `Sandbox.Plugins.Hosting/PluginHost.cs`:

```csharp
using System.Runtime.CompilerServices;
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.Hosting
{
    /// <summary>Loads plugin assemblies into isolated, unloadable contexts.</summary>
    public sealed class PluginHost
    {
        /// <summary>
        /// Loads the assembly at <paramref name="assemblyPath"/> into its own collectible
        /// context and instantiates every discoverable <see cref="IPlugin"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public LoadedPlugin Load(string assemblyPath)
        {
            var context = new PluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);

            var plugins = new List<IPlugin>();
            foreach (var type in assembly.GetTypes())
            {
                if (!type.IsAbstract
                    && typeof(IPlugin).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) is not null)
                {
                    plugins.Add((IPlugin)Activator.CreateInstance(type)!);
                }
            }

            return new LoadedPlugin(context, plugins);
        }
    }

    /// <summary>A loaded plugin assembly: its discovered plugins, a guarded call path,
    /// and the ability to unload the underlying context.</summary>
    public sealed class LoadedPlugin
    {
        private PluginLoadContext? _context;        // strong ref, released on Unload
        private readonly WeakReference _contextWeakRef;
        private IReadOnlyList<IPlugin> _plugins;

        internal LoadedPlugin(PluginLoadContext context, IReadOnlyList<IPlugin> plugins)
        {
            _context = context;
            _contextWeakRef = new WeakReference(context);
            _plugins = plugins;
        }

        public IReadOnlyList<IPlugin> Plugins => _plugins;

        /// <summary>True once the underlying load context has been collected.</summary>
        public bool IsUnloaded => !_contextWeakRef.IsAlive;

        /// <summary>Runs a plugin's Execute, isolating any failure as a PluginException.</summary>
        public string Execute(IPlugin plugin, string input)
        {
            try
            {
                return plugin.Execute(input);
            }
            catch (Exception ex)
            {
                throw new PluginException(plugin.Name, ex);
            }
        }

        /// <summary>
        /// Unloads the plugin's context and proves collection. Runs in a non-inlined method
        /// so no JIT-hoisted local keeps the context alive.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Unload()
        {
            _plugins = Array.Empty<IPlugin>();   // release plugin instances
            _context!.Unload();                  // request unload
            _context = null;                     // drop the last strong ref

            for (var i = 0; i < 10 && _contextWeakRef.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~PluginHostTests"`
Expected: PASS (4 tests).

- [ ] **Step 5: Commit**

```bash
git add Sandbox.Plugins.Hosting/PluginHost.cs Sandbox.Tests/Plugins/PluginHostTests.cs
git commit -m "feat(plugins): add PluginHost discovery, guarded execute, and unload"
```

---

## Task 5: Prove the unload collects the assembly

**Files:**
- Modify: `Sandbox.Tests/Plugins/PluginHostTests.cs`

The `Unload` behavior exists from Task 4; this task pins it with a collection-proof test.
The load+unload must happen in a `[MethodImpl(NoInlining)]` helper that returns only a
`bool`, so the test method never holds a strong reference to the context or any plugin
across the unload point.

- [ ] **Step 1: Add the unload test and helper**

Add the following members inside the `PluginHostTests` class in
`Sandbox.Tests/Plugins/PluginHostTests.cs` (the `using System.Runtime.CompilerServices;`
is required for `MethodImplAttribute` — add it to the top of the file):

```csharp
        [TestMethod]
        public void Unload_CollectsTheAssembly()
        {
            var collected = LoadRunUnload();

            Assert.IsTrue(collected, "the plugin's load context should be collected after Unload");
        }

        [System.Runtime.CompilerServices.MethodImpl(
            System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool LoadRunUnload()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            // Exercise a plugin, then drop everything and unload. Hold no plugin instance.
            _ = loaded.Execute(loaded.Plugins.Single(p => p.Name == "greeter"), "X");

            loaded.Unload();
            return loaded.IsUnloaded;
        }
```

- [ ] **Step 2: Run the test to verify it passes**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~Unload_CollectsTheAssembly"`
Expected: PASS. (If it fails with `collected == false`, a strong reference is pinning the
context — do not loosen the assertion; investigate what is held across the unload point.)

- [ ] **Step 3: Run the full suite**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj`
Expected: PASS — all tests green (the 5 new plugin tests plus the pre-existing suite).

- [ ] **Step 4: Commit**

```bash
git add Sandbox.Tests/Plugins/PluginHostTests.cs
git commit -m "test(plugins): prove the plugin context is collected after unload"
```

---

## Task 6 (optional): runnable example

**Files:**
- Create: `Sandbox/examples/PluginExamples.cs`
- Modify: `Sandbox/Sandbox.csproj`

A demo in keeping with the repo's example-per-pattern habit. The console project must be
able to load the sample plugin, so it needs the same build-only reference + copy target.
Not wired into `Program.cs` (entry point stays on `SqlServerExamples.Main`).

- [ ] **Step 1: Reference the hosting project and copy the sample plugin**

Modify `Sandbox/Sandbox.csproj`. Add before `</Project>`:

```xml
  <ItemGroup>
    <ProjectReference Include="..\Sandbox.Plugins.Hosting\Sandbox.Plugins.Hosting.csproj" />
    <ProjectReference Include="..\Sandbox.Plugins.SampleGreeter\Sandbox.Plugins.SampleGreeter.csproj">
      <ReferenceOutputAssembly>false</ReferenceOutputAssembly>
      <Private>false</Private>
    </ProjectReference>
  </ItemGroup>

  <Target Name="CopySamplePlugin" AfterTargets="Build">
    <ItemGroup>
      <SamplePluginFiles Include="$(MSBuildThisFileDirectory)..\Sandbox.Plugins.SampleGreeter\bin\$(Configuration)\$(TargetFramework)\Sandbox.Plugins.SampleGreeter.*" />
    </ItemGroup>
    <Copy SourceFiles="@(SamplePluginFiles)"
          DestinationFolder="$(OutDir)plugins"
          SkipUnchangedFiles="true" />
  </Target>
```

- [ ] **Step 2: Create the example**

Create `Sandbox/examples/PluginExamples.cs`:

```csharp
using Sandbox.Plugins.Hosting;

namespace Sandbox.examples
{
    /// <summary>
    /// Loads the sample plugin assembly into an isolated context, runs each discovered
    /// plugin, then unloads and confirms the context was collected.
    /// </summary>
    public static class PluginExamples
    {
        public static void Main()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "plugins",
                "Sandbox.Plugins.SampleGreeter.dll");

            var host = new PluginHost();
            var loaded = host.Load(path);

            foreach (var plugin in loaded.Plugins.Where(p => p.Name != "boom"))
                Console.WriteLine($"{plugin.Name}: {loaded.Execute(plugin, "World")}");

            loaded.Unload();
            Console.WriteLine($"unloaded: {loaded.IsUnloaded}");
        }
    }
}
```

- [ ] **Step 3: Build to verify it compiles**

Run: `dotnet build Sandbox/Sandbox.csproj`
Expected: BUILD SUCCEEDED.

- [ ] **Step 4: Commit**

```bash
git add Sandbox/examples/PluginExamples.cs Sandbox/Sandbox.csproj
git commit -m "docs(example): demonstrate isolated plugin load, run, and unload"
```

---

## Done-when

- A plugin loads from a separate on-disk assembly into its own collectible `AssemblyLoadContext`.
- `IPlugin` implementations are discovered by reflection and run; a wrong-ALC contract load would fail discovery (pinned by `DiscoveredPlugin_IsHostIPlugin`).
- A throwing plugin surfaces as `PluginException` with the plugin name; the host is unaffected.
- `Unload()` collects the context — `IsUnloaded` is true (`Unload_CollectsTheAssembly`).
- `dotnet test Sandbox.Tests/Sandbox.Tests.csproj` is fully green.
