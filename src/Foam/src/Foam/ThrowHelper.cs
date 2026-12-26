using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

[StackTraceHidden]
internal static class ThrowHelper
{
    public static InvalidOperationException Uninitialized()
        => InvalidOperation(
            "FOAM901",
            "Cannot use an uninitialized outcome.",
            "The result or failure is in its default state.",
            "Use 'Ok' or 'Error' to construct an outcome.");

    public static InvalidOperationException Failed()
        => InvalidOperation(
            "FOAM902",
            "Cannot read 'Result<T>.Value'.",
            "The result is a failure.",
            "Check 'IsOk' before reading 'Value'. Use 'Error' on the failure path.");

    public static InvalidOperationException Succeeded()
        => InvalidOperation(
            "FOAM903",
            "Cannot read 'Result<T>.Error'.",
            "The result is a success.",
            "Check 'IsOk' before reading 'Error'. Use 'Value' on the success path.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static InvalidOperationException MissingService(Type type, Type? step = null, string? location = null)
    {
        var name = DiagnosticTypeName.Format(type);
        return InvalidOperation(
            "FOAM904",
            $"Cannot resolve service '{name}'.",
            "The current context has no service of that type.",
            $"Register '{name}' and pass its service provider to 'StepExecutor'.",
            site: CreateSite(step, location));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static InvalidOperationException MissingScope(Type type, Type? step = null, string? location = null)
    {
        var name = DiagnosticTypeName.Format(type);
        return InvalidOperation(
            "FOAM905",
            $"Cannot resolve scoped resource '{name}'.",
            "No enclosing scope provides that type.",
            $"Enclose the call in 'Provide' with a resource of type '{name}'.",
            "Do not provide the resource only to a sibling branch.",
            CreateSite(step, location));
    }

    public static InvalidOperationException InvalidCleanup(Failure failure, PlanNode? cleanup, PlanNode? owner)
        => InvalidOperation(
            "FOAM906",
            "Cleanup must return success.",
            $"Cleanup returned a declared failure of type '{DiagnosticTypeName.Format(failure.Type)}'.",
            "Use an infallible cleanup step that returns 'Ok()'.",
            "Do not put fallible work in cleanup.",
            cleanup is null ? default : SiteOf(cleanup, owner?.Location));

    public static ArgumentNullException NullScopeResource(PlanNode? node, Type resource)
        => NullArgument(
            "FOAM907",
            $"Cannot provide scoped resource '{DiagnosticTypeName.Format(resource)}'.",
            "The resource is null.",
            "Supply a non-null resource before entering 'Provide'.",
            node is null ? default : SiteOf(node));

    public static ArgumentNullException MissingExpression(PlanNode node)
        => NullArgument(
            "FOAM909",
            "Cannot update the expression of an 'Ok' node.",
            "The replacement expression is null.",
            "Pass a non-null expression node to 'Update'.",
            SiteOf(node));

    public static InvalidOperationException MissingPlan(PlanNode node)
        => InvalidOperation(
            "FOAM910",
            "Cannot resolve the composition call.",
            "The callee's plan factory returned null.",
            "Return the callee's shared plan root from the plan factory.",
            site: SiteOf(node));

    public static ArgumentException NonDisposableResource(string parameter)
        => InvalidArgument(
            "FOAM912",
            "Cannot release the resource automatically.",
            $"The resource from '{parameter}' implements neither 'IDisposable' nor 'IAsyncDisposable'.",
            "Supply an explicit release step to 'Using'.");

    public static void ValidateItems<TItem>(ImmutableArray<TItem> items, string parameter, PlanNode node)
        where TItem : class
    {
        if (items.IsDefault || items.Contains(null!))
        {
            throw InvalidArgument(
                "FOAM913",
                $"Cannot use collection '{parameter}'.",
                "The collection is uninitialized or contains a null entry.",
                "Supply an initialized collection with no null entries.",
                SiteOf(node));
        }
    }

    public static ArgumentException IncompatibleVisitorResult(PlanNode node, PlanNode? replacement)
        => InvalidArgument(
            "FOAM914",
            $"Cannot replace the result of the '{node.NodeType}' node.",
            replacement is null
                ? "The visitor returned no node."
                : $"The replacement returns '{DiagnosticTypeName.Format(replacement.Type)}'.",
            $"Return a node with result type '{DiagnosticTypeName.Format(node.Type)}'.",
            SiteOf(node));

    public static ArgumentException IncompatibleVisitorNode(PlanNode node, Type expected, PlanNode replacement)
        => InvalidArgument(
            "FOAM915",
            $"Cannot replace the '{node.NodeType}' node.",
            $"The replacement is '{DiagnosticTypeName.Format(replacement.GetType())}'.",
            $"Return a node assignable to '{DiagnosticTypeName.Format(expected)}'.",
            SiteOf(node));

    public static ArgumentException ReplacementTargetNotFound(PlanNode node)
        => InvalidArgument(
            "FOAM916",
            $"The '{node.NodeType}' node was not found by reference.",
            "The selected plan does not contain the supplied 'node' instance.",
            "Select a node instance from the plan you are rewriting.",
            SiteOf(node));

    public static InvalidOperationException InvalidPlanServices(PlanValidationResult result)
    {
        const string code = "FOAM922";
        const string what = "Cannot verify the plan's service registrations.";
        if (!result.IsAvailable)
        {
            return InvalidOperation(
                code,
                what,
                "The provider supplies no 'IServiceProviderIsService' probe.",
                "Use a provider that supports checking registrations without resolving services.");
        }

        var findings = new List<string>();
        foreach (var missing in result.MissingServices)
        {
            var sites = string.Join(", ", missing.Steps.Select(FormatServiceSite));
            findings.Add(
                $"No service of type '{DiagnosticTypeName.Format(missing.ServiceType)}' is registered for {sites}.");
        }
        findings.AddRange(
            result.UncheckedSteps.Select(static step =>
                $"The service requirements of {FormatServiceSite(step)} are not fully declared."
            ));
        return InvalidOperation(
            code,
            what,
            string.Join(" ", findings),
            "Register missing service types and expose the plans or service contracts of unchecked calls.");
    }

    public static InvalidOperationException MissingStartupServices(ImmutableArray<MissingPlanService> missing)
        => InvalidOperation(
            "FOAM928",
            "Services needed by the application's steps are not registered.",
            string.Join(" ", missing.Select(FormatStartupService)),
            "Register the services before the host is built, or remove 'ValidateOnStart()' if this host does not run all of these steps.");

    private static string FormatStartupService(MissingPlanService missing)
    {
        const int limit = 5;
        var steps = missing.Steps.DistinctBy(static site => site.StepType).ToArray();
        var sites = string.Join(", ", steps.Take(limit).Select(FormatServiceSite));
        var more = (steps.Length - limit) switch
        {
            <= 0 => "",
            1 => " and 1 more step",
            var left => $" and {left} more steps"
        };
        return $"No service of type '{DiagnosticTypeName.Format(missing.ServiceType)}' is registered for {sites}{more}.";
    }

    private static string FormatServiceSite(PlanServiceSite site)
        => $"'{DiagnosticTypeName.Format(site.StepType)}' at {FormatLocation(site.Location) ?? "an unknown location"}";

    public static CleanupException CleanupAfterBodyFault(
        Exception cleanup,
        Exception? body,
        Failure? failure,
        PlanNode? cleanupNode,
        PlanNode? owner)
    {
        const string code = "FOAM917";
        var site = cleanupNode is null ? default : SiteOf(cleanupNode, owner?.Location);
        var message = FoamMessage.Format(
            Subject(code, "Cleanup failed after the body failed.", site),
            $"Cleanup raised '{DiagnosticTypeName.Format(cleanup.GetType())}'.",
            "Inspect the cleanup exception and correct the release step. Inspect 'BodyException' or 'BodyFailure' separately.",
            avoid: null,
            DiagnosticDocs.MessageTail(code));
        return Diagnostic(new CleanupException(message, cleanup, body, failure), code, site);
    }

    public static InvalidOperationException CompositionCallRequired(PlanNode node)
        => InvalidOperation(
            "FOAM918",
            "Cannot update the call factory while keeping its callee link.",
            "Only a composition call has a callee link.",
            "Select a composition call before using this 'Update' overload.",
            site: SiteOf(node));

    public static InvalidOperationException UnboundVariable(ParameterNode variable)
        => InvalidOperation(
            "FOAM919",
            "Cannot read a plan variable.",
            $"The variable '{variable.Name}' is not bound in this scope.",
            "Keep the read within the lambda that binds this variable.",
            site: SiteOf(variable));

    public static InvalidOperationException UnboundVariables(PlanNode root, ImmutableArray<UnboundRead> reads)
        => UnboundVariables(root, reads, "Keep each reader within the lambda that binds its variable.");

    public static InvalidOperationException UnboundRecursiveVariables(PlanNode root, ImmutableArray<UnboundRead> reads)
        => UnboundVariables(
            root,
            reads,
            "Pass the value through the step's inputs. A recursive call does not pass the caller's variables.");

    private static InvalidOperationException UnboundVariables(
        PlanNode root,
        ImmutableArray<UnboundRead> reads,
        string guide)
    {
        var missing = string.Join(
            "; ",
            reads
                .Distinct()
                .Select(static read =>
                    $"variable '{read.Variable.Name}'{At(FormatLocation(read.Variable.Location))} is read by the "
                    + $"'{read.Reader.NodeType}' node{At(FormatLocation(read.Reader.Location))}"
                ));
        return InvalidOperation(
            "FOAM920",
            "Cannot build the plan.",
            $"The plan reads unbound variables: {missing}.",
            guide,
            site: SiteOf(root));
    }

    public static ArgumentException CannotReplaceVariable(ParameterNode node)
        => InvalidArgument(
            "FOAM921",
            "Cannot replace a plan variable directly.",
            $"The supplied 'node' is the binding identity for '{node.Name}'.",
            "Replace the lambda and its variable readers together.",
            SiteOf(node));

    public static CleanupException CleanupCanceled(Exception cleanup, PlanNode? cleanupNode, PlanNode? owner)
    {
        const string code = "FOAM923";
        var site = cleanupNode is null ? default : SiteOf(cleanupNode, owner?.Location);
        var message = Format(
            code,
            "Cleanup was canceled after the body succeeded.",
            $"Cleanup raised '{DiagnosticTypeName.Format(cleanup.GetType())}'.",
            "Correct the release step so that it does not observe a canceled token. Inspect 'InnerException' for the original exception.",
            "Do not keep a request or deadline token in a resource that cleanup uses.",
            site);
        return Diagnostic(new CleanupException(message, cleanup, body: null, failure: null), code, site);
    }

    public static InvalidOperationException InvalidOrElseResult(Type? returned)
        => InvalidOperation(
            "FOAM924",
            returned is null ? "OrElse returned null." : "OrElse returned an invalid value.",
            returned is null ? "" : $"The handler returned '{DiagnosticTypeName.Format(returned)}'.",
            "Return a step of the source's result type, Error(newError), or the original error.");

    public static InvalidOperationException InvalidMapErrorResult(Type? returned)
        => returned is null
            ? InvalidOperation("FOAM925", "MapError returned null.", "", "Return a non-null error or Error(newError).")
            : InvalidOperation(
                "FOAM925",
                "MapError returned a step.",
                $"The selector returned '{DiagnosticTypeName.Format(returned)}'.",
                "Return the new error, or use OrElse to run a step.");

    public static InvalidOperationException RecursionTooDeep(Type stepType, SourceLocation? location)
        => InvalidOperation(
            "FOAM927",
            "A recursive call is too deep.",
            "The stack has no room for another call.",
            "Check the data for a cycle, or use a step that loops.",
            site: CreateSite(stepType, FormatLocation(location)));

    public static InvalidOperationException StartupProbeUnavailable()
        => CannotCheckStartupSteps(
            "The provider supplies no 'IServiceProviderIsService' probe.",
            "Use a provider that supports checking registrations without resolving services, or remove 'ValidateOnStart()'.");

    public static InvalidOperationException StartupStepsUnavailable()
        => CannotCheckStartupSteps(
            "No assembly that calls 'ValidateOnStart' supplied its steps.",
            "Build the project that calls 'ValidateOnStart' with the Foam source generator, or remove 'ValidateOnStart()'.");

    private static InvalidOperationException CannotCheckStartupSteps(string found, string fix)
        => InvalidOperation("FOAM929", "Cannot check the application's steps at startup.", found, fix);

    public static InvalidOperationException NoReplacementOutcome() => new("The replacement returned no outcome.");

    public static InvalidOperationException MissingStepEntry(Type step)
        => InvalidOperation(
            "FOAM930",
            $"Cannot run step '{DiagnosticTypeName.Format(step)}'.",
            "Its plan is marked 'IsRunByStepEntry', but the step does not implement 'RunAsync'.",
            "Implement 'RunAsync' on the step, or remove 'IsRunByStepEntry' from its plan.");

    private static InvalidOperationException InvalidOperation(
        string code,
        string what,
        string found,
        string fix,
        string? avoid = null,
        DiagnosticSite site = default)
        => Diagnostic(new InvalidOperationException(Format(code, what, found, fix, avoid, site)), code, site);

    private static ArgumentException InvalidArgument(
        string code,
        string what,
        string found,
        string fix,
        DiagnosticSite site = default)
        => Diagnostic(new ArgumentException(Format(code, what, found, fix, avoid: null, site)), code, site);

    private static ArgumentNullException NullArgument(
        string code,
        string what,
        string found,
        string fix,
        DiagnosticSite site)
        => Diagnostic(
            new ArgumentNullException(paramName: null, message: Format(code, what, found, fix, avoid: null, site)),
            code,
            site);

    private static string Format(string code, string what, string found, string fix, string? avoid, DiagnosticSite site)
        => FoamMessage.Format(Subject(code, what, site), found, fix, avoid, DiagnosticDocs.MessageTail(code));

    private static string Subject(string code, string what, DiagnosticSite site)
        => site.Step is { } step ? $"[{code}] Step '{step}'{At(site.Location)}: {what}"
        : site.Location is { } location ? $"[{code}] At '{location}': {what}" : $"[{code}] {what}";

    private static string At(string? location) => location is null ? "" : $" at '{location}'";

    private static TException Diagnostic<TException>(TException error, string code, DiagnosticSite site)
        where TException : Exception
    {
        error.HelpLink = DiagnosticDocs.HelpLink(code);
        error.Data["foam.code"] = code;
        error.Data["foam.docs"] = DiagnosticDocs.PagePath(code);
        if (site.Step is { } step)
        {
            error.Data["foam.step"] = step;
        }
        if (site.Location is { } location)
        {
            error.Data["foam.location"] = location;
        }
        return error;
    }

    private static DiagnosticSite SiteOf(PlanNode node, SourceLocation? fallback = null)
        => CreateSite(node.DiagnosticStepType, FormatLocation(node.Location ?? fallback));

    private static string? FormatLocation(SourceLocation? location)
        => location is { } source ? FormattableString.Invariant($"{source.Path}({source.Line},{source.Column})") : null;

    private readonly record struct DiagnosticSite(string? Step, string? Location);

    private static DiagnosticSite CreateSite(Type? step, string? location)
        => new(step is { IsInterface: false, IsAbstract: false } ? DiagnosticTypeName.Format(step) : null, location);
}
