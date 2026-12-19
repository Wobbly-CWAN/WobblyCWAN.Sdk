#!/usr/bin/env bash
# Builds tests/GameRefMod (no toolkit; game references; both editions; edition folders) with the SDK from the NuGet
# cache (tools/pack-local.sh first) and checks the outputs. Needs the dotnet SDK, unzip and strings.
#
#   tests/run.sh [nuget config]    a config with a source for WobblyLife.Interop, e.g. the local feed's dev config
set -uo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
proj="$here/GameRefMod/GameRefMod.csproj"
cfg=()
[ $# -ge 1 ] && cfg=("-p:RestoreConfigFile=$(realpath "$1")")
fails=0
check() { if eval "$2"; then echo "PASS $1"; else echo "FAIL $1"; fails=$((fails + 1)); fi; }
build() { dotnet build "$proj" -c Release "${cfg[@]}" "$@" > "$here/last-build.log" 2>&1; }
out="$here/GameRefMod/bin/Release"

rm -rf "$here/GameRefMod/bin" "$here/GameRefMod/obj"
# Facepunch.Steamworks.Win64 (Edition="Steam") isn't in the interop: a Game Pass build that took it would fail here.
check "both editions build" 'build -warnaserror'
check "Steam DLL" '[ -f "$out/net472/GameRefMod.dll" ]'
check "Game Pass DLL" '[ -f "$out/net6.0/GameRefMod.dll" ]'
check "Steam build took Mono/, not Il2Cpp/" 'strings -e l "$out/net472/GameRefMod.dll" | grep -qx " Steam"'
check "Game Pass build took Il2Cpp/, not Mono/" 'strings -e l "$out/net6.0/GameRefMod.dll" | grep -qx " GamePass"'
check "Steam build has IgnoresAccessChecksTo" 'grep -aq IgnoresAccessChecksToAttribute "$out/net472/GameRefMod.dll"'
check "Game Pass build has no IgnoresAccessChecksTo" '! grep -aq IgnoresAccessChecksToAttribute "$out/net6.0/GameRefMod.dll"'
check "Game Pass build references BepInEx 6" 'grep -aq "BepInEx.Unity.IL2CPP" "$out/net6.0/GameRefMod.dll"'
check "MyPluginInfo has the GUID and no TOOLKIT_MIN" 'grep -q "PLUGIN_GUID = \"test.gamerefmod\"" "$here/GameRefMod/obj/Release/net6.0/MyPluginInfo.cs" && ! grep -q TOOLKIT_MIN "$here/GameRefMod/obj/Release/net6.0/MyPluginInfo.cs"'

rm -rf "$here/pack"
check "CwanPack" 'build -t:CwanPack -p:CwanPackDir="$here/pack"'
check "Steam zip holds GameRefMod/GameRefMod.dll" 'unzip -l "$here/pack/GameRefMod-1.2.3.zip" | grep -q " GameRefMod/GameRefMod.dll"'
check "Game Pass zip holds GameRefMod/GameRefMod.dll" 'unzip -l "$here/pack/GameRefMod-IL2CPP-1.2.3.zip" | grep -q " GameRefMod/GameRefMod.dll"'
rm -rf "$here/pack"

check "Editions=Steam is one plain target (TargetPath set)" '[ -n "$(dotnet msbuild "$proj" -p:Editions=Steam -getProperty:TargetPath)" ]'
check "an unknown edition is an error" '! build -p:Editions=Xbox && grep -q "the editions are Steam and GamePass" "$here/last-build.log"'
check "a toolkit version with a suffix is an error" '! build -p:ToolkitVersion=0.5.0-dev.1 && grep -q "plain x.y.z" "$here/last-build.log"'
check "Deploy without a game folder is an error" '! build -t:Deploy -p:Edition=Steam && grep -q "Deploy needs the game folder" "$here/last-build.log"'

# The analyzer: on both editions' builds, quiet with Editions=Steam (no Game Pass build).
trap_proj="$here/TrapMod/TrapMod.csproj"
trap_build() { rm -rf "$here/TrapMod/bin" "$here/TrapMod/obj"; dotnet build "$trap_proj" -c Release "${cfg[@]}" "$@" > "$here/last-build.log" 2>&1; }
sdk_ver=$(sed -n 's#.*<Version>\(.*\)</Version>.*#\1#p' "$here/../WobblyCWAN.Sdk.csproj")
check "the cached package carries the analyzer" '[ -f "${NUGET_PACKAGES:-$HOME/.nuget/packages}/wobblycwan.sdk/$sdk_ver/analyzers/dotnet/cs/WobblyCWAN.Analyzers.dll" ]'
check "CWAN006 on the Steam build" 'trap_build && grep -q "Trap.cs.*warning CWAN006.*TargetFramework=net472" "$here/last-build.log"'
check "CWAN006 on the Game Pass build" 'grep -q "Trap.cs.*warning CWAN006.*TargetFramework=net6.0" "$here/last-build.log"'
check "no CWAN warnings with Editions=Steam" 'trap_build -p:Editions=Steam && ! grep -q "warning CWAN" "$here/last-build.log"'
check "EnableWobblyAnalyzers=false turns it off" 'trap_build -p:EnableWobblyAnalyzers=false && ! grep -q "warning CWAN" "$here/last-build.log"'
rm -rf "$here/TrapMod/bin" "$here/TrapMod/obj"

rm -f "$here/last-build.log"
echo "$fails failed"
[ "$fails" -eq 0 ]
