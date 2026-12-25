using System.Collections.Immutable;
using HotChocolate.Types.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace HotChocolate.Types.Analyzers.Models;

public sealed class Resolver
{
    private readonly IMemberDescription? _description;

    public Resolver(
        string typeName,
        ISymbol member,
        IMemberDescription? description,
        string? deprecationReason,
        ResolverResultKind resultKind,
        ImmutableArray<ResolverParameter> parameters,
        ImmutableArray<MemberBinding> bindings,
        SchemaTypeReference schemaTypeRef,
        ResolverKind kind = ResolverKind.Default,
        FieldFlags flags = FieldFlags.None,
        string? subscribeWith = null)
    {
        TypeName = typeName;
        Member = member;
        _description = description;
        DeprecationReason = deprecationReason;
        FieldName = member.GetName();
        SchemaTypeRef = schemaTypeRef;
        ResultKind = resultKind;
        Parameters = parameters;
        Bindings = bindings;
        Kind = kind;
        Flags = flags;
        SubscribeWith = subscribeWith;

        if (description is MethodDescription m && parameters.Length == m.ParameterDescriptions.Length)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Description is null)
                {
                    var (paramDesc, paramIsFromAttr) = m.ParameterDescriptions[i];
                    parameters[i].Description = paramDesc;
                    parameters[i].IsDescriptionFromAttribute = paramIsFromAttr;
                }
            }
        }

        var attributes = member.GetAttributes();
        Shareable = attributes.GetShareableScope();
        Inaccessible = attributes.GetInaccessibleScope();
        IsNodeResolver = attributes.IsNodeResolver();
        DescriptorAttributes = attributes.GetUserAttributes();
        ReturnsStep = kind is not ResolverKind.BatchResolver
            && member is IMethodSymbol method
            && method.ReturnsStep();
    }

    public string FieldName { get; }

    public string TypeName { get; }

    public string? Description => _description?.Description;

    public bool IsDescriptionFromAttribute => _description?.IsDescriptionFromAttribute ?? false;

    public string? DeprecationReason { get; }

    public ISymbol Member { get; }

    public ITypeSymbol ReturnType
        => Member.GetReturnType()
            ?? throw new InvalidOperationException("Resolver has no return type.");

    public SchemaTypeReference SchemaTypeRef { get; }

    public bool IsStatic => Member.IsStatic;

    public bool IsPure
        => Kind is not (ResolverKind.NodeResolver or ResolverKind.BatchResolver)
            && ResultKind is ResolverResultKind.Pure
            && Parameters.All(t => t.IsPure);

    public ResolverKind Kind { get; }

    public FieldFlags Flags { get; }

    public ResolverResultKind ResultKind { get; }

    public ImmutableArray<ResolverParameter> Parameters { get; }

    public bool RequiresParameterBindings => Parameters.Any(t => t.RequiresBinding);

    public ImmutableArray<MemberBinding> Bindings { get; }

    public bool IsNodeResolver { get; }

    /// <summary>
    /// Specifies if this resolver is a method that returns a step. Batch resolvers never return a step.
    /// </summary>
    public bool ReturnsStep { get; }

    public DirectiveScope Shareable { get; }

    public DirectiveScope Inaccessible { get; }

    public ImmutableArray<AttributeData> DescriptorAttributes { get; }

    /// <summary>
    /// The name of the sibling method that produces the subscription event stream
    /// when this resolver is annotated with <c>[Subscribe(With = nameof(...))]</c>.
    /// </summary>
    public string? SubscribeWith { get; }

    public Resolver WithSchemaTypeName(SchemaTypeReference schemaTypeRef)
        => new Resolver(
            TypeName,
            Member,
            _description,
            DeprecationReason,
            ResultKind,
            Parameters,
            Bindings,
            schemaTypeRef,
            Kind,
            Flags,
            SubscribeWith);
}
