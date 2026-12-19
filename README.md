# WobblyCWAN.Sdk

An MSBuild SDK for Wobbly Life mods. One project builds both editions of the game:

| Edition | Target | Loader | Game references |
|---|---|---|---|
| `Steam` | `net472` | BepInEx 5 (Mono) | `WobblyLife.GameLibs` |
| `GamePass` | `net6.0`, with the `IL2CPP` symbol | BepInEx 6 be.794 (IL2CPP) | `WobblyLife.Interop` |

The SDK is versioned apart from ModdingToolkit. A mod builds against its oldest toolkit, so build logic shipped inside the toolkit package would stay at that old version; here it moves on with the SDK.

## A mod's project

```xml
<Project Sdk="WobblyCWAN.Sdk/0.1.0">
  <PropertyGroup>
    <AssemblyName>EasyButtons</AssemblyName>
    <Version>1.2.0</Version>
    <BepInExPluginGuid>cwan.easybuttons</BepInExPluginGuid>
    <ToolkitVersion>0.5.0</ToolkitVersion>
  </PropertyGroup>
  <ItemGroup>
    <GameReference Include="Game;HawkNetworking" />
  </ItemGroup>
</Project>
```

```csharp
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency(ModdingToolkitPlugin.PluginGuid, MyPluginInfo.TOOLKIT_MIN)]
public class Plugin : ToolkitMod { ... }
```

The repo's `NuGet.Config` maps `BepInEx.*`, `UnityEngine.Modules` and `Il2CppInterop.*` to `https://nuget.bepinex.dev/v3/index.json`; everything else comes from nuget.org.

## What the SDK does

- **Target frameworks** from `Editions`. A `TargetFramework` set elsewhere, such as in `Directory.Build.props`, is replaced.
- **Loader and Unity references.**
  - Steam: `BepInEx.Core` 5.4.21 and `UnityEngine.Modules` 2022.3.62 (both flow to a package's dependents, as the toolkit's always did), `BepInEx.Analyzers`, and the .NET Framework reference assemblies.
  - Game Pass: BepInEx 6 (`BepInEx.Core`, `BepInEx.Unity.IL2CPP`, `BepInEx.Unity.Common`), `Il2CppInterop.Runtime` and `.Common`, `0Harmony` (HarmonyX) and `SemanticVersioning`. They're compile references only, downloaded with `PackageDownload`, because `BepInEx.Unity.IL2CPP`'s own dependencies include a Cpp2IL build that no public feed has. Unity (`UnityEngine*.dll`) and the `Il2Cpp*` system assemblies come from `WobblyLife.Interop`.
- **`GameReference`**: game assemblies by file name, from the edition's package (or an install, below). Metadata:
  - `Edition="Steam"` or `"GamePass"` for an assembly only one edition has;
  - `Publicize="true|false"` overrides the default. On Steam, game assemblies are publicized and `Unity*` and `Rewired*` aren't.
  - A name that isn't there is a build error.
- **`IgnoresAccessChecksTo`** on the Steam build for the publicized game assemblies, so private game members compile and also run. Game Pass interop is public already.
- **The toolkit**: `<ToolkitVersion>` adds the `WobblyCWAN.ModdingToolkit` package at that version. It must be a plain `x.y.z`.
- **`MyPluginInfo`** in the root namespace: `PLUGIN_GUID`, `PLUGIN_NAME` and `PLUGIN_VERSION` (from `BepInExPluginGuid`, `Product` and `Version`, as BepInEx.PluginInfoProps did; remove that package), plus `TOOLKIT_MIN` when there's a `ToolkitVersion`.
  - On Steam, `TOOLKIT_MIN` is `"0.5.0"` (BepInEx 5 reads a minimum).
  - On Game Pass, it's `">=0.5.0"` (BepInEx 6 reads a plain version as exact).
- **Usings** (`WobblyGlobalUsings`):
  - both editions: `GameGuid`, which is `System.Guid` on Steam and `Il2CppSystem.Guid` on Game Pass;
  - Game Pass: `BepInEx.Unity.IL2CPP.Utils` (`StartCoroutine` on game MonoBehaviours) and `BepInEx.Unity.IL2CPP.Configuration` (`KeyboardShortcut`);
  - Game Pass, with the toolkit: `BaseUnityPlugin` is the toolkit's `UnityPlugin`.
- **Edition folders**: `.cs` files under a folder named `Mono` build only for Steam, and under `Il2Cpp` only for Game Pass. That's how edition-specific code avoids `#if`.
- **An analyzer slot**: any analyzer in the package's `analyzers/dotnet/cs/` runs on both editions. None ships yet.

## Settings

