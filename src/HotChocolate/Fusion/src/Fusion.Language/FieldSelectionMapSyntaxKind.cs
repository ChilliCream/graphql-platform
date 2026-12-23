namespace HotChocolate.Fusion.Language;

public enum FieldSelectionMapSyntaxKind
{
    Name,
    Path,
    PathSegment,
    ObjectFieldSelection,
    ObjectValueSelection,
    ListValueSelection,
    PathObjectValueSelection,
    PathListValueSelection,
    ChoiceValueSelection,
    Argument,
    ObjectField,
    IntValue,
    FloatValue,
    StringValue,
    BooleanValue,
    NullValue,
    EnumValue,
    ListValue,
    ObjectValue,
    FunctionCall,
    FunctionCallPath,
    FunctionCallObjectValueSelection,
    FunctionCallListValueSelection,
    LiteralValueSelection,
    Lambda,
    FunctionArgumentList,
    FunctionArgumentObject,
    FunctionArgumentObjectField,
    CoalesceValueSelection
}
