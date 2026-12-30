---
title: "FOAM701"
metaTitle: "FOAM701: Analyzers switched off - Foam"
description: "Analyzers switched off: what this Foam build warning means and how to fix it."
---

**Analyzers switched off.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
The analyzers are switched off, so Foam did not check for steps that never run, steps that are executed directly, unclear outcomes and resources that are not released. Remove 'RunAnalyzers=false' at least in CI.
```

# Why it fires

Foam reports most errors while it generates code, but some of them come from analyzers. The build ran with `RunAnalyzers=false`, or with `RunAnalyzersDuringBuild=false` and no value for `RunAnalyzers`. The compiler then skips all analyzers and does not say so. Code that Foam normally rejects compiles and runs.

These errors are missing from such a build:

| Code                    | What can go wrong                                                                             |
| ----------------------- | --------------------------------------------------------------------------------------------- |
| [FOAM205](./foam205.md) | A step is created but never runs, or a guarded step stored in a value runs without its check. |
| [FOAM207](./foam207.md) | A step runs outside the plan, for example an unchecked write.                                 |
| [FOAM209](./foam209.md) | Other code can call `Execute` directly.                                                       |
| [FOAM231](./foam231.md) | A private step is used somewhere that its composition cannot run it.                          |
| [FOAM301](./foam301.md) | A step fails with an error that its callers do not see.                                       |
| [FOAM410](./foam410.md) | A guarded step runs outside a composition without a check.                                    |
| [FOAM504](./foam504.md) | A resource is never released.                                                                 |

The build also skips FOAM208, FOAM220, FOAM227, FOAM230, FOAM307, FOAM604, FOAM606, FOAM607 and FOAM608, and some cases of FOAM107, FOAM206 and FOAM210. C# still reports its own errors, including the branch type errors that [FOAM230](./foam230.md) helps you fix. All other build errors of Foam still stop the build.

Each project that uses Foam reports the warning once, even with several target frameworks. This includes a project that gets Foam only through a project reference.

Visual Studio can skip analyzers in the quick builds that it starts itself, for example before it runs tests. FOAM701 does not report those.

# How to fix it

Remove `RunAnalyzers` and `RunAnalyzersDuringBuild` from your project file, `Directory.Build.props` and build command. A build in CI needs the analyzers. Without them, nothing stops the code from the table above.

To make sure that the setting never reaches CI, turn the warning into an error in `Directory.Build.props` or in the project file:

```xml
<PropertyGroup>
  <WarningsAsErrors>$(WarningsAsErrors);FOAM701</WarningsAsErrors>
</PropertyGroup>
```

`TreatWarningsAsErrors` also makes it an error.

## Keep a fast local build

You can still skip the analyzers on your own machine. Put this in `Directory.Build.props`. Many CI systems, such as GitHub Actions, set the variable `CI` to `true`, so the analyzers run there:

```xml
<Project>
  <PropertyGroup Condition="'$(CI)' != 'true'">
    <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
    <NoWarn>$(NoWarn);FOAM701</NoWarn>
  </PropertyGroup>
</Project>
```

`RunAnalyzersDuringBuild` switches the analyzers off only in builds, so Visual Studio can still show their errors while you type. `NoWarn` hides FOAM701 on your machine. Only settings of the build, such as `NoWarn`, can do that: `.editorconfig` and `#pragma warning disable` have no effect on this warning.

# What not to do

Do not add FOAM701 to `NoWarn` for every build. The errors are still missing, and then nothing tells you about them.