| Property | Default | |
|---|---|---|
| `Editions` | `Steam;GamePass` | `Steam` alone skips the Game Pass build |
| `ToolkitVersion` | (none) | the oldest toolkit the mod needs |
| `ToolkitPackageVersion` | `ToolkitVersion` | build against another package, e.g. a local dev pack, without changing `TOOLKIT_MIN` |
| `CwanModId` | `AssemblyName` | the catalog id: the folder under `BepInEx/plugins` and in the zips, and the zip names |
| `CwanNetkan` | `<CwanModId>.netkan` found from the project up to the repo root | the netkan CwanPack checks |
| `CwanPackDir` | `bin/cwan/` | where CwanPack writes the zips |
| `WobblyLifeDir` | | Steam game references from that install's `Managed` folder, publicized at build time |
| `GamePassDir` | | Game Pass game references from that install's `BepInEx/interop` |
| `StrictGameDir` | | Steam game references from that install as they are, not publicized: a private member is a compile error |
| `GameIgnoresAccessChecks` | `true` | `false`: GameLibs as they are, no `IgnoresAccessChecksTo` |
| `WobblyGlobalUsings` | `true` | `false`: none of the usings above |
| `EditionFolders` | `true` | `false`: `Mono/` and `Il2Cpp/` are ordinary folders |
| `GenerateMyPluginInfo` | `true` | |
| `WobblyLoaderReferences` | `true` | `false`: no BepInEx, Unity or interop references |
| `EnableWobblyAnalyzers` | `true` | |
| `BepInEx5Version`, `UnityModulesVersion`, `GameLibsVersion`, `BepInEx6Version`, `Il2CppInteropVersion`, `HarmonyXVersion`, `SemanticVersioningVersion`, `GameInteropVersion` | see `Sdk/Sdk.targets` | |

## Targets

- `dotnet build`: both editions, into `bin/<Configuration>/net472/` and `bin/<Configuration>/net6.0/`.
- `dotnet build -t:CwanPack`: `<CwanModId>-<Version>.zip` (Steam) and `<CwanModId>-IL2CPP-<Version>.zip` (Game Pass), each holding `<CwanModId>/` with the DLL, its pdb and xml when built, and the repo's license files.
  - Before building, it checks the netkan: every `ModdingToolkit` or `ModdingToolkit-IL2CPP` dependency must have `min_version` equal to `ToolkitVersion`, and no `max_version` or `version`.
  - Without a netkan it warns and skips the check.
- `dotnet build -t:Deploy -p:Edition=Steam|GamePass -p:GameDir=<install>`: builds that edition and copies it into `<install>/BepInEx/plugins/<CwanModId>/`. Without `GameDir`, it uses `WobblyLifeDir` (Steam) or `GamePassDir` (Game Pass).
- `-p:WobblyLifeDir=<install> -p:DeployToGame=true`: the older switch, which copies the Steam build after every build.

## Converting a project

1. `Sdk="WobblyCWAN.Sdk/<version>"` on the first line.
2. Remove these, which the SDK now owns:
   - `TargetFramework`;
   - the `BepInEx.Core`, `UnityEngine.Modules`, `BepInEx.PluginInfoProps`, `BepInEx.Analyzers`, `Microsoft.NETFramework.ReferenceAssemblies` and `WobblyLife.GameLibs` package references;
   - game `Reference`s and their `WobblyLifeDir` blocks (now `GameReference`);
   - the `DeployToGame` target.
3. Add `ToolkitVersion` in place of the toolkit package reference.
4. In the code, write `[BepInDependency(ModdingToolkitPlugin.PluginGuid, MyPluginInfo.TOOLKIT_MIN)]`.
5. In `NuGet.Config`, map `Il2CppInterop.*` to the BepInEx feed.
6. Until the mod builds for Game Pass, set `<Editions>Steam</Editions>`.

## This repo

- `Sdk/`: the SDK (`Sdk.props`, `Sdk.targets`, `PluginInfo.targets`, `Cwan.targets`), packed by `WobblyCWAN.Sdk.csproj`.
- `tools/pack-local.sh <feed>`: packs it into a folder feed and the NuGet cache, so `Sdk="WobblyCWAN.Sdk/<version>"` resolves before the package is on nuget.org. MSBuild resolves an SDK only through the project's own `NuGet.Config` or the cache.
- `tools/make-interop-package.sh <interop folder or zip> <version> <out>`: makes `WobblyLife.Interop` from the `BepInEx/interop` folder BepInEx 6 generates, with method bodies stripped.
- `tests/run.sh <nuget config>`: builds the test project in `tests/GameRefMod` and checks what the SDK produced.

License: 0BSD.
