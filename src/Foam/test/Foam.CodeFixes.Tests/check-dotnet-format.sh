#!/usr/bin/env bash
# Test discovery from the packed analyzer directory, not a project reference.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cd "$root"
dotnet pack src/Foam -c Release --no-restore -o "$work/feed" -m:1
cp "$root/../../global.json" "$work/"
export NUGET_PACKAGES="$work/packages"
cd "$work"
mkdir Consumer
cd Consumer
cat > Consumer.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Foam" Version="0.1.0" />
  </ItemGroup>
</Project>
PROJECT
cat > Steps.cs <<'SOURCE'
using Foam;

namespace Sample;

public static partial class S
{
    [Step]
    public sealed partial record Load
    {
        private Result<int> Execute() => Flow.Ok(1);
    }
}

[Step]
public sealed partial record Read
{
    private IStep<int> Execute() => S.Load().Map(x => S.Load()).Then(x => S.Load());
}
SOURCE
sed 's/\.Map(/.Then(/' Steps.cs > "$work/expected.cs"
dotnet restore --source "$work/feed"
package="$NUGET_PACKAGES/foam/0.1.0/analyzers/dotnet/cs"
printf '%s\n' "$package"/*.dll | diff -u <(printf '%s\n' "$package/Foam.Analyzers.dll" "$package/Foam.CodeFixes.dll") -
# A generator error can hide the analyzer's FOAM205 during a compiler build.
if dotnet build --no-restore -m:1 > "$work/before.log" 2>&1 || ! grep -Eq 'error FOAM(201|205):' "$work/before.log"; then
    cat "$work/before.log"
    echo 'Expected the unfixed projection to fail the build.' >&2
    exit 1
fi

dotnet format analyzers Consumer.csproj --no-restore --diagnostics FOAM205 --severity info --verbosity diagnostic
diff -u "$work/expected.cs" Steps.cs
dotnet build --no-restore -m:1
echo 'Verified FOAM205 is fixed by dotnet format from the Foam package.'
