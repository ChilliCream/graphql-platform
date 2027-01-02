using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Identifies the owning marker and reads a single declaration and its execution contract.
/// </summary>
internal sealed partial class DeclarationInspector(FactoryUsingResolver usingResolver, OverloadBinder overloads)
    : ISyntaxInspector
{
    private const string EntryName = "RunAsync";
    private const string ReplaceName = "Replace";

    public HashSet<SyntaxTree>? Dependencies { get; private set; }

    public bool HasExternalParts { get; private set; }

    /// <summary>
    /// Finds the type declarations of a file that can have the step marker.
    /// </summary>
    public static IEnumerable<TypeDeclarationSyntax> FindCandidates(SyntaxNode root)
        => root.DescendantNodes(static parent =>
                parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax
            )
            .OfType<TypeDeclarationSyntax>()
            .Where(static type => type.AttributeLists.Count > 0);

    public bool TryHandle(
        KnownTypeSymbols symbols,
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken,
        out SyntaxInfo? info)
    {
        info = null;
        if (node is not TypeDeclarationSyntax syntax
            || model.GetDeclaredSymbol(syntax, cancellationToken) is not { } type)
        {
            return false;
        }

        // A body edit in another partial file can leave the declaration surface unchanged.
        if (type.DeclaringSyntaxReferences.Length > 1)
        {
            HasExternalParts |= type.DeclaringSyntaxReferences.Any(part => part.SyntaxTree != syntax.SyntaxTree);
        }

        foreach (var attribute in type.GetAttributes())
        {
            if (!symbols.IsStep(attribute.AttributeClass))
            {
                continue;
            }

            // Only the partial declaration with the marker owns the output.
            if (attribute.ApplicationSyntaxReference is not { } reference
                || reference.SyntaxTree != syntax.SyntaxTree
                || !syntax.Span.Contains(reference.Span))
            {
                return false;
            }

            var context = new InspectionContext(syntax, type, model, symbols, cancellationToken);
            var hasValidContainers = ValidateContainingTypes(context);
            var declaration = hasValidContainers ? Read(context) : null;
            if (context.Dependencies is { } dependencies)
            {
                if (Dependencies is null)
                {
                    Dependencies = dependencies;
                }
                else
                {
                    Dependencies.UnionWith(dependencies);
                }
            }
            var result = new InspectionInfo(declaration, new(context.Diagnostics))
            {
                PrivateCompositions = declaration is null ? default : context.PrivateCompositions
            };
            info =
                declaration is null && context.Diagnostics.Count != 0 && hasValidContainers && !type.IsFileLocal
                    ? result with { InvalidContract = ReadInvalidContract(context) }
                    : result;
            return true;
        }

        return false;
    }

    private static StepContract ReadInvalidContract(InspectionContext context)
    {
        var type = context.Type;
        var symbols = context.Symbols;
        var cancellationToken = context.CancellationToken;
        var model = context.SemanticModel;
        // Keep the identity of a rejected declaration for binding, without publishing a factory.
        var method = type.GetMembers("Execute").OfType<IMethodSymbol>().FirstOrDefault();
        var returned = method?.ReturnType as INamedTypeSymbol;
        if (returned?.IsTask() == true)
        {
            returned = returned.TypeArguments[0] as INamedTypeSymbol;
        }
        var value =
            returned is { TypeArguments.Length: 1 }
            && (returned.IsDefinition(symbols.Step) || returned.IsDefinition(symbols.Result))
            && !type.IsGenericType
                ? returned.TypeArguments[0]
                : null;
        var constructor = StepConstructorInspector.FindSourceConstructor(type, cancellationToken);
        var inputs = constructor is null
            ? default
            : new EquatableArray<StepInputInfo>(
                constructor.Parameters.Select(parameter =>
                    StepInputInspector.CreateInput(parameter, model.Compilation, symbols)
                ));
        return new StepContract(
            type.GetStepIdentity().Namespace,
            type.Name,
            type.Arity,
            value?.TypeName() ?? "global::System.Object",
            inputs)
        {
            IsInvalid = true,
            IsGrouped = type.ContainingType is not null,
            ResultType = FlowTypeInspector.Read(model.Compilation, value),
            Ensures = method is null
                ? default
                : SymbolExtensions.GetAttributeTypes(method.GetReturnTypeAttributes(), symbols.EnsuringAttributes),
            RequiresResult = method is null
                ? default
                : SymbolExtensions.GetAttributeTypes(method.GetReturnTypeAttributes(), symbols.RequiresAttribute),
            OpenEnsures = method is null
                ? default
                : OpenConditions
                    .Read(method, method.GetReturnTypeAttributes(), symbols.ProvesNameAttribute, model.Compilation)
                    .Open
        };
    }

    private DeclarationInfo? Read(InspectionContext context)
    {
        if (ValidateDeclaration(context) is not { } record
            || InspectPlanName(context) is not { } basePlan)
        {
            return null;
        }

        if (StepInputInspector.Inspect(context, record) is not { } inputs
            || ReadExecutionMethod(context) is not { } execution)
        {
            return null;
        }

        var message =
            context.Inspect<MediatorMessageInfo>(new MochaMessageInspector(context, execution.ValueType), record);
        if (!ValidateWrapper(context, execution, inputs, message))
        {
            return null;
        }

        return ReadContract(context, execution, inputs, message, basePlan);
    }

    private static EquatableArray<string> ReadBaseTypes(INamedTypeSymbol type)
    {
        List<string>? types = null;
        for (var parent = type.BaseType; parent is { SpecialType: SpecialType.None }; parent = parent.BaseType)
        {
            (types ??= []).Add(parent.OriginalDefinition.GetQualifiedMetadataName());
        }

        return types is null ? default : new(types);
    }

    internal static bool HasSupportedRecordShape(INamedTypeSymbol type, RecordDeclarationSyntax declaration)
        => !type.IsAbstract
        && !type.IsFileLocal
        && !type.IsRefLikeType
        && (!type.IsValueType || type.IsReadOnly)
        && declaration.Modifiers.Any(SyntaxKind.PartialKeyword);

    private static RecordDeclarationSyntax? ValidateDeclaration(InspectionContext context)
    {
        var type = context.Type;
        var syntax = context.Syntax;
        var site = context.Site;
        var diagnostics = context.Diagnostics;
        var cancellationToken = context.CancellationToken;
        if (syntax is not RecordDeclarationSyntax declaration
            || !HasSupportedRecordShape(type, declaration))
        {
            diagnostics.Add(InvalidRecord());
            return null;
        }

        if (type.InstanceConstructors.FirstOrDefault(constructor =>
                !constructor.IsImplicitlyDeclared
                && StepConstructorInspector.FindPrimaryDeclaration(constructor, cancellationToken) is null
            ) is
            { } constructor)
        {
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.NonPositionalStorage, site)
                    .Step(type.TypeName())
                    .What(
                        string.Format(DeclarationInspector_ValidateDeclaration_WhatNonPositionalConstructor, type.Name))
                    .Found(
                        string.Format(
                            DeclarationInspector_ValidateDeclaration_FoundNonPositionalConstructor,
                            constructor,
                            declaration.ParameterList?.ToString() ?? "()"))
                    .Guide(
                        string.Format(
                            DeclarationInspector_ValidateDeclaration_GuideNonPositionalConstructor,
                            StepInputInspector.RecordDeclaration(declaration)))
                    .Avoid(DeclarationInspector_ValidateDeclaration_Avoid)
                    .Build());
            return null;
        }

        return declaration;

        DiagnosticInfo InvalidRecord()
        {
            var recordSyntax = syntax as RecordDeclarationSyntax;
            var recordKind = recordSyntax?.ClassOrStructKeyword.Text;
            var authored =
                $"{syntax.Modifiers} {syntax.Keyword.Text} "
                + (string.IsNullOrEmpty(recordKind) ? "" : recordKind + " ")
                + syntax.Identifier.Text
                + syntax.TypeParameterList
                + recordSyntax?.ParameterList;
            var replacement = syntax is RecordDeclarationSyntax step
                ? StepInputInspector.RecordDeclaration(step)
                : $"partial record {syntax.Identifier.Text}{syntax.TypeParameterList}";
            return FoamDiagnosticBuilder
                .Create(Errors.InvalidStepRecord, site)
                .Step(type.TypeName())
                .What(string.Format(DeclarationInspector_InvalidRecord_What, type.Name))
                .Found(string.Format(DeclarationInspector_InvalidRecord_Found, authored.Trim()))
                .Guide(string.Format(DeclarationInspector_InvalidRecord_Guide, replacement))
                .Build();
        }
    }

    private static bool ValidateContainingTypes(InspectionContext context)
    {
        var type = context.Type;
        for (var container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            foreach (var declaration in container.DeclaringSyntaxReferences)
            {
                if (declaration.SyntaxTree != context.Syntax.SyntaxTree)
                {
                    context.AddDependency(declaration.SyntaxTree);
                }
            }

            string what;
            string guide;
            var step = type.GetStepIdentity().DisplayName;
            var name = container.GetStepPath();
            if (container is not { TypeKind: TypeKind.Class, Arity: 0, IsFileLocal: false })
            {
                what = string.Format(DeclarationInspector_ValidateContainingTypes_WhatInvalid, step, name);
                guide = DeclarationInspector_ValidateContainingTypes_GuideInvalid;
            }
            else if (type.DeclaredAccessibility != Accessibility.Private
                && container.HasAttribute(context.Symbols.StepAttribute))
            {
                what = string.Format(DeclarationInspector_ValidateContainingTypes_WhatNotPrivate, step, name);
                guide = DeclarationInspector_ValidateContainingTypes_GuideNotPrivate;
            }
            else if (FindNonPartialPart(container, context.CancellationToken) is { } part)
            {
                var kind =
                    part is RecordDeclarationSyntax record && record.ClassOrStructKeyword.RawKind != 0
                        ? part.Keyword.Text + " " + record.ClassOrStructKeyword.Text
                        : part.Keyword.Text;
                var replacement = $"{part.Modifiers} partial {kind} {part.Identifier.Text}".TrimStart();
                what = string.Format(DeclarationInspector_ValidateContainingTypes_WhatPartial, step, name);
                guide = string.Format(DeclarationInspector_ValidateContainingTypes_GuidePartial, replacement);
            }
            else
            {
                continue;
            }
            context.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.InvalidStepRecord, context.Site)
                    .Step(step)
                    .What(what)
                    .Guide(guide)
                    .Build());
            return false;
        }
        return true;
    }

    private static TypeDeclarationSyntax? FindNonPartialPart(INamedTypeSymbol type, CancellationToken cancellationToken)
        => type
            .DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken))
            .OfType<TypeDeclarationSyntax>()
            .FirstOrDefault(static part => !part.Modifiers.Any(SyntaxKind.PartialKeyword));

    private static bool HasInternalFactory(InspectionContext context, string name)
        => context
            .Type.ContainingNamespace.GetTypeMembers(name, 0)
            .Any(type =>
                !type.IsFileLocal
                && type.DeclaringSyntaxReferences.Any(reference =>
                    reference.GetSyntax(context.CancellationToken) is TypeDeclarationSyntax declaration
                    && declaration.Modifiers.Any(SyntaxKind.InternalKeyword)
                )
            );

    private static bool ValidateFactoryName(InspectionContext context, StepGroupInfo group, string name)
    {
        var valid = true;
        foreach (var type in context.Type.ContainingNamespace.GetTypeMembers(name, 0))
        {
            var invalid = type is { IsStatic: true, TypeKind: TypeKind.Class }
                ? FindNonPartialPart(type, context.CancellationToken)
                : type.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken);
            if (invalid is null)
            {
                continue;
            }
            context.AddDependency(invalid.SyntaxTree);
            var site = invalid is TypeDeclarationSyntax declaration
                ? declaration.Identifier.GetLocation()
                : invalid.GetLocation();
            var owner = type.GetStepPath();
            var path = group.Namespace.Length == 0 ? group.Path : group.Namespace + "." + group.Path;
            context.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.ReservedStepType, site)
                    .Step(owner)
                    .What(string.Format(DeclarationInspector_ValidateFactoryName_What, owner, path))
                    .Guide(string.Format(DeclarationInspector_ValidateFactoryName_Guide, owner))
                    .Build());
            valid = false;
        }
        return valid;
    }

    private static RecordFlags? InspectPlanName(InspectionContext context)
    {
        var type = context.Type;
        var diagnostics = context.Diagnostics;
        var site = context.Site;
        var hasReservedPlan = false;
        var mayHaveGeneratedBasePlan = false;
        var model = context.SemanticModel;
        var symbols = context.Symbols;
        foreach (var member in type.GetMembers("Plan"))
        {
            ReportReservedPlan(member);
        }

        // Base members can occupy the reserved name or suppress synthesis of positional properties.
        for (var parent = type.BaseType; parent is { IsRecord: true }; parent = parent.BaseType)
        {
            foreach (var part in parent.DeclaringSyntaxReferences)
            {
                if (part.SyntaxTree != context.Syntax.SyntaxTree)
                {
                    context.AddDependency(part.SyntaxTree);
                }
            }

            var isSource = !parent.DeclaringSyntaxReferences.IsEmpty;
            mayHaveGeneratedBasePlan |=
                isSource && parent.GetAttributes().Any(attribute => symbols.IsStep(attribute.AttributeClass));
            foreach (var member in parent.GetMembers("Plan"))
            {
                if (!model.Compilation.IsSymbolAccessibleWithin(member, type))
                {
                    continue;
                }

                if (!isSource && IsGeneratedPlan(member, parent, symbols))
                {
                    mayHaveGeneratedBasePlan = true;
                }
                else
                {
                    ReportReservedPlan(member);
                }
            }
        }

        return hasReservedPlan || ConflictsWith(context, "Plan") ? null
            : mayHaveGeneratedBasePlan ? RecordFlags.MayHaveGeneratedBasePlan : RecordFlags.None;

        void ReportReservedPlan(ISymbol member)
        {
            hasReservedPlan = true;
            var source = member.Locations.FirstOrDefault(static location => location.IsInSource);
            diagnostics.Add(ReservedStepMember(context, source is null ? site : LocationInfo.At(source), member.Name));
        }
    }

    private DeclarationInfo? ReadContract(
        InspectionContext context,
        ExecutionMethod execution,
        EquatableArray<StepInputInfo> inputs,
        MediatorMessageInfo? message,
        RecordFlags basePlan)
    {
        context.UseModelFor(execution.Syntax);
        var type = context.Type;
        var syntax = context.Syntax;
        var site = context.Site;
        var diagnostics = context.Diagnostics;
        var model = context.SemanticModel;
        var symbols = context.Symbols;
        var cancellationToken = context.CancellationToken;
        var (method, body, kind, resultType, executionParameters) = execution;
        if (context.WriteType(resultType, body.ReturnType, signature: true) is not { } value)
        {
            return null;
        }

        var runtimeValue =
            kind != ExecutionMethodKind.Composition && message is null
                ? context.WriteType(resultType, body.ReturnType, runtime: true)!
            : resultType.IsReferenceType && resultType.NullableAnnotation == NullableAnnotation.Annotated
                ? value.TrimEnd('?') : value;
        var valueWithoutNullable = context.WriteType(
            resultType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : resultType,
            body.ReturnType,
            runtime: true)!;
        var leaf =
            execution.Return == ExecutionReturn.Result
                ? LeafInspector.Read(symbols, body, model, cancellationToken, context)
                : null;
        if (leaf?.OpenError is { } openError)
        {
            diagnostics.Add(
                openError.Helper is { } helper
                    ? OpenHelperError(context, helper, openError.Type, openError.Location)
                    : OpenGenericLeafResult(context, execution, openError.Type, isError: true));
            return null;
        }
        if (context.HasUnnameableType)
        {
            return null;
        }

        var failing =
            kind == ExecutionMethodKind.Composition
                ? FailingPattern.FindCompositionFailure(model, body, cancellationToken)
                : null;
        var errors = leaf?.Errors ?? default;
        var emitsResult = message is { HasResult: true };
        if (ConflictsWith(context, "Result")
            || ConflictsWithEntry(context)
            || message is not null && ConflictsWith(context, "Handler")
            || emitsResult && ConflictsWith(context, "Error")
            || (leaf?.CanFail == true || failing is null && CallsShadowedError(context, kind, body))
                && (ConflictsWith(context, "Error") || ConflictsWithParameter(context, method, "Error")))
        {
            return null;
        }
        var conditions = new ConditionAttributeInspector(context, kind == ExecutionMethodKind.Composition, resultType);
        inputs = conditions.InspectInputs(inputs);
        var contract = new StepContract(type.GetStepIdentity().Namespace, type.Name, type.Arity, value, inputs)
        {
            IsGrouped = type.ContainingType is not null,
            Errors = errors,
            ErrorTypes = leaf?.ErrorTypes ?? default,
            HasUnreliableErrors = leaf?.HasRejectedOutcome == true,
            Return = execution.Return,
            IsSynchronous = kind == ExecutionMethodKind.Sync,
            Services = ReadDependencies(context, execution, ParameterSource.Required),
            OptionalResources = ReadDependencies(context, execution, ParameterSource.OptionalScope),
            HasUnknownServices = executionParameters.Any(static parameter => parameter.Kind == ParameterSource.Context),
            ResultType = FlowTypeInspector.Read(model.Compilation, resultType),
            Ensures = context.ReadConditions(method.GetReturnTypeAttributes(), symbols.EnsuringAttributes, body),
            OpenEnsures = conditions.InspectResult(method),
            RequiresResult = conditions.InspectResultRequirements(method, body),
            Requires = ReadScopeRequirements(context),
            // Read last: the lines above collect them.
            PrivateConditions = context.PrivateConditions,
            HasImplicitConversion = type.HasImplicitConversion(),
            HasAuthoredStepInterface = type.AllInterfaces.Any(item => item.IsDefinition(symbols.Step)),
            ScopeType = !type.IsGenericType && inputs.Any(static input => input.IsChild) ? type.TypeName() : null,
            Resources = ReadDependencies(context, execution, ParameterSource.Scoped)
        };
        if (context.HasUnnameableType)
        {
            return null;
        }

        var methods =
            kind == ExecutionMethodKind.Composition && failing is null ? new PrivateCompositions(context) : null;
        var plan = kind == ExecutionMethodKind.Composition ? ReadPlan(context, body, failing, methods) : null;
        if (methods is { HasCalls: true })
        {
            context.PrivateCompositions = ReadPrivateCompositions(context, methods, contract.Inputs);
        }
        if (plan is not null && HasName(context.Type, "Error"))
        {
            // A composition gets a nested Error only if it is a wrapper or linking finds an escaping failure.
            plan = plan with { ErrorNameTaken = true };
        }
        var group = type.GetStepGroup();
        var access = type.GetFactoryAccessibility();
        var visibility = access == Accessibility.Public ? "public" : "internal";
        var omitFactory = access == Accessibility.Private;
        if (group is not null && !omitFactory)
        {
            group = group with
            {
                HasInternalFactoryClass = HasInternalFactory(context, group.FactoryClass),
                HasInternalChainClass = HasInternalFactory(context, group.ChainClass)
            };
            omitFactory = !ValidateFactoryName(context, group, group.FactoryClass);
            if (inputs is { Count: > 0 } && inputs[0].IsChild)
            {
                omitFactory |= !ValidateFactoryName(context, group, group.ChainClass);
            }
        }
        var isClosedLeaf =
            kind != ExecutionMethodKind.Composition
            && (type.IsSealed || type.IsValueType)
            && !contract.HasAuthoredStepInterface;
        var constraints =
            type.Arity == 0
                ? ""
                : string.Concat(
                    type.TypeParameters.Select(parameter => ReadTypeParameterConstraints(parameter, context)));
        if (context.HasUnnameableType)
        {
            return null;
        }

        var canAssume =
            symbols.ReferencesTesting
            && (
                contract.HasRequirements
                || StepRequirement.Read(
                    type.BaseType,
                    context.SemanticModel.Compilation,
                    symbols,
                    context.CancellationToken)
                    is not null);
        var shape = new RecordInfo(
            kind,
            type.IsValueType ? "record struct" : "record",
            visibility,
            runtimeValue,
            syntax.SyntaxTree.FilePath)
        {
            TypeParameters =
                type.Arity == 0
                    ? null
                    : "<" + string.Join(", ", type.TypeParameters.Select(p => CSharpIdentifier.Escape(p.Name))) + ">",
            ExternAliases = context.ExternAliases,
            Group = group,
            OmitFactory = omitFactory,
            TypeParameterConstraints = constraints,
            ExecutionParameters = executionParameters,
            Message = message,
            PlanLocation =
                kind == ExecutionMethodKind.Composition ? null : LocationInfo.ReadMapped(body.Identifier.GetLocation()),
            ValueWithoutNullable = valueWithoutNullable,
            Flags =
                (UsesName(context, ReplaceName) ? RecordFlags.HasReplaceMember : RecordFlags.None)
                | (canAssume ? RecordFlags.CanAssume : RecordFlags.None)
                | (
                    canAssume && UsesName(context, AssumptionInspector.MethodName)
                        ? RecordFlags.HasAssumeMember
                        : RecordFlags.None)
                | (HidesEntry(context) ? RecordFlags.HidesRunAsync : RecordFlags.None)
                | (
                    HasResultConversion(type, resultType, symbols, context.SemanticModel.Compilation)
                        ? RecordFlags.HasResultConversion
                        : RecordFlags.None)
                | basePlan
                | (
                    isClosedLeaf
                    && contract.Requires.Count == 0
                    && contract.Ensures.Count == 0
                    && !contract.HasOpenConditions
                    && inputs.All(static input =>
                        input.Requires.Count == 0 && input.Ensures.Count == 0 && input.AnswerProofs.Count == 0
                    )
                    && executionParameters.Count == 0
                        ? RecordFlags.CanReplace
                        : RecordFlags.None)
                | (
                    method.IsAsync && execution.Return == ExecutionReturn.Result && !IsRuntimeAsync(body.SyntaxTree)
                        ? RecordFlags.AsyncResultExecute
                        : RecordFlags.None)
        };
        if (plan is null)
        {
            MessageContractValidator.Validate(shape, contract, site, diagnostics);
            ValueErrorCollision.Validate(
                contract,
                valueWithoutNullable,
                LocationInfo.At(body.ReturnType.GetLocation()),
                diagnostics);
        }
        return new DeclarationInfo(shape, contract, plan);
    }

    private static bool HasResultConversion(
        INamedTypeSymbol step,
        ITypeSymbol value,
        KnownTypeSymbols symbols,
        Compilation compilation)
    {
        return HasOperator(WellKnownMemberNames.ImplicitConversionName)
            || HasOperator(WellKnownMemberNames.ExplicitConversionName)
            || HasOperator(WellKnownMemberNames.CheckedExplicitConversionName);

        bool HasOperator(string name)
        {
            foreach (var member in step.GetMembers(name))
            {
                if (member is IMethodSymbol { MethodKind: MethodKind.Conversion, Parameters.Length: 1 } method
                    && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, step)
                    && method.ReturnType is INamedTypeSymbol { TypeArguments.Length: 1 } result
                    && result.IsDefinition(symbols.Result)
                    && compilation.ClassifyConversion(result.TypeArguments[0], value).IsIdentity)
                {
                    return true;
                }
            }
            return false;
        }
    }

    // Under runtime async, an async caller awaits an async RunAsync without a Task, so a RunAsync that awaits Execute
    // is cheaper for that caller than one that hands out Execute's task.
    private static bool IsRuntimeAsync(SyntaxTree tree)
        => tree.Options.Features.TryGetValue("runtime-async", out var value) && value == "on";

    private static string ReadTypeParameterConstraints(ITypeParameterSymbol parameter, InspectionContext context)
    {
        var constraints = new List<string>();
        if (parameter.HasUnmanagedTypeConstraint)
        {
            constraints.Add("unmanaged");
        }
        else if (parameter.HasValueTypeConstraint)
        {
            constraints.Add("struct");
        }
        else if (parameter.HasReferenceTypeConstraint)
        {
            constraints.Add(
                parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated
                    ? "class"
                    : "class?");
        }
        else if (parameter.HasNotNullConstraint)
        {
            constraints.Add("notnull");
        }

        for (var i = 0; i < parameter.ConstraintTypes.Length; i++)
        {
            var type = parameter.ConstraintTypes[i];
            var annotation = parameter.ConstraintNullableAnnotations[i];
            if (annotation == NullableAnnotation.None
                && !parameter.HasValueTypeConstraint
                && type.TypeKind is TypeKind.Class or TypeKind.Interface)
            {
                annotation = NullableAnnotation.Annotated;
            }

            var site = parameter.DeclaringSyntaxReferences.First().GetSyntax(context.CancellationToken);
            constraints.Add(context.WriteType(
                type.WithNullableAnnotation(annotation),
                site,
                insideDeclaringType: parameter.TypeParameterKind == TypeParameterKind.Method) ?? "");
        }
        if (parameter.HasConstructorConstraint && !parameter.HasValueTypeConstraint)
        {
            constraints.Add("new()");
        }
        if (parameter.AllowsRefLikeType)
        {
            constraints.Add("allows ref struct");
        }

        return constraints.Count == 0
            ? ""
            : $" where {CSharpIdentifier.Escape(parameter.Name)} : {string.Join(", ", constraints)}";
    }

    private static EquatableArray<string> ReadScopeRequirements(InspectionContext context)
    {
        List<string>? names = null;
        foreach (var (owner, attribute) in StepScopeRequirements.Read(context.Type, context.Symbols))
        {
            var diagnosticCount = context.Diagnostics.Count;
            // A provided resource can meet the requirement, so both use the runtime type name.
            if (context.WriteCondition(attribute, context.Syntax, runtime: true) is { } name)
            {
                (names ??= []).Add(name);
            }
            else if (!SymbolEqualityComparer.Default.Equals(owner, context.Type)
                && context.Diagnostics.Count > diagnosticCount)
            {
                context.Diagnostics[diagnosticCount] = context.Diagnostics[diagnosticCount] with
                {
                    SharedDeclarationSite = true
                };
            }
        }

        return names is null ? default : new(names);
    }

    private static EquatableArray<string> ReadDependencies(
        InspectionContext context,
        ExecutionMethod execution,
        ParameterSource source)
    {
        var (method, _, _, _, executionParameters) = execution;
        if (executionParameters.Count == 0)
        {
            return default;
        }
        return new(
            method
                .Parameters.Where((_, i) => executionParameters[i].Kind == source)
                .Select(parameter =>
                    context.WriteType(GetDependencyType(parameter.Type, source), execution.Syntax, runtime: true)!
                )
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal));
    }

    private static bool HidesEntry(InspectionContext context)
    {
        var type = context.Type;
        var symbols = context.Symbols;
        for (var parent = type.BaseType; parent is { IsRecord: true }; parent = parent.BaseType)
        {
            if (parent
                    .GetMembers(EntryName)
                    .OfType<IMethodSymbol>()
                    .Any(method =>
                        method.Parameters.Length == 1
                        && method.Parameters[0].Type.IsDefinition(symbols.StepContext)
                        && context.SemanticModel.Compilation.IsSymbolAccessibleWithin(method, type)
                    ))
            {
                return true;
            }

            if (parent.Name != EntryName
                && !parent.DeclaringSyntaxReferences.IsEmpty
                && parent.GetAttributes().Any(attribute => symbols.IsStep(attribute.AttributeClass)))
            {
                return true;
            }
        }

        return false;
    }

    // The generated Replace gives way to an authored one, and to code of the step that means another Replace by the
    // bare name, such as the factory of a step called Replace. That code can be in any part of the step. A generated
    // base step can hide its Replace. The same holds for Assume.
    private static bool UsesName(InspectionContext context, string name)
    {
        var type = context.Type;
        return HasName(type, name)
            || HasInheritedMember()
            || type.DeclaringSyntaxReferences.Any(part => MentionsName(part.GetSyntax(context.CancellationToken)));

        bool HasInheritedMember()
        {
            for (var parent = type.BaseType; parent is { SpecialType: SpecialType.None }; parent = parent.BaseType)
            {
                if (!parent.HasAttribute(context.Symbols.StepContractAttribute)
                    && parent
                        .GetMembers(name)
                        .Any(member => context.SemanticModel.Compilation.IsSymbolAccessibleWithin(member, type)))
                {
                    return true;
                }
            }

            return false;
        }

        bool MentionsName(SyntaxNode node)
            => node.DescendantNodes()
                .OfType<SimpleNameSyntax>()
                .Any(syntax =>
                    syntax.Identifier.ValueText == name
                    && syntax.Parent switch
                    {
                        MemberAccessExpressionSyntax access => access.Expression == syntax,
                        QualifiedNameSyntax qualified => qualified.Left == syntax,
                        MemberBindingExpressionSyntax or NameColonSyntax => false,
                        _ => true
                    }
                );
    }

    private static bool HasName(INamedTypeSymbol type, string name)
        => type.Name == name || !type.GetMembers(name).IsEmpty || HasTypeParameter(type, name);

    private static bool HasTypeParameter(INamedTypeSymbol type, string name)
        => type.TypeParameters.Any(parameter => parameter.Name == name);

    private static bool ConflictsWith(InspectionContext context, string name)
        => HasName(context.Type, name) && ReportReservedName(context, name);

    // A method takes the name of a generated entry only with its signature; another overload stands next to it.
    // A step type with that name gets an explicit entry, so only what it declares can take it.
    private static bool ConflictsWithEntry(InspectionContext context)
        => (
            HasTypeParameter(context.Type, EntryName)
            || context
                .Type.GetMembers(EntryName)
                .Any(member => member is not IMethodSymbol method || HasEntrySignature(method, context.Symbols)))
        && ReportReservedName(context, EntryName);

    private static bool HasEntrySignature(IMethodSymbol method, KnownTypeSymbols symbols)
        => method is { Arity: 0, Parameters.Length: 1 }
        && method.Parameters[0] is { RefKind: RefKind.None } parameter
        && parameter.Type.IsDefinition(symbols.StepContext);

    private static bool ReportReservedName(InspectionContext context, string name)
    {
        context.Diagnostics.Add(ReservedStepMember(context, context.Site, name));
        return true;
    }

    private static bool CallsShadowedError(
        InspectionContext context,
        ExecutionMethodKind kind,
        MethodDeclarationSyntax body)
        => kind == ExecutionMethodKind.Composition
        && body.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Error" } name
                && context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol
                    is IPropertySymbol
                        or IFieldSymbol
                        or IParameterSymbol
            );

    private static bool ConflictsWithParameter(InspectionContext context, IMethodSymbol method, string name)
    {
        if (method.Parameters.FirstOrDefault(parameter => parameter.Name == name) is not { } parameter)
        {
            return false;
        }
        var source = parameter.Locations.FirstOrDefault(static location => location.IsInSource);
        context.Diagnostics.Add(
            ReservedStepMember(context, source is null ? context.Site : LocationInfo.At(source), name));
        return true;
    }

    private static DiagnosticInfo ReservedStepMember(InspectionContext context, LocationInfo location, string name)
        => FoamDiagnosticBuilder
            .Create(Errors.ReservedStepMember, location)
            .Step(context.Type.TypeName())
            .What(string.Format(DeclarationInspector_ReservedStepMember_What, context.Type.Name, name))
            .Found(string.Format(DeclarationInspector_ReservedStepMember_Found, name))
            .Guide(string.Format(DeclarationInspector_ReservedStepMember_Guide, name))
            .Build();

    private static bool IsGeneratedPlan(ISymbol member, INamedTypeSymbol owner, KnownTypeSymbols symbols)
        => member
            is IPropertySymbol
        {
            IsStatic: true,
            DeclaredAccessibility: Accessibility.Public,
            SetMethod: null,
            Type: INamedTypeSymbol plan
        }
        && plan.IsDefinition(symbols.Plan)
        && SymbolEqualityComparer.Default.Equals(plan.TypeArguments[0], owner)
        && owner.HasAttribute(symbols.StepContractAttribute);

    private static ITypeSymbol GetDependencyType(ITypeSymbol type, ParameterSource source)
        => source is ParameterSource.Scoped or ParameterSource.OptionalScope
        && type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;
}
