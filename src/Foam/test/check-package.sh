#!/usr/bin/env bash
# Run after restoring the solution. Test the nupkg without project references
# or a previously cached copy of the same version.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cd "$root"
dotnet pack src/Foam -c Release --no-restore -o "$work/feed" -m:1
dotnet pack src/Foam.AspNetCore -c Release --no-restore -o "$work/feed" -m:1
dotnet pack src/Foam.Resilience -c Release --no-restore -o "$work/feed" -m:1
dotnet pack src/Foam.Testing/Foam.Testing.csproj -c Release --no-restore -o "$work/feed" -m:1
dotnet pack src/Foam.Testing/Compilation/Foam.Testing.Compilation.csproj -c Release --no-restore -o "$work/feed" -m:1

# Give each run a private Mocha version; the restore below only resolves Mocha from this feed.
mocha_version="0.0.0-foam-smoke.r${work##*.}"
mocha_version="${mocha_version,,}"
mocha_packages=(Mocha.Abstractions Mocha.Mediator.Abstractions Mocha.Utilities Mocha.Mediator)
pack_start=$SECONDS
for name in "${mocha_packages[@]}"; do
    dotnet pack "../Mocha/src/$name/$name.csproj" -c Release --no-restore -o "$work/feed" -m:1 \
        -p:PackageVersion="$mocha_version"
done
printf 'Packed Mocha %s in %ss.\n' "$mocha_version" "$((SECONDS - pack_start))"

cp "$root/../../global.json" "$work/"
export DOTNET_CLI_HOME="$work/home"
cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
export NUGET_PACKAGES="$work/packages"
export DOTNET_NOLOGO=1
cd "$work"
dotnet new console --no-restore --framework net11.0 -o Consumer
cd Consumer
dotnet add package Foam --version 0.1.0 --source "$work/feed"
features="$(dotnet msbuild -getProperty:Features)"
if [[ "$features" == *runtime-async* ]]; then
    echo 'Expected the Foam package consumer to build without runtime async.'
    exit 1
fi
if grep -Eqi 'Foam[.]AspNetCore|Foam[.]Resilience|Foam[.]Testing|Mocha[.]Mediator' obj/project.assets.json; then
    echo 'Core pulled in an optional package.'
    exit 1
fi

# Check the instructions available to someone with only the package.
package="$NUGET_PACKAGES/foam/0.1.0"
docs="$package/docs"
for entry in index.md diagnostics/foam401.md \
    agents/{SKILL,composition,conditions,diagnostics,endpoints,hotchocolate,mocha,observing}.md \
    agents/{recovery,refactoring,resources,running,testing,wrappers}.md \
    composition/when-all.md observing-steps.md testing.md architecture.md llms.txt; do
    if [[ ! -f "$docs/$entry" ]]; then
        echo "Missing package entry: docs/$entry"
        exit 1
    fi
done
if [[ "$(dotnet msbuild -getProperty:FoamDocsPath)" != "$docs/" ]]; then
    echo 'FoamDocsPath does not point to the installed documentation.'
    exit 1
fi

# Agents read the pages as plain text. Outside code, no page contains a component of the website or a dead relative link.
find "$package/README.md" "$docs" -type f -exec awk '
    FNR == 1 { code = 0; folder = FILENAME; sub(/[^\/]*$/, "", folder) }
    /^ *```/ { code = !code; next }
    code { next }
    { gsub(/`[^`]*`/, "") }
    match($0, /<\/?[A-Z][A-Za-z]*( [^>]*)?>/) { print FILENAME ": website tag " substr($0, RSTART, RLENGTH) }
    {
        while (match($0, /\]\([^)]+\)/)) {
            link = substr($0, RSTART + 2, RLENGTH - 3)
            $0 = substr($0, RSTART + RLENGTH)
            sub(/#.*/, "", link)
            if (link == "" || link ~ /^[a-z]+:/) { continue }
            if ((getline line < (folder link)) < 0) { print FILENAME ": dead link " link }
            close(folder link)
        }
    }' {} + > docs-problems.txt
