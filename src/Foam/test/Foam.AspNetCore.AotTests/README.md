# Foam ASP.NET Core Native AOT smoke test

This executable runs a minimal API with Foam handlers and checks the responses on the managed runtime and under Native AOT. From the repository root on Linux x64 with the .NET Native AOT prerequisites installed:

```sh
dotnet run --project src/Foam/test/Foam.AspNetCore.AotTests -c Release
dotnet publish src/Foam/test/Foam.AspNetCore.AotTests -c Release -r linux-x64
./src/Foam/test/Foam.AspNetCore.AotTests/bin/Release/net11.0/linux-x64/publish/Foam.AspNetCore.AotTests
```

The two runs print the same responses and exit with code 0. The native binary prints `dynamic code: False` before the responses. To exercise the JIT with dynamic code enabled, run the project with `-p:PublishAot=false`.

The application checks binding, malformed input, source-generated JSON, text and no-content responses, and the value seen by an application filter. It runs steps of this project, a generic step, and a step from a referenced project. No HTTP services need to be registered by Foam.

`dotnet test` does not run this executable. The landing gate runs all three commands.
