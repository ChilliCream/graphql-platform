#!/usr/bin/env bash
# Run with the absolute path to a feed containing the Foam 0.1.0 nupkg.
set -euo pipefail
feed="$1"
root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
cp "$root/../../global.json" "$work/"
export NUGET_PACKAGES="$work/packages"
cd "$work"
cat > Consumer.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="Foam" Version="0.1.0" /></ItemGroup>
</Project>
PROJECT
cat > Steps.cs <<'SOURCE'
using Foam;
[Step] public partial record Value(int X) { private int Execute() => X; }
[Step] public partial record Pipeline
{
    private static string? MaybeNull(int x) => x == 0 ? "ok" : null;
    private IStep<int> Execute() => Steps.Value(3).Map(x => MaybeNull(x).Length);
}
SOURCE
cat > .editorconfig <<'CONFIG'
root = true

[Steps.cs]
dotnet_diagnostic.CS8602.severity = none
CONFIG
dotnet restore --source "$feed" -m:4
dotnet build --no-restore -m:4
