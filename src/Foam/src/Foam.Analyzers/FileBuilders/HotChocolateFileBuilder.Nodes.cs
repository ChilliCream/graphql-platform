using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

internal sealed partial class HotChocolateFileBuilder
{
    private void WriteConfigureNodeMethod(HotChocolateResolverInfo node)
    {
        Writer.Line($"static partial void {node.ConfigureMethod}({Field} field)");
        Writer.IncreaseIndent();
        Writer.Line($"=> global::Foam.Generated.StepField.ConfigureNode<{node.Value}>(");
        Writer.IncreaseIndent();
        WriteDescribeFunction(node.Errors);
        Writer.Line("field);");
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
    }

    private void WriteNodeMethods()
    {
        Writer.Line("// The node resolver of an object type is no field. It has no type, and Hot Chocolate never runs");
        Writer.Line("// its OnBeforeCompletion tasks. The resolver is already compiled here.");
        Writer.Line("internal static void ConfigureNode<T>(");
        Writer.IncreaseIndent();
        Writer.Line($"{Describer} describe,");
        Writer.Line($"{Field} field)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var configuration = field.Configuration;");
        Writer.Open("if (configuration.Resolver is { } resolver)");
        Writer.Line("configuration.Resolvers = new(context => ExecuteNodeAsync<T>(resolver, describe, context));");
        Writer.Close();
        Writer.Close();
        Writer.Line();

        Writer.Line("// The field 'nodes' adds the index of the node only to the path of an error that is the result.");
        WriteExecuteMethod("ExecuteNodeAsync", returnsError: true);
    }
}
