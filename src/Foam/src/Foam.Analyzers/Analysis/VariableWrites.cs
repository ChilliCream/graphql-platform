using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Decides which uses of a variable write it, for the check of copied expressions and for the facts of a value.
/// </summary>
internal sealed class VariableWrites(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    private HashSet<string>? _refExtensions;
    private List<(IdentifierNameSyntax Name, List<VariableUse> Uses)>? _variables;

    /// <summary>
    /// The names in the method that a surrounding expression assigns or runs a member on.
    /// </summary>
    public IReadOnlyList<(IdentifierNameSyntax Name, List<VariableUse> Uses)> Variables
        => _variables ??= ReadVariables();

    /// <summary>
    /// Whether the use writes a variable of the type.
    /// </summary>
    /// <param name="use">The use of the variable.</param>
    /// <param name="type">The type of the variable.</param>
    /// <param name="bind">
    /// Binds the use with the types of the plan where the authored code does not bind.
    /// </param>
    public bool IsWrite(VariableUse use, ITypeSymbol type, Func<ExpressionSyntax, ISymbol?>? bind = null)
    {
        if (use.Path.Length == 0)
        {
            return true;
        }
        if (type is not ({ IsValueType: true } or ITypeParameterSymbol { IsReferenceType: false }))
        {
            return false;
        }

        var receivers = WritingMembers.FindReceivers(type, use.Path);
        return use.IsAssignment ? receivers.Count > 0 : receivers.Any(receiver => CanWrite(use, receiver, bind));
    }

    private bool CanWrite(VariableUse use, ITypeSymbol receiver, Func<ExpressionSyntax, ISymbol?>? bind)
    {
        var canWrite = WritingMembers.Declares(receiver, use.Member);
        if (!canWrite && (!NamesRefExtension(use) || HidesExtension(receiver, use)))
        {
            return false;
        }

        // Another overload or an extension can have the name of the member that writes.
        return use.Node switch
        {
            InvocationExpressionSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax => Find(
                (ExpressionSyntax)use.Node,
                bind) switch
            {
                null => true,
                IMethodSymbol called => WritingMembers.CanWriteReceiver(called),
                IPropertySymbol { GetMethod: { } getter } => WritingMembers.CanWriteReceiver(getter),
                _ => canWrite
            },
            QueryClauseSyntax clause => model.GetQueryClauseInfo(clause, cancellationToken).CastInfo.Symbol
                is IMethodSymbol called
                ? WritingMembers.CanWriteReceiver(called)
                : CanRun("Cast", parameters: 0, arity: 1),
            EqualsValueClauseSyntax => CanRun("GetPinnableReference", parameters: 0),
            // A pattern reads the value of a nullable through a copy.
            _ when receiver.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T => false,
            BracketedArgumentListSyntax { Parent: { } access } => model.GetOperation(access, cancellationToken) switch
            {
                IImplicitIndexerReferenceOperation { LengthSymbol: IPropertySymbol { GetMethod: { } length } } =>
                    WritingMembers.CanWriteReceiver(length),
                null or IInvalidOperation => WritingMembers.InlineArrayElement(receiver) is null,
                _ => false
            },
            // A property pattern names the member without its receiver.
            IdentifierNameSyntax property when !canWrite => Find(property) is null or IPropertySymbol,
            PositionalPatternClauseSyntax { Parent: { } pattern } positional => CanDeconstruct(
                pattern,
                positional.Subpatterns.Count),
            ParenthesizedVariableDesignationSyntax positional => CanDeconstruct(positional, positional.Variables.Count),
            _ => canWrite
        };

        // C# takes the elements of a tuple without a method.
        bool CanDeconstruct(SyntaxNode pattern, int count)
            => !receiver.IsTupleType
            && (
                model.GetOperation(pattern, cancellationToken)
                    is IRecursivePatternOperation { DeconstructSymbol: { } called }
                    ? called is IMethodSymbol method && WritingMembers.CanWriteReceiver(method)
                    : CanRun("Deconstruct", count));

        // A method of the struct that takes the arguments wins over an extension. C# passes over one whose constraints
        // the type argument does not meet, and over a Deconstruct that has other parameters than out.
        bool CanRun(string name, int parameters, int arity = 0)
        {
            var methods = receiver
                .GetMembers(name)
                .OfType<IMethodSymbol>()
                .Where(method =>
                    !method.IsStatic
                    && method.Parameters.Length >= parameters
                    && method.Parameters.Skip(parameters).All(static item => item.IsOptional || item.IsParams)
                    && method.Arity == arity
                    && model.IsAccessible(use.Node.SpanStart, method)
                )
                .ToList();
            return methods.Any(WritingMembers.CanWriteReceiver)
                || NamesRefExtension(use) && !methods.Any(method => TakesCall(method, parameters));
        }

        static bool TakesCall(IMethodSymbol method, int parameters)
            => method.Parameters.Take(parameters).All(static item => item.RefKind == RefKind.Out)
            && method.TypeParameters.All(static type =>
                type
                    is
                {
                    HasReferenceTypeConstraint: false,
                    HasValueTypeConstraint: false,
                    HasConstructorConstraint: false,
                    ConstraintTypes.IsEmpty: true
                }
            );

        ISymbol? Find(ExpressionSyntax access, Func<ExpressionSyntax, ISymbol?>? bind = null)
            => model.GetSymbolInfo(access, cancellationToken).Symbol ?? bind?.Invoke(access);
    }

    /// <summary>
    /// The write that a use makes when the type of the variable is known only after linking.
    /// </summary>
    public ValueWrite Defer(ValueReference value, VariableUse use)
        => new(value, use.Path) { WritesAnyValueType = use.IsAssignment || NamesRefExtension(use) };

    private bool NamesRefExtension(VariableUse use)
        => (_refExtensions ??= RefExtensionNames.InScope(model, method, cancellationToken)).Contains(use.Member);

    // An ordinary field or property wins over an extension, and so does the element of an inline array. An ordinary
    // method or indexer wins only when it accepts the arguments.
    private bool HidesExtension(ITypeSymbol type, VariableUse use)
        => use.Member == VariableUse.Indexer
            ? WritingMembers.InlineArrayElement(type) is not null
                && use.Node is ElementAccessExpressionSyntax { ArgumentList.Arguments: { Count: 1 } arguments }
                && model.GetTypeInfo(arguments[0].Expression, cancellationToken).Type
                    is { TypeKind: not TypeKind.Error } index
                && (
                    model
                        .ClassifyConversion(
                            arguments[0].Expression,
                            model.Compilation.GetSpecialType(SpecialType.System_Int32))
                        .IsImplicit
                    || index.IsSystemType("Index")
                    || index.IsSystemType("Range"))
        : use.Node is BracketedArgumentListSyntax ? DeclaresLength(type, use.Node)
        : DeclaresValue(type, use.Member, use.Node);

    // C# takes the length from an int property that the code can read, and passes over any other member of the name,
    // also over a property that returns a ref.
    private bool DeclaresLength(ITypeSymbol type, SyntaxNode use)
        => type.GetMembers()
            .Any(symbol =>
                symbol
                    is IPropertySymbol
                {
                    Name: "Length" or "Count",
                    IsStatic: false,
                    RefKind: RefKind.None,
                    Type.SpecialType: SpecialType.System_Int32,
                    GetMethod: { } getter
                }
                && model.IsAccessible(use.SpanStart, getter)
            );

    // C# passes over a member that the code cannot access.
    private bool DeclaresValue(ITypeSymbol type, string name, SyntaxNode use)
        => type.GetMembers(name)
            .Any(symbol => symbol is IFieldSymbol or IPropertySymbol && model.IsAccessible(use.SpanStart, symbol));

    private List<(IdentifierNameSyntax Name, List<VariableUse> Uses)> ReadVariables()
    {
        var variables = new List<(IdentifierNameSyntax Name, List<VariableUse> Uses)>();
        foreach (var name in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (VariableReferences.IsVariableName(name) && VariableUse.Read(name, model, cancellationToken) is { } uses)
            {
                variables.Add((name, uses));
            }
        }
        return variables;
    }
}