if [[ -s docs-problems.txt ]]; then
    cat docs-problems.txt
    exit 1
fi

guide="$package/README.md"
awk '/^```csharp$/ { block++; next } /^```$/ { blockEnd = block; next }
    block > blockEnd { print > ("part" block ".txt") }' "$guide"
cp part1.txt Program.cs
dotnet build --no-restore -m:1 -v:n > build.log 2>&1 || { cat build.log; exit 1; }
if [[ "$(grep -Fc "Foam docs: $docs/" build.log)" != 1 ]]; then
    cat build.log
    echo 'Expected the installed documentation path once at normal verbosity.'
    exit 1
fi
dotnet run --no-build > actual.txt
printf 'Draft\nProject 2 is missing\n' > expected.txt
diff -u expected.txt actual.txt
sed '/^var executor = /r part3.txt' part1.txt > Program.cs
cat part2.txt >> Program.cs
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
printf 'Draft\nDraft\nProject 2 is missing\n' > expected.txt
diff -u expected.txt actual.txt

cat > DeadlineProbe.cs <<'PROBE'
using Foam;
static class DeadlineProbe
{
    public static IStep<int> Wrap(IStep<int> next) => next.Timeout(TimeSpan.FromSeconds(1));
}
PROBE
if dotnet build --no-restore -m:1 > build.log 2>&1 || ! grep -q 'error CS1061' build.log; then
    cat build.log
    exit 1
fi
mv DeadlineProbe.cs "$work/"

