namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a node that can be passed as an argument of a function call: a constant value, a
/// value selection, or a <see cref="LambdaNode"/>.
/// </summary>
public interface IFunctionArgumentNode : IFieldSelectionMapSyntaxNode;
