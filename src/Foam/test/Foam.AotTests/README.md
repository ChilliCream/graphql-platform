# Native AOT smoke test

From the repository root on Linux x64 with the .NET Native AOT prerequisites installed:

```sh
dotnet run --project src/Foam/test/Foam.AotTests -c Release
dotnet publish src/Foam/test/Foam.AotTests -c Release -r linux-x64
./src/Foam/test/Foam.AotTests/bin/Release/net11.0/linux-x64/publish/Foam.AotTests
```

The managed and native runs should print the same results and exit with code 0. The app checks
synchronous execution, real async suspension, typed recovery, query values across steps, and
resource release before and after replacing a call through a plan visitor. It also checks that
rewriting leaves the shared plan unchanged and that the `CallLog` of `Foam.Testing` records both
retry attempts.

A listener that the app registers with `AddDiagnosticEventListener` selects a step below two
compositions, a suspended step and a step input, and the app prints the calls that it sees. It also
calls `AddInstrumentation` and prints the step types of the activities and of the durations that the
histogram `foam.step.duration` records.

A host that asks for the startup check with `AddFoam().ValidateOnStart()` fails to start with FOAM928
while the services of a step and of a generic step closed by a composition are missing. With the services
registered it starts and runs the composition. A host that only calls `AddFoam()` starts without them.

It also pins which of your frames an exception's stack trace keeps in optimized code, as
[Stack traces](../../../../docs/foam/architecture.md#stack-traces) describes. The project turns tiered
compilation off so that the managed run optimizes like the native one.

The publish analyzes the runtime code reached by these scenarios. The Foam source generator runs
at build time and is not a runtime dependency. `dotnet test` does not run this executable.
