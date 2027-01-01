using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers;

/// <summary>
/// Defines the diagnostics reported by the Foam generator and usage analyzer.
/// </summary>
internal static class Errors
{
    private static readonly Dictionary<string, DiagnosticDescriptor> s_byId = [with(StringComparer.Ordinal)];

    /// <summary>
    /// The marked declaration cannot be extended as a step record.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidStepRecord = Error(
        "FOAM101",
        "Invalid step record declaration",
        "{0}",
        "The marked declaration cannot be extended as a step record.");

    /// <summary>
    /// There is not exactly one supported instance Execute method.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidExecuteMember = Error(
        "FOAM102",
        "Invalid Execute member",
        "{0}",
        "There is not exactly one supported instance Execute method.");

    /// <summary>
    /// Execute does not expose a supported leaf or composition signature.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidExecuteResult = Error(
        "FOAM103",
        "Invalid Execute result signature",
        "{0}",
        "Execute must return a plan, a storable value, or nothing. Only a leaf can return a task, and Foam awaits at most one task.");

    /// <summary>
    /// Construction or an authored member bypasses the record's own positional input contract.
    /// </summary>
    public static readonly DiagnosticDescriptor NonPositionalStorage = Error(
        "FOAM104",
        "Non-positional step input storage",
        "{0}",
        "Construction or an authored member bypasses the record's own positional input contract.");

    /// <summary>
    /// A positional parameter uses a by-reference or params modifier.
    /// </summary>
    public static readonly DiagnosticDescriptor NonValueInput = Error(
        "FOAM105",
        "Non-value step input",
        "{0}",
        "A positional parameter uses a by-reference or params modifier.");

    /// <summary>
    /// Two input names produce the same generated factory parameter name.
    /// </summary>
    public static readonly DiagnosticDescriptor FactoryNameCollision = Error(
        "FOAM106",
        "Factory parameter name collision",
        "{0}",
        "Two input names produce the same generated factory parameter name.");

    /// <summary>
    /// A user member occupies a name reserved for generation, or a generated type hides a user type of that name.
    /// </summary>
    public static readonly DiagnosticDescriptor ReservedStepMember = Error(
        "FOAM107",
        "Reserved step member name",
        "{0}",
        "A user member occupies a name reserved for generation, or a generated type hides a user type of that name.");

    /// <summary>
    /// The step type uses a name reserved for the generated factory or extension holder.
    /// </summary>
    public static readonly DiagnosticDescriptor ReservedStepType = Error(
        "FOAM108",
        "Reserved step type name",
        "{0}",
        "The step type uses a name reserved for the generated factory or extension holder.");

    /// <summary>
    /// An argument has no matching positional input on the selected step.
    /// </summary>
    public static readonly DiagnosticDescriptor UnmatchedArgument = Error(
        "FOAM204",
        "Unmatched step argument",
        "{0}",
        "An argument has no matching positional input on the selected step.");

    /// <summary>
    /// No visible Foam step factory matches a call intended for one.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownStep = PlanError(
        "FOAM210",
        "Unknown step",
        "No visible Foam step factory matches a call intended for one.");

    /// <summary>
    /// A step value comes from storage, not an explicit plan expression or a declared wrapper child.
    /// </summary>
    public static readonly DiagnosticDescriptor IndirectStepValue = Error(
        "FOAM214",
        "Indirect step value",
        "{0}",
        "A step value comes from storage, not an explicit plan expression or a declared wrapper child.");

    /// <summary>
    /// An initializer changes the input values after construction.
    /// </summary>
    public static readonly DiagnosticDescriptor StepObjectInitializer = Error(
        "FOAM215",
        "Step object initializer",
        "{0}",
        "An initializer changes the input values after construction.");

    /// <summary>
    /// A checked call selects a non-positional constructor.
    /// </summary>
    public static readonly DiagnosticDescriptor NonPositionalConstructor = Error(
        "FOAM216",
        "Non-positional step constructor call",
        "{0}",
        "A checked call selects a non-positional constructor.");

    /// <summary>
    /// The plan exceeds the generator's supported nesting depth.
    /// </summary>
    public static readonly DiagnosticDescriptor NestingLimit = Error(
        "FOAM218",
        "Composition nesting limit",
        "{0}",
        "The plan exceeds the generator's supported nesting depth.");

    /// <summary>
    /// A C# query clause has no Foam composition equivalent.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedQueryClause = Error(
        "FOAM219",
        "Unsupported query clause",
        "{0}",
        "A C# query clause has no Foam composition equivalent.");

    /// <summary>
    /// A promised fact has no named value to attach to at the call site.
    /// </summary>
    public static readonly DiagnosticDescriptor UnnamedPostconditionArgument = Error(
        "FOAM404",
        "Unnamed postcondition argument",
        "{0}",
        "A promised fact has no named value to attach to at the call site.");

    /// <summary>
    /// A leaf declares a guarantee that Foam verifies, or a composition declares a check that Foam trusts.
    /// </summary>
    public static readonly DiagnosticDescriptor WrongConditionAttribute = Error(
        "FOAM405",
        "Attribute for the other kind of step",
        "{0}",
        "A leaf declares a guarantee that Foam verifies, or a composition declares a check that Foam trusts.");

    /// <summary>
    /// A condition names a type parameter that the step does not have.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownConditionName = Error(
        "FOAM406",
        "Unknown type parameter name",
        "{0}",
        "A condition names a type parameter that the step does not have.");

    /// <summary>
    /// The call does not decide the type argument that a condition of the step names.
    /// </summary>
    public static readonly DiagnosticDescriptor OpenConditionType = Error(
        "FOAM407",
        "Open condition type",
        "{0}",
        "The call does not decide the type argument that a condition of the step names.");

    /// <summary>
    /// A proof depends on an answer, but the method or the step gives no bool that Foam can follow.
    /// </summary>
    public static readonly DiagnosticDescriptor ProofWithoutAnswer = Error(
        "FOAM408",
        "Proof without a bool answer",
        "{0}",
        "A proof depends on an answer, but the method or the step gives no bool that Foam can follow.");

    /// <summary>
    /// A step returns a bool, but its success alone is the proof.
    /// </summary>
    public static readonly DiagnosticDescriptor ProofIgnoresAnswer = Warning(
        "FOAM409",
        "Proof ignores the answer",
        "{0}",
        "A step returns a bool, but its success alone is the proof.");

    /// <summary>
    /// A guarded step becomes runnable where Foam cannot verify its requirements.
    /// </summary>
    public static readonly DiagnosticDescriptor GuardedStepOutsideComposition = Error(
        "FOAM410",
        "Guarded step outside of a composition",
        "{0}",
        "A guarded step becomes runnable where Foam cannot verify its requirements.");

    /// <summary>
    /// A composition can succeed without establishing a condition on a step's result.
    /// </summary>
    public static readonly DiagnosticDescriptor UncheckedResult = Error(
        "FOAM411",
        AnalyzerResources.Errors_UncheckedResult_Title,
        "{0}",
        AnalyzerResources.Errors_UncheckedResult_Description);

    /// <summary>
    /// The declaration does not expose a supported single-child wrapper contract.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidWrapperSignature = Error(
        "FOAM505",
        "Invalid wrapper signature",
        "{0}",
        "The declaration does not expose a supported single-child wrapper contract.");

    /// <summary>
    /// A successful wrapper path does not run its child exactly once.
    /// </summary>
    public static readonly DiagnosticDescriptor IncorrectChildExecution = Error(
        "FOAM506",
        "Incorrect wrapper child execution",
        "{0}",
        "A successful wrapper path does not run its child exactly once.");

    /// <summary>
    /// A wrapper tries to recover errors before the child's failure set is known.
    /// </summary>
    public static readonly DiagnosticDescriptor RecoveryInsideWrapper = Error(
        "FOAM507",
        "Recovery inside open wrapper contract",
        "{0}",
        "A wrapper tries to recover errors before the child's failure set is known.");

    /// <summary>
    /// The call does not supply the wrapper's required child explicitly.
    /// </summary>
    public static readonly DiagnosticDescriptor OmittedWrapperChild = Error(
        "FOAM508",
        "Omitted wrapper child",
        "{0}",
        "The call does not supply the wrapper's required child explicitly.");

    /// <summary>
    /// Foam cannot determine the exact type supplied by Provide.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownResourceType = Error(
        "FOAM509",
        "Unknown provided resource type",
        "{0}",
        "Foam cannot determine the exact type supplied by Provide.");

    /// <summary>
    /// A Using body or release callback is not a supported expression lambda.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedUsingCallback = Error(
        "FOAM510",
        "Unsupported Using callback",
        "{0}",
        "A Using body or release callback is not a supported expression lambda.");

    /// <summary>
    /// A token Provide handler does not directly return Error(error) from a parameterless lambda.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedCancellationHandler = Error(
        "FOAM511",
        "Unsupported cancellation handler",
        "{0}",
        "A token Provide handler does not directly return Error(error) from a parameterless lambda.");

    /// <summary>
    /// Steps that overlap need a scoped resource supplied outside of them.
    /// </summary>
    public static readonly DiagnosticDescriptor SharedConcurrentResource = Warning(
        "FOAM512",
        "Scoped resource used at the same time",
        "{0}",
        "Steps that overlap need a scoped resource supplied outside of them.");

    /// <summary>
    /// A step declares more than one supported Mocha message contract.
    /// </summary>
    public static readonly DiagnosticDescriptor MultipleMessageInterfaces = Error(
        "FOAM602",
        "Multiple message interfaces",
        "{0}",
        "A step declares more than one supported Mocha message contract.");

    /// <summary>
    /// A Mocha caller cannot establish Foam entry facts on the message.
    /// </summary>
    public static readonly DiagnosticDescriptor MessageEntryPrecondition = Error(
        "FOAM603",
        "Message entry precondition",
        "{0}",
        "A Mocha caller cannot establish Foam entry facts on the message.");

    /// <summary>
    /// A method outside a step calls itself instead of the factory of the step it returns.
    /// </summary>
    public static readonly DiagnosticDescriptor SelfCallingMethod = Error(
        "FOAM604",
        "Method that calls itself",
        "{0}",
        "A method outside a step calls itself instead of the factory of the step it returns.");

    /// <summary>
    /// A route handler returns a step that the selected ASP.NET Core overload does not run.
    /// </summary>
    public static readonly DiagnosticDescriptor StepNotRunByEndpoint = Error(
        "FOAM605",
        "Step not run by the endpoint",
        "{0}",
        "ASP.NET Core writes the returned step as JSON instead of running it.");

    /// <summary>
    /// A Hot Chocolate resolver returns a step whose value is Unit.
    /// </summary>
    public static readonly DiagnosticDescriptor ResolverWithoutValue = Error(
        "FOAM606",
        "Resolver without a value",
        "{0}",
        "A GraphQL field needs a value, and the step that the resolver returns has none.");

    /// <summary>
    /// A Hot Chocolate resolver returns a step in a form that Foam cannot generate a field for.
    /// </summary>
    public static readonly DiagnosticDescriptor ResolverHidesStep = Error(
        "FOAM607",
        "Resolver that hides its step",
        "{0}",
        "Foam generates a field only for a method that returns a step record without type parameters.");

    /// <summary>
    /// A Hot Chocolate resolver returns a step whose value or error generated code cannot use.
    /// </summary>
    public static readonly DiagnosticDescriptor ResolverTypeNotUsable = Warning(
        "FOAM608",
        "Resolver type that Foam cannot use",
        "{0}",
        "Generated code leaves out a value or an error of the step that it cannot name or whose use is reported.");

    /// <summary>
    /// A Foam endpoint has a parameter that cannot be bound under Native AOT.
    /// </summary>
    public static readonly DiagnosticDescriptor EndpointFailsUnderNativeAot = Warning(
        "FOAM609",
        "Endpoint parameter not supported under Native AOT",
        "{0}",
        "ASP.NET Core cannot bind this parameter under Native AOT.");

    /// <summary>
    /// A leaf returns a result whose success or failure cannot be determined.
    /// </summary>
    public static readonly DiagnosticDescriptor UnclearLeafOutcome = Error(
        "FOAM301",
        "Unclear leaf outcome",
        "{0}",
        "A leaf return does not expose an explicit outcome.");

    /// <summary>
    /// A failure does not identify a concrete error type.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownErrorType = PlanError(
        "FOAM302",
        "Unknown error type",
        "The error case does not have a stable concrete type.");

    /// <summary>
    /// More than one step matches the call.
    /// </summary>
    public static readonly DiagnosticDescriptor AmbiguousStep = Error(
        "FOAM202",
        "Ambiguous step call",
        "{0}",
        "More than one factory matches a step call.");

    /// <summary>
    /// A recursive composition cannot return, or a wrapper participates in a cycle.
    /// </summary>
    public static readonly DiagnosticDescriptor CyclicDependency = Error(
        "FOAM203",
        "Endless recursion",
        "{0}",
        "A recursive composition cannot return, or a wrapper participates in a cycle.");

    /// <summary>
    /// A required input condition is not established on every successful path.
    /// </summary>
    public static readonly DiagnosticDescriptor MissingInputCondition = Error(
        "FOAM401",
        "Missing input condition",
        "{0}",
        "A path reaches a call without an available required fact on the supplied value.");

    /// <summary>
    /// A declared postcondition is not established on every successful path.
    /// </summary>
    public static readonly DiagnosticDescriptor UnprovenPostcondition = Error(
        "FOAM402",
        "Unproven postcondition",
        "{0}",
        "A declared guarantee does not hold on every successful path.");

    /// <summary>
    /// No visible step establishes the required fact on a compatible value.
    /// </summary>
    public static readonly DiagnosticDescriptor MissingConditionEstablisher = Error(
        "FOAM403",
        "Condition without an establishing step",
        "{0}",
        "No visible step establishes the required fact on a compatible value.");

    /// <summary>
    /// A step executes outside a required scope.
    /// </summary>
    public static readonly DiagnosticDescriptor MissingScope = Error(
        "FOAM501",
        "Missing enclosing scope",
        "{0}",
        "A call requires a scope marker not present at that site.");

    /// <summary>
    /// A required resource is not provided by an enclosing scope.
    /// </summary>
    public static readonly DiagnosticDescriptor MissingScopedResource = Error(
        "FOAM502",
        "Missing scoped resource",
        "{0}",
        "The execution region does not supply the required resource type.");

    /// <summary>
    /// A cleanup step can fail instead of returning an infallible Unit result.
    /// </summary>
    public static readonly DiagnosticDescriptor FallibleCleanup = Error(
        "FOAM503",
        "Fallible cleanup",
        "{0}",
        "A cleanup step can return a failure.");

    /// <summary>
    /// A projection returns a step without composing it into the plan.
    /// </summary>
    public static readonly DiagnosticDescriptor UnexecutedStep = Error(
        "FOAM205",
        "Step used as data",
        "{0}",
        "A data projection constructs a step without composing it.");

    /// <summary>
    /// An expression binds to an operation other than the one Foam expects.
    /// </summary>
    public static readonly DiagnosticDescriptor UnexpectedOperation = PlanError(
        "FOAM206",
        "Unexpected operation binding",
        "C# selects an operation other than the one Foam analyzed.");

    /// <summary>
    /// A composition directly invokes a method that executes a step.
    /// </summary>
    public static readonly DiagnosticDescriptor HiddenStepExecution = Error(
        "FOAM207",
        "Direct execution inside composition",
        "{0}",
        "Composition code runs a step or dispatches a message outside the tree.");

    /// <summary>
    /// A Mocha message's declared response does not match the step contract.
    /// </summary>
    public static readonly DiagnosticDescriptor IncompatibleMessageResponse = Error(
        "FOAM601",
        "Incompatible message response",
        "{0}",
        "The Mocha response cannot represent the step's result.");

    /// <summary>
    /// A resource has neither a supported disposal interface nor a release step.
    /// </summary>
    public static readonly DiagnosticDescriptor MissingResourceCleanup = Error(
        "FOAM504",
        "Missing resource release",
        "{0}",
        "The acquired resource has no automatic disposal contract and no explicit release.");

    /// <summary>
    /// A composition discards the successful result of a step.
    /// </summary>
    public static readonly DiagnosticDescriptor DiscardedSuccessfulValue = Warning(
        "FOAM208",
        "Discarded success value",
        new DiagnosticMessageFormat(static () =>
            FoamDiagnosticBuilder.MessageFormat(
                "FOAM208",
                AnalyzerResources.Errors_DiscardedSuccessfulValue_What,
                AnalyzerResources.Errors_DiscardedSuccessfulValue_Found,
                fix: null,
                avoid: null)
        ),
        "An effect-only composition discards a non-Unit success value.");

    /// <summary>
    /// An authored step execution method is not private.
    /// </summary>
    public static readonly DiagnosticDescriptor NonPrivateExecute = Error(
        "FOAM209",
        "Execute is not private",
        new DiagnosticMessageFormat(static () =>
            FoamDiagnosticBuilder.MessageFormat(
                "FOAM209",
                AnalyzerResources.Errors_NonPrivateExecute_What,
                AnalyzerResources.Errors_NonPrivateExecute_Found,
                AnalyzerResources.Errors_NonPrivateExecute_Fix,
                avoid: null)
        ),
        "A step's Execute method can be called directly, which skips its plan, its services and the cancellation check.");

    /// <summary>
    /// An untyped fallback handles every declared error from its source.
    /// </summary>
    public static readonly DiagnosticDescriptor FallbackHandlesEveryError = Warning(
        "FOAM304",
        "Untyped error fallback",
        new DiagnosticMessageFormat(static () =>
            FoamDiagnosticBuilder.MessageFormat(
                "FOAM304",
                AnalyzerResources.Errors_FallbackHandlesEveryError_What,
                AnalyzerResources.Errors_FallbackHandlesEveryError_Found,
                fix: null,
                avoid: AnalyzerResources.Errors_FallbackHandlesEveryError_Avoid)
        ),
        "A fallback handles every error from its source.");

    /// <summary>
    /// A composition uses an expression Foam cannot lower into its plan.
    /// </summary>
    public static readonly DiagnosticDescriptor UnrecognizedPlanConstruct = PlanError(
        "FOAM201",
        "Unrecognized plan construct",
        "A remaining expression has no supported static plan form.");

    /// <summary>
    /// A composition contains statements before its returned expression.
    /// </summary>
    public static readonly DiagnosticDescriptor StatementsBeforeCompositionReturn = PlanError(
        "FOAM211",
        "Statements before composition return",
        "The composition uses statements outside a supported return form.");

    /// <summary>
    /// A composition uses a step-returning helper that cannot be lowered into the plan.
    /// </summary>
    public static readonly DiagnosticDescriptor StepReturningHelper = PlanError(
        "FOAM212",
        "Helper returning a step",
        "A helper creates work that the generator cannot inspect as a plan.");

    /// <summary>
    /// A composition builds a step dynamically rather than declaring its plan statically.
    /// </summary>
    public static readonly DiagnosticDescriptor DynamicallyBuiltStep = PlanError(
        "FOAM213",
        "Dynamically built step",
        "Runtime data determines the structure or count of composed step instances.");

    /// <summary>
    /// Syntax errors or directives prevent Foam from lowering the Execute body.
    /// </summary>
    public static readonly DiagnosticDescriptor DirectiveInsideComposition = PlanError(
        "FOAM217",
        "Directive inside composition",
        "A directive prevents the generator from lifting the composition body.");

    public static readonly DiagnosticDescriptor DirectErrorValue = PlanError(
        "FOAM306",
        "Error value used outside a switch",
        "A whole error is used directly in a handler.");

    public static readonly DiagnosticDescriptor StepFromMapError = PlanError(
        "FOAM307",
        "Step returned from MapError",
        "MapError returned a step instead of an error.");

    public static readonly DiagnosticDescriptor ErrorFromOrElse = PlanError(
        "FOAM308",
        "Invalid OrElse result",
        "OrElse returned neither a step of the source result type, a wrapped failure, nor the received error.");

    public static readonly DiagnosticDescriptor StepsThatNeverRun = Warning(
        "FOAM220",
        "Steps that never run",
        "{0}",
        "Enumerable.Select creates a sequence of steps instead of composing them.");

    public static readonly DiagnosticDescriptor CollectionForEach = PlanError(
        "FOAM221",
        "ForEach of the collection",
        "The collection's ForEach discards steps that its callback creates.");

    public static readonly DiagnosticDescriptor HandlerOnStepWithoutErrors = Warning(
        "FOAM309",
        "Error handler on a step without errors",
        "{0}",
        "An error handler has a source that cannot fail.");

    public static readonly DiagnosticDescriptor ErrorSwitchWithoutCatchAll = PlanError(
        "FOAM310",
        "Incomplete error switch",
        "A handler switch does not cover a declared error or lacks a catch-all for open errors.");

    public static readonly DiagnosticDescriptor ValueTypeIsErrorType = PlanError(
        "FOAM311",
        "Value type is also an error type",
        "A caller cannot tell a value from an error of the same type.");

    public static readonly DiagnosticDescriptor ValidateWithoutErrors = Warning(
        "FOAM312",
        "Validate over steps without errors",
        "{0}",
        "None of the steps of a Validate group can fail.");

    public static readonly DiagnosticDescriptor RetryNeverRetries = Warning(
        "FOAM313",
        "Retry on an error that the step cannot have",
        "{0}",
        "The source of a Retry call cannot fail with the error that the call retries.");

    public static readonly DiagnosticDescriptor TypeCannotBeNamed = PlanError(
        "FOAM222",
        "Type cannot be named in generated code",
        "A type needed by a generated declaration or plan cannot be used in the generated file.");

    public static readonly DiagnosticDescriptor HandwrittenContractNotUsed = Warning(
        "FOAM224",
        "Step contract not used",
        new DiagnosticMessageFormat(static () =>
            FoamDiagnosticBuilder.MessageFormat(
                "FOAM224",
                AnalyzerResources.Errors_HandwrittenContractNotUsed_What,
                AnalyzerResources.Errors_HandwrittenContractNotUsed_Found,
                AnalyzerResources.Errors_HandwrittenContractNotUsed_Fix,
                avoid: null)
        ),
        "A composition creates a handwritten step without reading its same-project contract.");

    public static readonly DiagnosticDescriptor ParallelForEachWithoutAsynchronousWork = Warning(
        "FOAM226",
        "ParallelForEach without asynchronous work",
        "{0}",
        "The body of ParallelForEach never suspends, so its items run one at a time.");

    public static readonly DiagnosticDescriptor InvalidMaxDegreeOfParallelism = Error(
        "FOAM227",
        "Invalid maxDegreeOfParallelism",
        "{0}",
        "The constant maxDegreeOfParallelism of ParallelForEach is neither positive nor -1.");

    public static readonly DiagnosticDescriptor UnsupportedIfNullError = PlanError(
        "FOAM229",
        "Unsupported IfNull error",
        "IfNull needs a parameterless expression lambda whose body calls Foam's Error directly.");

    public static readonly DiagnosticDescriptor MissingOk = Error(
        "FOAM230",
        AnalyzerResources.Errors_MissingOk_Title,
        "{0}",
        AnalyzerResources.Errors_MissingOk_Description);

    public static readonly DiagnosticDescriptor PrivateMethodUsage = Error(
        "FOAM231",
        AnalyzerResources.Errors_PrivateMethodOutsidePlan_Title,
        "{0}",
        AnalyzerResources.Errors_PrivateMethodOutsidePlan_Description);

    /// <summary>
    /// The project sets a language version that cannot compile the generated code.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedLanguageVersion = Error(
        "FOAM702",
        "Unsupported C# version",
        "{0}",
        "The generated code needs C# 15, but the project sets an older language version.");

    public static bool IsPlanBindingError(string id)
        => id
            is "FOAM201"
                or "FOAM202"
                or "FOAM210"
                or "FOAM212"
                or "FOAM213"
                or "FOAM214"
                or "FOAM215"
                or "FOAM216"
                or "FOAM218"
                or "FOAM219"
                or "FOAM221"
                or "FOAM222"
                or "FOAM229"
                or "FOAM231"
                or "FOAM306"
                or "FOAM308"
                or "FOAM310"
                or "FOAM509"
                or "FOAM510"
                or "FOAM511";

    public static DiagnosticDescriptor GetDescriptor(string id) => s_byId[id];

    // A project must not switch off an error, because the program could then run without a check. 'NotConfigurable'
    // covers settings and pragmas. The compiler ignores [SuppressMessage] only for diagnostics with the tag 'Compiler'.
    private static DiagnosticDescriptor Error(string id, string title, LocalizableString message, string description)
        => Register(
            new(
                id,
                title,
                message,
                "Foam",
                DiagnosticSeverity.Error,
                isEnabledByDefault: true,
                description: description,
                helpLinkUri: DiagnosticDocs.HelpLink(id),
                customTags: [WellKnownDiagnosticTags.NotConfigurable, WellKnownDiagnosticTags.Compiler]));

    private static DiagnosticDescriptor Warning(string id, string title, LocalizableString message, string description)
        => Register(
            new(
                id,
                title,
                message,
                "Foam",
                DiagnosticSeverity.Warning,
                isEnabledByDefault: true,
                description: description,
                helpLinkUri: DiagnosticDocs.HelpLink(id)));

    private static DiagnosticDescriptor PlanError(string id, string title, string description)
        => Error(id, title, "{0}", description);

    private static DiagnosticDescriptor Register(DiagnosticDescriptor descriptor)
    {
        s_byId.Add(descriptor.Id, descriptor);
        return descriptor;
    }
}
