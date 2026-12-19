#!/usr/bin/env bash
# Builds WobblyLife.Interop, the Game Pass edition's compile references: the interop assemblies BepInEx 6 generates for
# the game (BepInEx/interop/), with every method body stripped. The SDK references it on net6.0 as the Steam edition
# references WobblyLife.GameLibs.
#
#   tools/make-interop-package.sh <interop folder or zip> <version> <output dir>
#
# Version: the game version, plus a suffix while it's only local (1.2.0-local.1). Needs the dotnet SDK and unzip.
# Reads the input, writes only <output dir>/WobblyLife.Interop.<version>.nupkg.
set -euo pipefail
in="${1:?usage: $0 <interop folder or zip> <version> <output dir>}"
ver="${2:?usage: $0 <interop folder or zip> <version> <output dir>}"
out="${3:?usage: $0 <interop folder or zip> <version> <output dir>}"
mkdir -p "$out"; out=$(cd "$out" && pwd)

work="$(mktemp -d /tmp/wobbly-interop-XXXXXX)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/in" "$work/pkg/ref/net6.0"
if [ -d "$in" ]; then cp "$in"/*.dll "$work/in/"; else unzip -q -j "$in" '*.dll' -d "$work/in"; fi
n_in=$(ls "$work/in" | wc -l)
[ "$n_in" -gt 0 ] || { echo "no DLLs in $in" >&2; exit 1; }

printf '<configuration><packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>\n' > "$work/NuGet.Config"
dotnet tool install BepInEx.AssemblyPublicizer.Cli --version 0.4.3 --tool-path "$work/tool" --configfile "$work/NuGet.Config" >/dev/null
# --strip-only keeps visibility as generated (the interop is public already) and replaces bodies with `throw null`.
"$work/tool/assembly-publicizer" "$work"/in/*.dll --strip-only --output "$work/pkg/ref/net6.0" --overwrite >/dev/null
n_out=$(ls "$work/pkg/ref/net6.0" | wc -l)
[ "$n_out" -eq "$n_in" ] || { echo "stripped $n_out of $n_in assemblies" >&2; exit 1; }

cat > "$work/pkg/WobblyLife.Interop.nuspec" <<NUSPEC
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>WobblyLife.Interop</id>
    <version>$ver</version>
    <authors>Wobbly-CWAN</authors>
    <description>Compile references for Wobbly Life mods on PC Game Pass (IL2CPP): the game's interop assemblies as BepInEx 6 generates them, method bodies stripped. API only, no game code. Referenced by WobblyCWAN.Sdk.</description>
    <tags>wobbly-life bepinex il2cpp reference</tags>
    <projectUrl>https://github.com/Wobbly-CWAN/WobblyCWAN.Sdk</projectUrl>
  </metadata>
  <files>
    <file src="ref/net6.0/*.dll" target="ref/net6.0" />
  </files>
</package>
NUSPEC
cat > "$work/pkg/pack.csproj" <<'PROJ'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <NuspecFile>WobblyLife.Interop.nuspec</NuspecFile>
    <NoWarn>$(NoWarn);NU5128;NU5131;NU5105</NoWarn>
    <EnableDefaultItems>false</EnableDefaultItems>
  </PropertyGroup>
</Project>
PROJ
dotnet pack "$work/pkg/pack.csproj" -o "$out" --configfile "$work/NuGet.Config" >/dev/null
echo "WobblyLife.Interop $ver: $n_out assemblies -> $out/WobblyLife.Interop.$ver.nupkg"
