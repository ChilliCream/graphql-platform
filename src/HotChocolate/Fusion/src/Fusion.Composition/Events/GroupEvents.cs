using System.Collections.Immutable;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Info;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Events;

internal sealed record EnumTypeGroupEvent(
    string TypeName,
    ImmutableArray<EnumTypeInfo> TypeGroup) : IEvent;

internal sealed record FieldArgumentGroupEvent(
    string ArgumentName,
    ImmutableArray<FieldArgumentInfo> ArgumentGroup,
    string FieldName,
    string TypeName) : IEvent;

internal sealed record InputFieldGroupEvent(
    string FieldName,
    ImmutableArray<InputFieldInfo> FieldGroup,
    string TypeName) : IEvent;

internal sealed record InputTypeGroupEvent(
    string InputTypeName,
    ImmutableArray<InputTypeInfo> InputTypeGroup) : IEvent;

internal sealed record ObjectFieldGroupEvent(
    string FieldName,
    ImmutableArray<ObjectFieldInfo> FieldGroup,
    string TypeName) : IEvent;

internal sealed record OutputFieldGroupEvent(
    string FieldName,
    ImmutableArray<OutputFieldInfo> FieldGroup,
    string TypeName) : IEvent;

internal sealed record ScalarTypeGroupEvent(
    string TypeName,
    ImmutableArray<ScalarTypeInfo> TypeGroup) : IEvent;

internal sealed record SchemaGroupEvent(
    ImmutableArray<MutableSchemaDefinition> Schemas) : IEvent;

internal sealed record TypeGroupEvent(
    string TypeName,
    ImmutableArray<TypeInfo> TypeGroup) : IEvent;
