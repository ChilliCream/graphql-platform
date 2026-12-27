---
title: "FOAM702"
metaTitle: "FOAM702: Unsupported C# version - Foam"
description: "Unsupported C# version: what this Foam build error means and how to fix it."
---

**Unsupported C# version.** This is a build error.

# What you saw

```text wrap
This project uses C# 14.0. The code that Foam generates for its steps needs C# 15. Remove 'LangVersion' from the project, or set it to 15 or later. See https://chillicream.com/docs/foam/diagnostics/foam702 or docs/diagnostics/foam702.md in the Foam package.
```

# Why it fires

Your project declares a step and sets `LangVersion` to a version before C# 15. Foam generates a union for the result of a step that can fail, and C# has unions only since version 15. Foam therefore generates no code for the steps of this project.

C# 15 is the default for .NET 11, so you only get this error if something sets `LangVersion`. Foam reports it once per project, at the first step.

Your editor can also show C# errors where you call a step, such as `CS0103`. They have the same cause and go away with FOAM702. With C# 8 or older, C# reports its own errors instead, because it does not know records.

# How to fix it

Remove `LangVersion` from your project file:

```xml
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
</PropertyGroup>
```

If it is not there, look in `Directory.Build.props`, `Directory.Build.targets` and your build command. This prints the value that your project uses:

```bash
dotnet msbuild -getProperty:LangVersion
```

To keep the property, set it to `15` or later. The values `default`, `latest`, `latestMajor` and `preview` also work with the .NET 11 SDK.

## Keep an older version in one project

Only a project that declares steps needs C# 15. Move the steps to a project of their own, and reference it from the project with the older version. That project can still create the steps and run them. If it has Hot Chocolate resolvers, it needs C# 12 or later.

# What not to do

Do not try to hide FOAM702 with `NoWarn` or `.editorconfig`. Like every Foam error, it cannot be switched off.
