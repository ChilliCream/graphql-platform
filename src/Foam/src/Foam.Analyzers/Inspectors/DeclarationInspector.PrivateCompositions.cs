using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class DeclarationInspector
{
    private EquatableArray<DeclarationInfo> ReadPrivateCompositions(
        InspectionContext owner,
        PrivateCompositions methods,
        EquatableArray<StepInputInfo> ownerInputs)
    {
        if (methods.Count == 0)
        {
            return default;
        }

        var captured = new EquatableArray<StepInputInfo>(ownerInputs.Where(static input => !input.IsChild));
        var declarations = new List<DeclarationInfo>();
        var token = owner.CancellationToken;
        for (var i = 0; i < methods.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (method, identity) = methods[i];
            var syntax = (MethodDeclarationSyntax)method.DeclaringSyntaxReferences[0].GetSyntax(token);
            var part = (TypeDeclarationSyntax)syntax.Parent!;
            var model = owner.SemanticModel;
            if (model.SyntaxTree != syntax.SyntaxTree)
            {
                owner.AddDependency(syntax.SyntaxTree);
                model = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
            }
            var context = new InspectionContext(part, owner.Type, model, owner.Symbols, token)
            {
                Site = LocationInfo.At(syntax.Identifier.GetLocation())
            };
            var result = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
            var value = context.WriteType(result, syntax.ReturnType, insideDeclaringType: true);
            var inputs = new List<StepInputInfo>(method.Parameters.Length);
            foreach (var parameter in method.Parameters)
            {
                var source = syntax.ParameterList.Parameters[parameter.Ordinal];
                if (parameter.IsParams)
                {
                    var replacement = FoamMessage.SingleLine(source.WithModifiers(default).ToString());
                    context.Diagnostics.Add(
                        FoamDiagnosticBuilder
                            .Create(Errors.NonValueInput, source.GetLocation())
                            .Step(identity.DisplayName)
                            .Input(parameter.Name)
                            .What(
                                string.Format(
                                    StepInputInspector_Inspect_WhatNonValueInput,
                                    parameter.Name,
                                    identity.DisplayName))
                            .Found(string.Format(StepInputInspector_Inspect_FoundNonValueInput, source))
                            .FixWithMessage(replacement, string.Format(StepInputInspector_Inspect_Fix, replacement))
                            .Build());
                }
                var name =
                    context.WriteType(parameter.Type, source, insideDeclaringType: true) ?? "global::System.Object";
                // The private method cannot declare facts about its arguments or result.
                inputs.Add(
                    new(parameter.Name, name, SymbolExtensions.DefaultFor(parameter, name), null, default)
                    {
                        IsScalar = parameter.Type.IsScalar(),
                        StaticType = FlowTypeInspector.Read(model.Compilation, parameter.Type)
                    });
            }
            var contract = new StepContract(
                identity.Namespace,
                identity.Name,
                identity.Arity,
                value ?? "global::System.Object",
                new(inputs))
            {
                IsGrouped = identity.IsGrouped,
                PrivateOwnerArity = identity.PrivateOwnerArity,
                IsInvalid = context.HasUnnameableType || method.Parameters.Any(static parameter => parameter.IsParams),
                ResultType = FlowTypeInspector.Read(model.Compilation, result),
                Return = ExecutionReturn.Composition
            };
            var failing = FailingPattern.FindCompositionFailure(model, syntax, token);
            var plan = ReadPlan(context, syntax, failing, methods) with
            {
                CapturedInputs = captured,
                ParameterOffsets = new(
                    syntax.ParameterList.Parameters.Select(parameter =>
                        parameter.Identifier.SpanStart - syntax.SpanStart
                    ))
            };
            var type = owner.Type;
            var shape = new RecordInfo(
                ExecutionMethodKind.Composition,
                type.IsValueType ? "record struct" : "record",
                "private",
                contract.Value,
                syntax.SyntaxTree.FilePath)
            {
                Group = type.GetStepGroup(),
                PrivateCompositionOwner =
                    CSharpIdentifier.Escape(type.Name)
                    + (
                        type.Arity == 0
                            ? ""
                            : "<"
                                + string.Join(
                                    ", ",
                                    type.TypeParameters.Select(static parameter =>
                                        CSharpIdentifier.Escape(parameter.Name)
                                    ))
                                + ">"),
                ExternAliases = context.ExternAliases,
                ValueWithoutNullable = contract.Value.TrimEnd('?')
            };
            declarations.Add(new(shape, contract, plan));
            owner.Diagnostics.AddRange(context.Diagnostics);
            if (context.Dependencies is { } dependencies)
            {
                foreach (var tree in dependencies)
                {
                    owner.AddDependency(tree);
                }
            }
        }
        return new(declarations);
    }

    private PlanBodyInfo ReadPlan(
        InspectionContext context,
        MethodDeclarationSyntax body,
        SyntaxNode? failing,
        PrivateCompositions? methods)
    {
        var type = context.Type;
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        var plan = failing is null
            ? context.Inspect<PlanBodyInfo>(new PlanInspector(context, usingResolver, overloads, methods), body)!
            : new PlanBodyInfo(context.Site, default, PlanInspector.Reject(failing), CallCount: 0);
        return plan with
        {
            Authored = failing is null
                ? PragmaWarningScope.Read(PlanNodeSourceInfo.Read(body, type, model, token), body, token)
                : null,
            BaseTypes = ReadBaseTypes(type),
            ValueLocation = LocationInfo.At(body.ReturnType.GetLocation())
        };
    }
}
