# How Foam generates and runs a plan

A `[Step]` is data plus a private `Execute()` method. Put the caller's inputs on a partial `record` class or `readonly partial record struct`. A leaf's `Execute` does the application work and returns a result, immediately or asynchronously. A composition's parameterless `Execute` returns `IStep<T>` and consists of one expression that declares how steps connect. Write it as a query or a chain of method calls. If the generator cannot lift the expression into a plan, the build fails.

## From source to a typed tree

| Phase   | What happens                                                                                                                                                                                                                       | Where to start                                                                                                                                                                                                                                              |
| ------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Inspect | Find the attributed record, read its inputs and execution signature, and inspect leaf outcomes or composition syntax.                                                                                                              | [Generator entry point](../../src/Foam/src/Foam.Analyzers/FoamGenerator.cs), [declaration inspector](../../src/Foam/src/Foam.Analyzers/Inspectors/DeclarationInspector.cs), [plan inspector](../../src/Foam/src/Foam.Analyzers/Inspectors/PlanInspector.cs) |
| Check   | Resolve step calls and analyze paths for conditions, outcomes, and resource requirements. A join keeps a required fact only if every successful path establishes it. Referenced steps supply contracts through generated metadata. | [Step generator](../../src/Foam/src/Foam.Analyzers/Generators/StepGenerator.cs), [plan analysis](../../src/Foam/src/Foam.Analyzers/Analysis/PlanAnalysis.cs)                                                                                                |
| Emit    | Generate partial records, factories, error conversion, and a static typed plan. A separate usage analyzer checks the final C# program with generated source present.                                                               | [Step file emission](../../src/Foam/src/Foam.Analyzers/FileBuilders/StepFileBuilder.cs), [usage analyzer](../../src/Foam/src/Foam.Analyzers/Analyzers/StepUsageAnalyzer.cs)                                                                                 |

### Groups and factories

A step's path includes its namespace and every containing class. For `ProjectTracker.Projects.Write.Rename`, the namespace is `ProjectTracker` and the group path is `Projects.Write`. The generator reopens both partial classes to complete the `Rename` record. A scope required on `Write` applies to every step inside it. A permission on an input applies only to that input.

In the same namespace, the generator emits `Projects_WriteExtensions` with an `extension(Projects.Write)` block. The static factory `Projects.Write.Rename(project, name)` constructs the nested record. Private steps have no public factory: construct them with `new` within the group. Create top-level commands and queries with `new RenameProject(id, name)`. For wrappers in `Operators`, `OperatorsExtensions` supplies the factories and `OperatorsStepExtensions` supplies the chained calls.

A group belongs to one project. In a consuming project, [ImportedStepContracts](../../src/Foam/src/Foam.Analyzers/Binding/ImportedStepContracts.cs) identifies a generated factory by `StepFactoryAttribute` and reads the contract from the returned record's `StepContractAttribute`. It can check a call without the producer's source.

### Plan construction

The generator emits an immutable tree built with public factories on `PlanNode`. Execution and plan shape are internal details that can change between versions; code that uses only supported APIs keeps compiling when rebuilt against a new version. The same tree serves execution, inspection, and rewriting. It doesn't hold a specific request or store its intermediate results. Each continuation binds its `ParameterNode<T>` to the argument in an immutable heap link. The `Scope` passed to a running node points to those links. A node uses `scope.Get(variable)` to read by identity, regardless of how many other bindings surround it. A walk of the tree allocates one link per binding.

Each `CallNode` has one function that constructs the step from the request and current scope. Its `ParametersRead` lists which continuation parameters that function uses. When the target is a composition, the call lazily references the callee's shared immutable tree. A handwritten `IStep<T>` can appear as a call whose internals the plan cannot inspect. A wrapper's supplied child can be visible as an `InvokeNode`: the wrapper controls when to call it, and the runtime runs its tree.

