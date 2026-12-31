using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Events;

internal sealed record ComplexTypeEvent(
    MutableComplexTypeDefinition ComplexType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record DirectiveArgumentEvent(
    MutableInputFieldDefinition Argument,
    MutableDirectiveDefinition Directive,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record EnumTypeEvent(
    MutableEnumTypeDefinition EnumType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record FieldArgumentEvent(
    MutableInputFieldDefinition Argument,
    MutableOutputFieldDefinition Field,
    ITypeDefinition Type,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record InputFieldEvent(
    MutableInputFieldDefinition InputField,
    MutableInputObjectTypeDefinition InputType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record InputTypeEvent(
    MutableInputObjectTypeDefinition InputType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record InterfaceTypeEvent(
    MutableInterfaceTypeDefinition InterfaceType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record ObjectTypeEvent(
    MutableObjectTypeDefinition ObjectType,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record OutputFieldEvent(
    MutableOutputFieldDefinition Field,
    ITypeDefinition Type,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record SchemaEvent(MutableSchemaDefinition Schema) : IEvent;

internal sealed record TypeEvent(
    ITypeDefinition Type,
    MutableSchemaDefinition Schema) : IEvent;

internal sealed record UnionTypeEvent(
    MutableUnionTypeDefinition UnionType,
    MutableSchemaDefinition Schema) : IEvent;
