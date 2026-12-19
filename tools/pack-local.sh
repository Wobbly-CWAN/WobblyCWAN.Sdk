#!/usr/bin/env bash
# Packs the SDK into a local folder feed and puts it into the NuGet cache, so Sdk="WobblyCWAN.Sdk/<version>" resolves
# before the package is on nuget.org. MSBuild's SDK resolver reads only the project's own NuGet.Config, which has no local
# feed, but it finds a package that is already in the cache.
#
#   tools/pack-local.sh <feed dir>
#
# Re-packing the same version replaces that version in the cache.
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
feed="${1:?usage: $0 <feed dir>}"
mkdir -p "$feed"; feed=$(cd "$feed" && pwd)
ver=$(dotnet msbuild "$repo/WobblyCWAN.Sdk.csproj" -getProperty:Version)
dotnet pack "$repo/WobblyCWAN.Sdk.csproj" -c Release -o "$feed" >/dev/null
cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}/wobblycwan.sdk/$ver"
rm -rf "$cache"   # derived from the nupkg in the feed; the restore below extracts it again

work=$(mktemp -d /tmp/wobbly-sdk-seed-XXXXXX)
trap 'rm -rf "$work"' EXIT
printf '<configuration><packageSources><clear /><add key="local" value="%s" /></packageSources></configuration>\n' "$feed" > "$work/NuGet.Config"
printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup><ItemGroup><PackageDownload Include="WobblyCWAN.Sdk" Version="[%s]" /></ItemGroup></Project>\n' "$ver" > "$work/seed.csproj"
dotnet restore "$work/seed.csproj" --configfile "$work/NuGet.Config" >/dev/null
[ -f "$cache/Sdk/Sdk.targets" ] || { echo "WobblyCWAN.Sdk $ver didn't reach $cache" >&2; exit 1; }
echo "WobblyCWAN.Sdk $ver -> $feed, cached in $cache"