The generator emits the [plan and its compiled method](runtime-plans.md#compiled-methods) from the same composition expression. It copies authored expressions into named private helpers such as `Execute_Call_Save`. The compiled method is the generated `RunAsync` of the composition. Running a generated composition never calls its authored `Execute`, generates code at run time, or compiles expression trees.

### Warnings in copied expressions

Foam carries the composition's `#pragma warning` state into copies of its expressions. Project-wide settings such as `NoWarn` and `.globalconfig` also apply. For copied expressions, Foam applies per-file `.editorconfig` severity `none` only to the compiler warning IDs listed in [`CompilerWarningSuppressions`](../../src/Foam/src/Foam.Analyzers/Analyzers/CompilerWarningSuppressions.cs), a snapshot of Roslyn 5.12's C# warning table, plus the two switch IDs CS8509 and CS8846. IDs outside the list, such as later compiler warnings, custom `[Obsolete(DiagnosticId = ...)]` IDs, and analyzer IDs, are not suppressed by this rule. `silent` and `suggestion` do not carry over through this rule; lowered error switches retain their separate exhaustiveness handling. `[SuppressMessage]` does not suppress these compiler warnings in C# or in their copies. Generated plumbing does not report CS0612 or CS0618, but authored references and their copies still can.

A copied branch stands apart from its condition, so Foam states the condition again in the copy. The compiler then knows which values the condition has checked for null. The statement does not run.

Foam leaves the condition out when a pattern names a constant or type through a `using` alias and the copied expression uses a variable with the name of that alias. If the expression relies on the null check, the copy then gets a warning such as CS8604. With `using Names = Shop.ProductNames;`, this happens here:

```csharp
Title is Names.Unknown ? Products.ReadCount(Id).Then(Names => Products.Label(Title, Names)) : Ok("")
```

Write the full name in the pattern, `Title is Shop.ProductNames.Unknown`, or rename the variable.

### Stack traces

Generated composition methods are marked `NoInlining`, and `#line` directives map generated code to the authored source. Foam marks plumbing such as factory delegate adapters with `[StackTraceHidden]`.

In Release builds, .NET can show the line of an earlier call for a step that runs after an `await`. This depends on the runtime. The composition and step method names remain correct. Debug builds report the correct lines.

Optimized .NET code can also leave a method of yours out of the trace. Native AOT optimizes every method before the program starts, so this happens from the first call. The JIT optimizes a method after it has run often enough, and then also uses what it saw while the method ran. Managed and native runs can therefore keep different frames: each can show a frame that the other leaves out.

- A lambda or method whose last action is a call can have no frame. When `Check` throws in `Map(x => Check(x))`, the trace shows `Check` and no frame for the lambda. This also happens to a delegate that Foam doesn't run. In Native AOT, a lambda in a fluent chain keeps its frame if it throws itself or goes on to use the result of the call. In a managed run, the JIT can also inline a frequently run lambda into Foam's hidden code, so the lambda can have no frame in those cases too. A lambda marked `[MethodImpl(MethodImplOptions.NoInlining)]` keeps its frame in both.
- An inlined method has no frame. The compiler can inline a small `Execute`, or an expression that Foam copied from a composition, into its caller. A composition's compiled method stays in the trace and names the composition. Foam's adapters are hidden, so when a leaf runs on its own, or a composition runs without its compiled method (for example in a rewritten plan), the trace can have no frame for your code.

The [Native AOT smoke test](../../src/Foam/test/Foam.AotTests/README.md) checks the frames of a lambda that throws, a lambda that ends in a call, a lambda marked `NoInlining`, a compiled method, a composition that runs without its compiled method and a leaf that runs on its own. It checks them in Native AOT and in a managed run with tiered compilation off. It doesn't cover the inlining that the JIT adds from what it saw while the program ran.

## How the runtime runs the plan

- `IStep<T>` exposes its plan through `Plan`, and [`StepRuntime`](../../src/Foam/src/Foam/Execution/StepRuntime.cs) executes it. Every generated step has one entry, the hidden `ValueTask<Result<T>> RunAsync(StepContext)`. The entry of a leaf invokes its `Execute` with the inputs resolved from the context. A synchronous leaf returns a completed `ValueTask`, and an exception that it throws leaves `RunAsync` directly instead of through the task.
- A compiled method awaits each call through `StepContext.CallAsync`. That method runs the step, or the function that a [test supplies instead](https://chillicream.com/docs/foam/testing#replace-a-step), inside the [listeners](https://chillicream.com/docs/foam/observing-steps#write-a-listener) that selected the call. When a plan has no compiled method, for example after a rewrite, the [walk](../../src/Foam/src/Foam/Execution/StepRuntime.Nodes.Async.cs) runs the nodes one by one and uses the same lookup for listeners and replacements.
- Each invocation supplies a request and a `StepContext` with its service provider, cancellation token, and any scoped resources. Named compositions share the static tree across requests. Standalone chains built with [`StepExtensions`](../../src/Foam/src/Foam/Composition/StepExtensions.cs) build typed nodes as well and run through the same runtime.

### Follow a checked write

In the [generated write snapshot](../../src/Foam/test/Foam.Analyzers.Plans.Tests/__snapshots__/PlanTests.Generate_Should_EmitCheckedCommands_When_TheSamePlanUsesQueriesAndMethods.md), `WriteWithMethods` loads an item, checks permission, and saves it. With the steps grouped by entity, the expression is `Items.Load(Id).Do(x => Items.Authorize(x)).Then(x => Items.Write.Save(x))`.

1. The plan prepares `Items.Load(Id)` from the request and supplies the constructed step to the call that runs it.
2. On success, `DoNode` passes the loaded item in a typed scope to `Items.Authorize`. If authorization fails, `DoNode` returns that failure. If it succeeds, `DoNode` keeps the original item.
3. `ThenNode` supplies that item to the `Items.Write.Save` factory only on success. The result of `Items.Write.Save` becomes the result of the plan. A failed load bypasses both authorization and the save.

The compiler verifies that `Items.Authorize` establishes `Writable` on the item before `Items.Write.Save` uses it. At execution time, a declared failure travels as a `Result<T>`; a thrown exception unwinds the operation instead. See [runtime plans](runtime-plans.md) to inspect or replace nodes and [resources](https://chillicream.com/docs/foam/resources) for cleanup and scoping semantics.

### Compare a plan before and after a rewrite

In a console project that references `Foam` and `Foam.Testing`, print the plan before and after replacing `Totals.AddOne` with `Totals.AddTwo`. The `Then` at the root loses its `(compiled)` marker. The linked `CurrentTotal` plan keeps its compiled method on its root, `Call Totals+ReadTotal`.

```csharp
using Foam;
using Foam.Testing;

var original = NextTotal.Plan;
var rewritten = original.ReplaceAsync<Totals.AddOne, Totals.AddTwo, int>(step => Totals.AddTwo(step.Value));

Console.WriteLine("Before:");
Console.Write(original.ToText());
Console.WriteLine("After:");
Console.Write(rewritten.ToText());

public static partial class Totals
{
    [Step]
    public readonly partial record struct ReadTotal(int Value)
    {
        private int Execute() => Value;
    }

    [Step]
    public readonly partial record struct AddOne(int Value)
    {
        private int Execute() => Value + 1;
    }

    [Step]
    public readonly partial record struct AddTwo(int Value)
    {
        private int Execute() => Value + 2;
    }
}

[Step]
public sealed partial record CurrentTotal(int Value)
{
    private IStep<int> Execute() => Totals.ReadTotal(Value);
}

[Step]
public sealed partial record NextTotal(int Value)
{
    private IStep<int> Execute() => new CurrentTotal(Value).Then(total => Totals.AddOne(total));
}
```

```text
Before:
Then (compiled)
  Ok
  Lambda
    Parameter __prepared: CurrentTotal
    Then
      Call CurrentTotal (reads: __prepared)
        Call Totals+ReadTotal (compiled)
      Lambda
        Parameter total: System.Int32
        Call Totals+AddOne (reads: total)
After:
Then
  Ok
  Lambda
    Parameter __prepared: CurrentTotal
    Then
      Call CurrentTotal (reads: __prepared)
        Call Totals+ReadTotal (compiled)
      Lambda
        Parameter total: System.Int32
        Call Totals+AddTwo (reads: total)
```

## Develop and test Foam

From the directory containing `Foam.slnx`:

```sh
dotnet build -c Release
dotnet test --no-build -c Release
bash test/check-package.sh
```

The package check installs the local packages in clean consumers and exercises the [core quick start](../../src/Foam/src/Foam/README.md), the [retry quick start](../../src/Foam/src/Foam.Resilience/README.md), Mocha dispatch, and the examples. Foam ships the runtime under `lib/net11.0` and the compiler under `analyzers/dotnet/cs`. The compiler uses Roslyn symbols and metadata rather than referencing the runtime binary. When changing the [Roslyn versions](../../src/Directory.Packages.props), check editor compatibility separately from the SDK build.

Use [Markdown snapshots](../../src/Foam/test/Foam.Analyzers.Tests/__snapshots__) to review authored and generated C# together. `GetSnapshot` takes a descriptive case name; pass `previous` for edits and `reference` for a separate producer compilation. Keep compilation and execution assertions alongside snapshots. `GuideTests` compiles examples directly from the documentation. [`Foam.Testing`](../../src/Foam/src/Foam.Testing) supplies plan visitors and helpers for testing with replaced or recorded calls.

### Incremental work

[Declaration inspection](../../src/Foam/src/Foam.Analyzers/Generators/DeclarationInspectionCache.cs) can reuse inspection work across edits. A changed signature, import, reference, or file set can invalidate the declaration surface. A leaf contract change can propagate to compositions that call it. In tracked generator output, `Cached` means the transform was skipped; `Unchanged` means it ran and produced an equal value. Keep these counts separate from the number of generated files that change. See [benchmark instructions](benchmarks.md#measuring-the-generator) to compare an edited compilation with a fresh driver.