# Run the programs of the installed guides: the tutorial, and the agent page for ForEach, WhenAll, ParallelForEach and
# Validate, which continues the project of SKILL.md.
page_output() {
    awk '/^```text( wrap)?$/ { block = 1; next } block && /^```$/ { exit } block' "$1"
}
page_files() {
    awk '/^```csharp$/ { first = 1; next }
        /^```$/ { first = 0; file = ""; next }
        first { first = 0; if ($0 ~ /^\/\/ [A-Za-z]+\.cs$/) file = $2; next }
        file { print > file }' "$1"
}
mkdir -p "$work/Guides"/{FirstStep,Composition}
cd "$work/Guides/FirstStep"
awk '/^LINQ:$/ { skip = 1 } /^Fluent:$/ { skip = 0 } skip { next }
    /^```csharp$/ { block = 1; code = ""; next }
    block && /^```$/ {
        block = 0
        if (code ~ /new StepExecutor/) { printf "%s", code > "Program.cs"; exit }
        printf "%s\n", code > "Steps.cs"
    }
    block { code = code $0 "\n" }' "$docs/first-step.md"
page_output "$docs/first-step.md" > expected.txt
cd "$work/Guides/Composition"
page_files "$docs/agents/SKILL.md"
rm Program.cs
page_files "$docs/agents/composition.md"
page_output "$docs/agents/composition.md" > expected.txt
for name in FirstStep Composition; do
    echo "Checking packaged guide: $name"
    cd "$work/Guides/$name"
    test -s Program.cs
    test -s expected.txt
    cat > "$name.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Foam" Version="0.1.0" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="11.0.0" />
  </ItemGroup>
</Project>
PROJECT
    dotnet restore --source "$work/feed" --source "$cache" -p:NuGetAudit=false -m:1
    dotnet build --no-restore -m:1
    dotnet run --no-build > actual.txt
    diff -u expected.txt actual.txt
    cat actual.txt
done
cd "$work/Consumer"

cp "$root"/examples/Projects/{*.cs,*/*.cs} .
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
cat > expected.txt <<'OUTPUT'
Before: Draft
Renamed to Launch
Project 2 is read-only
Project 3 is missing
Launch
Preview
Plan: Then
OUTPUT
diff -u expected.txt actual.txt

# The packaged suppressor defers the authored open switch to its exact plan copy.
cat > Exhaustive.cs <<'EXHAUSTIVE'
using Foam;
using static Foam.Flow;

namespace Exhaustiveness;

public sealed record Missing;
public sealed record Denied;

[Step]
public sealed partial record Load(bool Exists)
{
    private Result<int> Execute() => Exists ? Error(new Denied()) : Error(new Missing());
}

[Step]
public sealed partial record Recover(bool Exists)
{
    private IStep<int> Execute() => new Load(Exists).OrElse(error => error switch
    {
        Missing => Ok(1),
        Denied => Ok(2)
    });
}
EXHAUSTIVE
dotnet build --no-restore -m:4 -p:TreatWarningsAsErrors=true

# Check that a per-file .editorconfig also silences a warning in its generated copy.
bash "$root/test/Foam.Analyzers.Tests/check-mapped-warnings.sh" "$work/feed"

# The generator reports the catalog ID for a missing check.
sed '/where Projects.CanWrite(project)/d' "$root/examples/Projects/Compositions/RenameProject.cs" > RenameProject.cs
if dotnet build --no-restore -m:1 > build.log 2>&1 || ! grep -q 'error FOAM401' build.log; then
    cat build.log
    exit 1
fi

# The separate diagnostic analyzer must see a step nested in a projection.
cp "$root/examples/Projects/Compositions/RenameProject.cs" .
cat > Broken.cs <<'BROKEN'
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record Broken(int Id)
{
    private IStep<Projects.GetById> Execute()
        => Projects.GetById(Id).Map(project => Projects.GetById(project.Id));
}
BROKEN
if dotnet build --no-restore -m:1 > build.log 2>&1 || ! grep -q 'error FOAM205' build.log; then
    cat build.log
    exit 1
fi

# Run the installed endpoint example with only Foam.AspNetCore as a direct dependency.
(
    cd "$work"
    dotnet new web --no-restore --framework net11.0 -o Web
    cd Web
    dotnet add package Foam.AspNetCore --version 0.1.0 --source "$work/feed"
    guide="$NUGET_PACKAGES/foam.aspnetcore/0.1.0/README.md"
    awk '/^```csharp$/ { code = 1; next } /^```$/ { code = 0 } code' "$guide" > Program.cs
    dotnet build --no-restore -m:2
    dotnet bin/Debug/net11.0/Web.dll --urls http://127.0.0.1:0 > server.log 2>&1 &
    server=$!
    trap 'kill "$server" 2>/dev/null || true; wait "$server" 2>/dev/null || true' EXIT
    for ((attempt = 0; ; attempt++)); do
        base=$(sed -nE 's/.*Now listening on: (http:\/\/127\.0\.0\.1:[0-9]+).*/\1/p' server.log)
        if [[ -n "$base" ]]; then
            break
        fi
        if ! kill -0 "$server" 2>/dev/null || ((attempt >= 200)); then
            cat server.log >&2
            exit 1
        fi
        sleep 0.1
    done
    for id in 1 2; do
        curl -sS --max-time 5 -w ' %{http_code}\n' "$base/products/$id" >> actual.txt
    done
    printf '%s\n' '{"id":1,"name":"Desk"} 200' '{"id":2} 404' > expected.txt
    diff -u expected.txt actual.txt
)

# Install only the optional package. Its transitive Foam dependency must
# provide both the runtime and the compiler to a clean consumer.
cd "$work"
dotnet new console --no-restore --framework net11.0 -o Optional
cd Optional
dotnet add package Foam.Resilience --version 0.1.0 --source "$work/feed"
guide="$NUGET_PACKAGES/foam.resilience/0.1.0/README.md"
awk '/^```csharp$/ { code = 1; next } /^```$/ { code = 0 } code' "$guide" > Program.cs
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
printf 'Ready (2 calls)\n' > expected.txt
diff -u expected.txt actual.txt

# An unmatched retry filter leaves the original failure untouched.
sed -i 's/On<Busy>/On<InvalidOperationException>/' Program.cs
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
printf 'Busy (1 call)\n' > expected.txt
diff -u expected.txt actual.txt

# The error switch rejects a case the source cannot produce.
sed -i 's/\.Retry(On<InvalidOperationException>(RetrySchedule()));/.Retry(On<Busy>(RetrySchedule())).OrElse(error => error switch { InvalidOperationException => Ok("unexpected"), _ => error });/' Program.cs
if dotnet build --no-restore -m:1 > build.log 2>&1 || ! grep -q 'error CS8121' build.log; then
    cat build.log
    exit 1
fi

cp "$root"/examples/Transactions/{*.cs,*/*.cs} .
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
cat > expected.txt <<'OUTPUT'
1: Existing (begin, find, commit, release)
2: New (begin, begin, find, stage, commit, release)
3: invalid name (begin, find, release)
4: commit failed (begin, find, stage, commit, release)
Project 4 persisted: False
OUTPUT
diff -u expected.txt actual.txt
cd "$work"
dotnet new console --no-restore --framework net11.0 -o Testing
cd Testing
dotnet add package Foam.Testing --version 0.1.0 --source "$work/feed"
test -f "$NUGET_PACKAGES/foam.testing/0.1.0/README.md"
cat > Program.cs <<'PROGRAM'
using Foam;
using Foam.Testing;

// arrange
var replacement = ReadNumber.Replace(async (step, _) => step.Number + 1);
var log = new CallLog();
var executor = new StepExecutor(new StepRuntime([log], [replacement]));

// act
var result = await executor.ExecuteAsync(new Lookup(42));
var parity = await PlanParity.CompareAsync(Lookup.Plan, () => new(new Lookup(42), default));
var assumed = await new StepExecutor().ExecuteAsync(new Double(4).Assume<Even>());

// assert
parity.EnsureEquivalent();
Console.WriteLine(result.Value);
Console.WriteLine(assumed.Value);
Console.WriteLine(string.Join(", ", log.Calls));
Console.WriteLine($"Compiled: {parity.HasCompiledRoot}");

[Step]
public sealed partial record ReadNumber(int Number)
{
    private Result<int> Execute() => Flow.Ok(Number);
}

[Step]
public sealed partial record Lookup(int Number)
{
    private IStep<int> Execute() => new ReadNumber(Number);
}

public sealed class Even;

[Step]
public sealed partial record Double([Requires<Even>] int Number)
{
    private int Execute() => Number * 2;
}
PROGRAM
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
printf '43\n8\nLookup { Number = 42 }, ReadNumber { Number = 42 }\nCompiled: True\n' > expected.txt
diff -u expected.txt actual.txt

cd "$work"
dotnet new console --no-restore --framework net11.0 -o Compilation
cd Compilation
# Resolve Foam and Mocha only from this run's feed, even if the cache has the same version.
ln -s "$cache" "$work/restore-cache"
cat > NuGet.Config <<'CONFIG'
<configuration>
  <packageSources>
    <add key="feed" value="../feed" />
    <add key="cache" value="../restore-cache" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="feed">
      <package pattern="Foam" />
      <package pattern="Foam.*" />
      <package pattern="Mocha.*" />
    </packageSource>
    <packageSource key="cache">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
CONFIG
dotnet add package Foam.Testing.Compilation --version 0.1.0 --no-restore
dotnet restore --configfile NuGet.Config -p:NuGetAudit=false -m:1
guide="$NUGET_PACKAGES/foam.testing.compilation/0.1.0/README.md"
awk '/^```csharp$/ { code = 1; next } /^```$/ { code = 0 } code' "$guide" > Program.cs
dotnet build --no-restore -m:1
dotnet run --no-build

# Change the README step to a static Execute, which Foam rejects.
sed -i 's/private Result<int> Execute() => Flow.Ok(Number);/private static Result<int> Execute() => Flow.Ok(0);/;
    s/result.ShouldHaveNoFoamDiagnostics();/Console.WriteLine(string.Join(", ", result.Diagnostics.Select(diagnostic => diagnostic.Id)));/' Program.cs
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
printf 'FOAM102\n' > expected.txt
diff -u expected.txt actual.txt

# The feature and host also work in one project without Mocha.Analyzers.
mkdir "$work/Mocha"
cd "$work/Mocha"
cat > Mocha.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Foam" Version="0.1.0" />
    <PackageReference Include="Mocha.Mediator" Version="[MOCHA_SMOKE_VERSION]" />
  </ItemGroup>
</Project>
PROJECT
sed -i "s/MOCHA_SMOKE_VERSION/$mocha_version/" Mocha.csproj
dotnet restore --configfile "$work/Compilation/NuGet.Config" -p:NuGetAudit=false -m:1
for name in "${mocha_packages[@]}"; do
    id="${name,,}"
    if ! cmp -s "$work/feed/$name.$mocha_version.nupkg" \
        "$NUGET_PACKAGES/$id/$mocha_version/$id.$mocha_version.nupkg"; then
        printf 'Expected %s %s from the private feed.\n' "$name" "$mocha_version" >&2
        exit 1
    fi
done
printf 'Restored %s Mocha packages from the private feed.\n' "${#mocha_packages[@]}"
cat > Projects.cs <<'PROJECTS'
using Foam;
using static Foam.Flow;

[assembly: Mocha.Mediator.MediatorModule("Project")]

namespace Projects;

public sealed record Project(string Name);
public sealed record Missing;

public sealed class ProjectStore
{
    public Project Current { get; set; } = new("Draft");

    public int ReadCount { get; private set; }

    public void RecordRead() => ReadCount++;
}

[Step]
public sealed partial record GetProject(int Id) : Mocha.Mediator.IQuery<GetProject.Result>
{
    private Result<Project> Execute(ProjectStore store) => Id == 1 ? Ok(store.Current) : Error(new Missing());
}
PROJECTS
cat > Program.cs <<'PROGRAM'
using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using Projects;

var services = new ServiceCollection();
services.AddScoped<ProjectStore>();
services.AddMediator().AddProjectSteps();

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var sender = scope.ServiceProvider.GetRequiredService<ISender>();

GetProject.Result result = await sender.QueryAsync(new GetProject(1));
Console.WriteLine(result switch
{
    Project project => project.Name,
    Missing => "Project is missing"
});
PROGRAM
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
echo 'Draft' > expected.txt
diff -u expected.txt actual.txt

cat > RecordProjectRead.cs <<'COMMAND'
using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record RecordProjectRead : Mocha.Mediator.ICommand
{
    private Result<Unit> Execute(ProjectStore store)
    {
        store.RecordRead();
        return Ok();
    }
}
COMMAND
cat >> Program.cs <<'PROGRAM'
await sender.SendAsync(new RecordProjectRead());
var store = scope.ServiceProvider.GetRequiredService<ProjectStore>();
if (store.ReadCount != 1)
{
    throw new InvalidOperationException("The void command did not update the scoped store.");
}
PROGRAM
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
diff -u expected.txt actual.txt

mv Projects.cs "$work/Guide.cs"
mv RecordProjectRead.cs "$work/"
cp "$root"/examples/Mocha/{Host,Features,Features/Projects}/*.cs .
dotnet build --no-restore -m:1
dotnet run --no-build > actual.txt
echo 'Draft, Missing, Launch, InvalidName, Missing, Launch' > expected.txt
diff -u expected.txt actual.txt
sed -i 's/Mocha.Mediator.ICommand<RenameProject.Result>/Mocha.Mediator.ICommand<string>/' RenameProject.cs
if dotnet build --no-restore -m:1 > build.log 2>&1 || ! grep -q 'error FOAM601' build.log; then
    cat build.log
    exit 1
fi

# A host checks the steps of the projects it references, not those of packages. The host gets Foam only through
# its project reference. Both libraries have the same step, which needs a service of its library. The host also
# closes a generic step of the project and calls a step of the package. Those two are checked at the calls.
startup="$work/Startup"
mkdir -p "$startup"/{Library,Packaged,Host}
cd "$startup"
for name in Library Packaged; do
    cat > "$name/$name.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Foam" Version="0.1.0" />
  </ItemGroup>
</Project>
PROJECT
    cat > "$name/Steps.cs" <<STEPS
using Foam;

namespace $name;

public interface ICatalog;

[Step]
public sealed partial record CountProducts
{
    private int Execute(ICatalog catalog) => 1;
}
STEPS
done
cat >> Library/Steps.cs <<'STEPS'

public interface IStore<T>;

[Step]
public sealed partial record ReadStore<T>
{
    private int Execute(IStore<T> store) => 2;
}
STEPS
cat >> Packaged/Steps.cs <<'STEPS'

public interface IPriceList;

[Step]
public sealed partial record ReadPrices
{
    private int Execute(IPriceList prices) => 3;
}
STEPS
cat > Host/Host.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Library/Library.csproj" />
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="11.0.0" />
    <PackageReference Include="Packaged" Version="1.0.0" />
  </ItemGroup>
</Project>
PROJECT
cat > Host/Program.cs <<'PROGRAM'
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
var foam = builder.Services.AddFoam();
if (args.Contains("validate"))
{
    foam.ValidateOnStart();
}

if (args.Contains("register"))
{
    builder.Services.AddSingleton<Library.ICatalog, Catalog>();
    builder.Services.AddSingleton<Library.IStore<Order>, Catalog>();
    builder.Services.AddSingleton<Packaged.IPriceList, Catalog>();
}

using var host = builder.Build();
try
{
    await host.StartAsync();
    Console.WriteLine($"Started next to {typeof(Packaged.CountProducts).FullName}");
    await host.StopAsync();
}
catch (InvalidOperationException error)
{
    Console.WriteLine(error.Message);
}

sealed class Order;

sealed class Catalog : Library.ICatalog, Library.IStore<Order>, Packaged.IPriceList;

[Step]
sealed partial record ReadOrders
{
    private IStep<int> Execute() => new Library.ReadStore<Order>();
}

[Step]
sealed partial record ReadPackagedPrices
{
    private IStep<int> Execute() => new Packaged.ReadPrices();
}
PROGRAM
dotnet restore Packaged --source "$work/feed" --source "$cache" -p:NuGetAudit=false -m:1
dotnet pack Packaged -c Release --no-restore -o "$startup/feed" -m:1
cd Host
dotnet restore --source "$work/feed" --source "$startup/feed" --source "$cache" -p:NuGetAudit=false -m:1
dotnet build --no-restore -m:1
dotnet run --no-build -- validate > actual.txt
for missing in \
    "[FOAM928] Services needed by the application's steps are not registered. " \
    "No service of type 'Library.ICatalog' is registered for 'Library.CountProducts' at Steps.cs(" \
    "No service of type 'Library.IStore<Order>' is registered for 'Library.ReadStore<Order>' at Program.cs(" \
    "No service of type 'Packaged.IPriceList' is registered for 'Packaged.ReadPrices' at Program.cs("; do
    if ! grep -Fq "$missing" actual.txt || grep -Fq Packaged.ICatalog actual.txt; then
        cat actual.txt
        exit 1
    fi
done
echo 'Started next to Packaged.CountProducts' > expected.txt
dotnet run --no-build > actual.txt
diff -u expected.txt actual.txt
dotnet run --no-build -- validate register > actual.txt
diff -u expected.txt actual.txt

# Hot Chocolate imports GreenDonut globally, whose Result<TValue> makes Foam's Result<T> ambiguous. Foam turns off
# only that using, unless the project asks for it. The second project gets Foam only through its project reference.
declare -A references=(
    [AspNetCore]='<PackageReference Include="Foam" Version="0.1.0" />'
    [AzureFunctions]='<ProjectReference Include="../../Startup/Library/Library.csproj" />'
)
for name in AspNetCore AzureFunctions; do
    echo "Checking global usings: HotChocolate.$name"
    mkdir -p "$work/HotChocolate/$name"
    cd "$work/HotChocolate/$name"
    files="$root/../HotChocolate/$name/src/MSBuild/HotChocolate.$name"
    cat > "$name.csproj" <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="$files.props" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    ${references[$name]}
  </ItemGroup>
  <Import Project="$files.targets" />
</Project>
PROJECT
    dotnet restore --source "$work/feed" --source "$cache" -p:NuGetAudit=false -m:1
    dotnet msbuild -getItem:Using > usings.json
    if ! grep -Fq '"Identity": "HotChocolate.Types"' usings.json || grep -Fq '"Identity": "GreenDonut"' usings.json; then
        cat usings.json
        echo 'Expected the global usings of Hot Chocolate without GreenDonut.'
        exit 1
    fi
    sed -i '/<ImplicitUsings>/a\    <HotChocolateGreenDonutImplicitUsings>enable</HotChocolateGreenDonutImplicitUsings>' "$name.csproj"
    dotnet msbuild -getItem:Using > usings.json
    if ! grep -Fq '"Identity": "GreenDonut"' usings.json; then
        cat usings.json
        echo 'Expected GreenDonut as a global using of a project that enables it.'
        exit 1
    fi
done

# Without analyzers the compiler skips Foam errors silently, so the build warns once for each project. The library has
# two target frameworks. The host gets Foam only through its project reference.
analyzers="$work/Analyzers"
mkdir -p "$analyzers"/{Library,Host}
cd "$analyzers"
cat > Library/Library.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net11.0;net11.0-windows</TargetFrameworks>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>
    <DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Foam" Version="0.1.0" />
  </ItemGroup>
</Project>
PROJECT
cat > Host/Host.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Library/Library.csproj" />
  </ItemGroup>
</Project>
PROJECT
# The build rejects the public Execute with FOAM209, but only when the analyzers run.
for name in Library Host; do
    cat > "$name/Steps.cs" <<STEPS
using Foam;

namespace $name;

[Step]
public sealed partial record CountProducts
{
    public int Execute() => 1;
}
STEPS
done
dotnet restore Host --source "$work/feed" --source "$cache" -p:NuGetAudit=false -m:1

# Pass the project, the expected Foam messages and the settings. 'dotnet msbuild' prints each message only once.
check_analyzers() {
    local project="$1" expected="$2"
    shift 2
    echo "Checking analyzers: $project $*"
    local actual result=0
    dotnet msbuild "$project" -t:Rebuild -v:m -tl:off -m:1 "$@" > build.log 2>&1 || result=$?
    actual="$(grep -oE '[A-Za-z]+[.](csproj|cs)[^ ]* ?: (warning|error) FOAM[0-9]+' build.log |
        sed -E 's/[.](csproj|cs)[^ ]* ?:/:/' | sort | paste -sd, -)" || true
    if [[ "$actual" != "$expected" || ("$expected" != *error* && "$result" != 0) ]]; then
        cat build.log
        echo "Expected '$expected' but got '$actual' with exit code $result."
        exit 1
    fi
}
checked='Steps: error FOAM209,Steps: error FOAM209'
check_analyzers Library "$checked"
check_analyzers Library "$checked" -p:RunAnalyzers=true -p:RunAnalyzersDuringBuild=false
echo '[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Foam", "FOAM209")]' > Library/Suppressions.cs
check_analyzers Library "$checked"
rm Library/Suppressions.cs
check_analyzers Library 'Library: warning FOAM701' -p:RunAnalyzers=false
if ! grep -Fqx "$(sed -nE 's/^.*warning FOAM701: (.*) \[.*$/\1/p' build.log)" "$docs/diagnostics/foam701.md"; then
    cat build.log
    echo 'The page of FOAM701 does not quote its message.'
    exit 1
fi
check_analyzers Library 'Library: warning FOAM701' -p:RunAnalyzersDuringBuild=false
check_analyzers Library 'Library: error FOAM701' -p:RunAnalyzers=false -p:TreatWarningsAsErrors=true
check_analyzers Library '' -p:RunAnalyzers=false -p:TreatWarningsAsErrors=true -p:NoWarn=FOAM701
check_analyzers Library '' -p:RunAnalyzers=false -p:DesignTimeBuild=true
check_analyzers Host 'Host: warning FOAM701,Library: warning FOAM701' -p:RunAnalyzers=false

echo 'Verified Foam, Foam.AspNetCore, Foam.Resilience, Foam.Testing and Foam.Testing.Compilation packages, Mocha dispatch, the startup check across references, global usings next to Hot Chocolate, the warning for skipped analyzers, examples and compiler diagnostics.'
