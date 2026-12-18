#!/usr/bin/env bash
# Always pack afresh, restore only that package into an isolated consumer/cache.
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
version=${1:-0.1.0-smoke}
python3 "$root/scripts/release.py" version "core-v$version" --component core >/dev/null
temp=$(mktemp -d "${TMPDIR:-/tmp}/stroem-core.XXXXXXXX")
# Environment variables and generated XML are not subject to Git Bash path conversion.
if command -v cygpath >/dev/null 2>&1; then temp=$(cygpath -m "$temp"); fi
trap 'rm -rf -- "$temp"' EXIT
feed="$temp/feed"
mkdir -p "$feed" "$temp/consumer"
dotnet pack "$root/src/Stroem.Core/Stroem.Core.csproj" -c Release -o "$feed" -p:Version="$version"
cp "$root/tests/PackageConsumer/Program.cs" "$temp/consumer/Program.cs"
cat > "$temp/consumer/consumer.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="Stroem.Core" Version="$version" /></ItemGroup>
</Project>
XML
# Clear inherited sources and use a brand-new package directory; no NuGet.org.
cat > "$temp/NuGet.Config" <<XML
<configuration><packageSources><clear /><add key="local" value="$feed" /></packageSources></configuration>
XML
NUGET_PACKAGES="$temp/cache" dotnet restore "$temp/consumer/consumer.csproj" --configfile "$temp/NuGet.Config"
NUGET_PACKAGES="$temp/cache" dotnet run --project "$temp/consumer/consumer.csproj" -c Release --no-restore
if [[ $# -ge 2 ]]; then
  mkdir -p -- "$2"
  cp -- "$feed/Stroem.Core.$version.nupkg" "$2/"
fi
