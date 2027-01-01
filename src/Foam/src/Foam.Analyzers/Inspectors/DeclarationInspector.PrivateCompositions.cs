using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class DeclarationInspector
{
    private EquatableArray<DeclarationInfo> ReadPrivateCompositions(
        InspectionContext owner,
        PrivateCompositions methods,
        EquatableArray<StepInputInfo> ownerInputs)
    {
        if (!methods.HasCalls)
        {
            return default;
        }

        var captured = new EquatableArray<StepInputInfo>(ownerInputs.Where(static input => !input.IsChild));
        var child = ownerInputs.FirstOrDefault(static input => input.IsChild)?.Name;
        var declarations = new List<DeclarationInfo>();
        var constructions = new Dictionary<StepIdentityInfo, List<(int, DeclarationInfo)>>();
        var token = owner.CancellationToken;
        for (var i = 0; i < methods.Count; i++)
        {
            methods.Current = i;
            var (method, identity, construction, _) = methods[i];
            ReadMethod(method, identity, construction, rejection: null);
        }
        methods.Current = -1;
        // Keep rejected plan uses distinct from helpers called only outside a plan.
        foreach (var (method, rejection) in methods.RejectedMethods)
        {
            ReadMethod(method, methods.Identity(method), construction: 0, rejection);
        }
        return new(
            declarations.Select(declaration =>
                constructions.TryGetValue(declaration.Contract.Identity, out var instances)
                    ? declaration with { PrivateConstructions = new(instances) }
                    : declaration
            ));

        void ReadMethod(IMethodSymbol method, StepIdentityInfo identity, int construction, DiagnosticInfo? rejection)
        {
            token.ThrowIfCancellationRequested();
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
                Site = LocationInfo.At(syntax.Identifier.GetLocation()),
                IsPrivateTemplate = construction == 0 && method.Arity != 0,
                TypeArguments = construction == 0 ? null : new(model.Compilation, method)
            };
            var result = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
            var value = context.WriteType(result, syntax.ReturnType, insideDeclaringType: true);
            var inputs = new List<StepInputInfo>(method.Parameters.Length);
            foreach (var parameter in method.Parameters)
            {
                var source = syntax.ParameterList.Parameters[parameter.Ordinal];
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
            var typeParameters =
                method.Arity == 0
                    ? null
                    : "<" + string.Join(", ", method.TypeParameters.Select(p => CSharpIdentifier.Escape(p.Name))) + ">";
            var constraints = string.Concat(
                method.TypeParameters.Select(parameter => ReadTypeParameterConstraints(parameter, context)));
            var contract = new StepContract(
                identity.Namespace,
                identity.Name,
                identity.Arity,
                value ?? "global::System.Object",
                new(inputs))
            {
                IsGrouped = identity.IsGrouped,
                PrivateOwnerArity = identity.PrivateOwnerArity,
                IsInvalid = context.HasUnnameableType,
                ResultType = FlowTypeInspector.Read(model.Compilation, result),
                Return = ExecutionReturn.Composition
            };
            var failing = FailingPattern.FindCompositionFailure(model, syntax, token);
            rejection ??=
                failing is null && child is not null
                    ? PrivateMethodDiagnostics.ChildUse(model, syntax, method, child, token)
                    : null;
            var plan = (
                rejection is { } issue
                    ? new PlanBodyInfo(
                        context.Site,
                        default,
                        new CallOperationInfo(issue.Location, null, default, 0) { BindingDiagnostic = issue },
                        CallCount: 1)
                    : ReadPlan(context, syntax, failing, methods)) with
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
                TypeParameters = typeParameters,
                TypeParameterConstraints = constraints,
                ValueWithoutNullable = contract.Value.TrimEnd('?')
            };
            var declaration = new DeclarationInfo(shape, contract, plan);
            if (construction == 0)
            {
                declarations.Add(declaration);
            }
            else
            {
                if (!constructions.TryGetValue(identity, out var instances))
                {
                    constructions.Add(identity, instances = []);
                }
                instances.Add((construction, declaration));
            }
            owner.Diagnostics.AddRange(context.Diagnostics);
            if (context.Dependencies is { } dependencies)
            {
                foreach (var tree in dependencies)
                {
                    owner.AddDependency(tree);
                }
            }
        }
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
        // Generated factory types can expose a pattern that was safe to bind in the authored compilation.
        failing ??= overloads.FindFailingPattern(body, token);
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
