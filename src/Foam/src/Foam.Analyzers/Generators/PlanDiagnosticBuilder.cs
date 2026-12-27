using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Formats diagnostics for compositions that cannot be lowered into a plan.
/// </summary>
internal static class PlanDiagnosticBuilder
{
    public static DiagnosticInfo Build(StepIdentityInfo step, PlanNodeRejectionInfo rejection, Location location)
    {
        var tree = location.SourceTree;
        var root = tree?.GetRoot();
        var node = root?.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        var expression = node?.ToString() ?? rejection.Reason;
        var owner = step.DisplayName;
        var directive =
            root?.FindTrivia(location.SourceSpan.Start, findInsideTrivia: true).GetStructure()
            ?? node?.DescendantTrivia()
                .FirstOrDefault(trivia => trivia.IsDirective && trivia.Span == location.SourceSpan)
                .GetStructure();
        var diagnostic = rejection.Reason switch
        {
            "FOAM308" when rejection.Detail is { } value => HandlerRules.InvalidOrElse(
                location,
                expression,
                owner,
                value),
            "unresolved factory construction" when rejection.Detail is { } example => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What($"Foam cannot infer the type arguments for '{expression}' in '{owner}'.")
                .Guide(
                    $"Specify the type arguments explicitly: '{example}'. Replace the type parameter names with actual types."),
            "verified factory type arguments" when rejection.Detail is { } example => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What($"Foam cannot infer the type arguments for '{expression}' in '{owner}'.")
                .Guide($"Specify the type arguments explicitly: '{example}'."),
            "unverified imported wrapper construction" => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What($"Foam cannot infer the type arguments for '{expression}' in '{owner}'.")
                .Found("The generator cannot verify the constructed factory.")
                .Guide("Write the factory's type arguments explicitly, or compose the child step directly."),
            "unresolved factory construction" => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What($"'{expression}' in '{owner}' binds to the wrong operation.")
                .Found("The generator cannot verify the constructed factory.")
                .Guide("Qualify the intended target and write its type arguments explicitly."),
            "unknown type argument" when rejection.Detail is { } unknown => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What($"Foam does not know the type argument '{unknown}' of '{expression}' in '{owner}'.")
                .Found("Another source generator can declare it, but source generators do not see each other's code.")
                .Guide(
                    $"Declare '{unknown}' in your own code, or write a type argument that Foam knows, "
                        + "such as 'object'."),
            "statements before return" => Statements(location, node, owner),
            "step-returning helper" => FoamDiagnosticBuilder
                .Create(Errors.StepReturningHelper, location)
                .What(
                    $"'{owner}' composes the result of helper '{(node is InvocationExpressionSyntax call ? call.Expression : expression)}'.")
                .Guide("Compose the helper's steps directly at this call site.")
                .Avoid("Do not replace the helper with another method that returns a step."),
            ComputedPlanTypes.DynamicStepRejection => FoamDiagnosticBuilder
                .Create(Errors.DynamicallyBuiltStep, location)
                .What($"'{owner}' builds steps dynamically in '{expression}'.")
                .Found($"'{expression}' determines the work at runtime.")
                .Guide(
                    $"Run the data-dependent work inside a leaf returning 'Result<{rejection.Detail ?? "T"}>'. "
                        + "Compose that leaf at this site.")
                .Avoid("Do not move dynamic plan construction into an 'IStep<T>' helper."),
            "method syntax or directives" when directive is DirectiveTriviaSyntax => FoamDiagnosticBuilder
                .Create(Errors.DirectiveInsideComposition, location)
                .What($"'{owner}.Execute' contains a directive inside the composition.")
                .Found($"Found '{directive}'.")
                .Guide("Place the directive around the complete Execute declaration, not inside it."),
            "method syntax or directives" => FoamDiagnosticBuilder
                .Create(Errors.DirectiveInsideComposition, location)
                .What($"'{owner}.Execute' does not have a liftable body.")
                .Guide("Correct the method syntax and return one composition expression."),
            ForEachTypes.MissingItem => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found($"The generator cannot infer the {rejection.Detail} item type.")
                .Guide("Write the item type: '(Line line) => ...'."),
            ForEachTypes.DynamicItem => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found($"'{rejection.Detail}' does not support 'dynamic' items.")
                .Guide(
                    "Convert the items to a static type before the loop, for example with "
                        + "'items.Select(item => (Line)item)', and do not declare the item as 'dynamic'."),
            "unresolved Ok argument" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found("The generator cannot infer the value type of 'Flow.Ok'.")
                .Guide(
                    "Specify the type argument on 'Flow.Ok', for example 'Flow.Ok<int>(y + 1)'."
                        + (
                            rejection.Detail is { } form
                                ? $" For this call, replace 'T' in '{form}' with the value type."
                                : "")),
            ComputedPlanTypes.OkValueRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found($"'Flow.Ok' cannot take a value of the type '{rejection.Detail}'.")
                .Guide(
                    rejection.Detail == "void"
                        ? "Make this call in a step whose 'Execute' returns 'void', and compose that step."
                        : "Pass a value whose type can be a type argument, for example an array instead of a span."),
            ComputedPlanTypes.RefStructRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose the branch that reads '{expression}'.")
                .Found($"'{expression}' has the type '{rejection.Detail}', and a branch cannot take a ref struct.")
                .Guide(
                    "Match the value that it comes from, for example the string or the array, or compute what the branch needs with 'Map' first."),
            "projection binding error" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found("The generator cannot bind the Map block.")
                .Guide("Check the block's references and types before composing it."),
            "projection writes slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found($"The projection writes '{rejection.Detail}', a value from the composition.")
                .Guide("Copy the value to a local variable before changing it."),
            "expression writes slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found($"The expression writes '{rejection.Detail}', a value from the composition.")
                .Guide("Compute the new value with let or Map, or change it inside a leaf."),
            "value outside the copy" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose the expression that reads '{rejection.Detail}'.")
                .Found(
                    $"'{rejection.Detail}' is declared outside that expression, and generated code cannot carry its value there.")
                .Guide(
                    $"Declare '{rejection.Detail}' in the expression that reads it, or pass the value on with 'let', 'Then' or a pattern of the condition."),
            "expression hides slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose the expression.")
                .Found(
                    $"The expression reads the outer variable '{rejection.Detail}' and declares a local variable '{rejection.Detail}'.")
                .Guide($"Rename the local variable '{rejection.Detail}'."),
            "projection hides slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose the projection.")
                .Found(
                    $"The projection reads the outer variable '{rejection.Detail}' and declares a local variable '{rejection.Detail}'.")
                .Guide($"Rename the local variable '{rejection.Detail}'."),
            TypeNameDiagnostic.FileLocal or TypeNameDiagnostic.Anonymous or TypeNameDiagnostic.Dynamic =>
                TypeNameDiagnostic.Build(location, owner, rejection.Reason, rejection.Detail),
            "unnameable computed value" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found("Generated code cannot name the type of the computed value.")
                .Guide("Use a named type or tuple for the computed value."),
            ComputedPlanTypes.ChildValueRejection => FoamDiagnosticBuilder
                .Create(Errors.UnmatchedArgument, location)
                .What(
                    $"'{node?.Ancestors().FirstOrDefault(static item => item is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)}' cannot bind argument '{expression}'.")
                .Found(
                    $"The wrapper takes a child that returns a reference type. This one returns '{rejection.Detail}'.")
                .Guide("Map the child to a reference type, or use a wrapper without 'where T : class'."),
            ComputedPlanTypes.GuessedTypeRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found("An extension method hides the type of this expression until the step factories exist.")
                .Guide($"Cast the value to its type: '({rejection.Detail})({expression})'."),
            FailingPattern.Rejection => FailingPattern.Reject(location, owner, expression),
            "no liftable composition" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}.Execute' has no liftable composition plan.")
                .Guide($"Fix the diagnostics for '{owner}.Execute' before composing it."),
            "callee has no liftable plan" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found("The called step has no liftable composition plan.")
                .Guide("Fix the diagnostics for the called step before composing it."),
            _ => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What($"'{owner}' cannot compose '{expression}'.")
                .Found(node is null ? rejection.Reason + "." : $"'{node.Kind()}' has no plan node for this use.")
                .Guide("Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site.")
                .Avoid("Do not cast the expression to 'IStep<T>' to hide its shape.")
        };
        return diagnostic.Step(owner).PlanRejection(rejection.Reason, owner).Build();
    }

    private static FoamDiagnosticBuilder Statements(Location location, SyntaxNode? node, string step)
    {
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.StatementsBeforeCompositionReturn, location)
            .What($"'{step}.Execute' contains statements before its composition return.")
            .Guide("Return one composition expression. Move imperative work into a leaf.");
        if (node?.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Body?.Statements.LastOrDefault()
            is ReturnStatementSyntax { Expression: { } returned })
        {
            diagnostic.Found($"Found '{node}' before '{returned}'.");
        }
        else if (node is not null)
        {
            diagnostic.Found($"Found '{node}'.");
        }
        return diagnostic;
    }
}
