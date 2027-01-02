using System.Text;
using HotChocolate.Types.Analyzers.Helpers;
using HotChocolate.Types.Analyzers.Models;

namespace HotChocolate.Types.Analyzers.FileBuilders;

public sealed class OperationFieldFileBuilder : IDisposable
{
    private StringBuilder _sb;
    private CodeWriter _writer;
    private bool _first = true;
    private bool _disposed;

    public OperationFieldFileBuilder()
    {
        _sb = PooledObjects.GetStringBuilder();
        _writer = new CodeWriter(_sb);
    }

    public void WriteHeader()
    {
        _writer.WriteFileHeader();
        _writer.WriteLine();
    }

    public void WriteBeginNamespace(string ns)
    {
        _writer.WriteIndentedLine("namespace {0}", ns);
        _writer.WriteIndentedLine("{");
        _writer.IncreaseIndent();
    }

    public void WriteEndNamespace()
    {
        _writer.DecreaseIndent();
        _writer.WriteIndentedLine("}");
        _writer.WriteLine();
    }

    public void WriteBeginClass(string typeName, bool isPartial)
    {
        if (!_first)
        {
            _writer.WriteLine();
        }
        _first = false;

        _writer.WriteIndentedLine(
            "{0} class {1}",
            isPartial ? "public sealed partial" : "public sealed",
            typeName);

        using (_writer.IncreaseIndent())
        {
            _writer.WriteIndentedLine(": global::HotChocolate.Types.ObjectTypeExtension");
        }
        _writer.WriteIndentedLine("{");
        _writer.IncreaseIndent();
    }

    public void WriteEndClass()
    {
        _writer.DecreaseIndent();
        _writer.WriteIndentedLine("}");
    }

    public void WriteConfigureMethod(OperationType type, IEnumerable<OperationInfo> operations)
    {
        _writer.WriteIndentedLine("protected override void Configure(");
        using (_writer.IncreaseIndent())
        {
            _writer.WriteIndentedLine("global::HotChocolate.Types.IObjectTypeDescriptor descriptor)");
        }
        _writer.WriteIndentedLine("{");
        _writer.IncreaseIndent();

        _writer.WriteIndentedLine("var bindingFlags = System.Reflection.BindingFlags.Public |");

        using (_writer.IncreaseIndent())
        {
            _writer.WriteIndentedLine("System.Reflection.BindingFlags.NonPublic |");
            _writer.WriteIndentedLine("System.Reflection.BindingFlags.Static;");
        }

        _writer.WriteIndentedLine("descriptor.Name({0});", GetOperationConstant(type));

        var typeIndex = 0;
        var operationIndex = 0;
        var configuredFields = new List<string>();
        foreach (var group in operations.GroupBy(t => t.TypeName))
        {
            _writer.WriteLine();

            var typeName = $"type{++typeIndex}";
            _writer.WriteIndentedLine("var {0} = typeof({1});", typeName, group.Key);

            foreach (var operation in group)
            {
                var memberName = $"member{++operationIndex}";
                var fieldName = $"field{operationIndex}";
                var methodName = $"method{operationIndex}";
                var parametersName = $"parameters{operationIndex}";

                _writer.WriteIndentedLine(
                    "var {0} = {1}.GetMember(\"{2}\", bindingFlags)[0];",
                    memberName,
                    typeName,
                    operation.MethodName);

                _writer.WriteIndentedLine(
                    "var {0} = descriptor.Field({1});",
                    fieldName,
                    memberName);

                _writer.WriteIndentedLine(
                    "if ({0}.IsDefined(typeof(global::HotChocolate.Types.Relay.NodeResolverAttribute), true)",
                    memberName);
                using (_writer.IncreaseIndent())
                {
                    _writer.WriteIndentedLine(
                        "&& {0} is global::System.Reflection.MethodInfo {1})",
                        memberName,
                        methodName);
                }

                _writer.WriteIndentedLine("{");
                using (_writer.IncreaseIndent())
                {
                    _writer.WriteIndentedLine(
                        "var {0} = {1}.GetParameters();",
                        parametersName,
                        methodName);
                    _writer.WriteIndentedLine(
                        "if ({0}.Length > 0)",
                        parametersName);
                    _writer.WriteIndentedLine("{");
                    using (_writer.IncreaseIndent())
                    {
                        _writer.WriteIndentedLine(
                            "{0}.Argument({1}[0].Name!, static argument =>",
                            fieldName,
                            parametersName);
                        using (_writer.IncreaseIndent())
                        {
                            _writer.WriteIndentedLine(
                                "global::HotChocolate.Types.RelayIdFieldExtensions.ID(argument));");
                        }
                    }

                    _writer.WriteIndentedLine("}");
                }

                _writer.WriteIndentedLine("}");

                if (operation.ReturnsStep)
                {
                    var configureFieldName = GetConfigureFieldName(operation);

                    // overloads share one field and therefore one method.
                    if (!configuredFields.Contains(configureFieldName))
                    {
                        configuredFields.Add(configureFieldName);

                        // the attributes and arguments of the member are added when the descriptor creates
                        // the configuration, which happens after the generated Configure method returned.
                        _writer.WriteIndentedLine(
                            "{0}.Extend().OnBeforeCreate(_ => ConfigureField_{1}({0}.Extend()));",
                            fieldName,
                            configureFieldName);
                    }
                }
            }
        }

        _writer.DecreaseIndent();
        _writer.WriteIndentedLine("}");

        foreach (var name in configuredFields)
        {
            _writer.WriteLine();
            _writer.WriteConfigureFieldDeclaration(name);
        }
    }

    // the methods of all types share one generated class, so the name contains the full name of the member.
    // Each dot becomes an underscore, and to keep the names unique underscores are doubled and an identifier
    // that begins with an underscore gets a leading zero: 'O.A_B' is 'O_A__B', 'O_.B' is 'O___B' and
    // 'O._B' is 'O_0__B'. The '@' of escaped keywords is only valid at the start of an identifier.
    private static string GetConfigureFieldName(OperationInfo operation)
        => $".{operation.TypeName}.{operation.MethodName}"
            .Replace("@", "")
            .Replace("._", ".0_")
            .Replace("_", "__")
            .Replace('.', '_')
            .Substring(1);

    private static string GetOperationConstant(OperationType type)
        => type switch
        {
            OperationType.Query => "global::HotChocolate.Types.OperationTypeNames.Query",
            OperationType.Mutation => "global::HotChocolate.Types.OperationTypeNames.Mutation",
            OperationType.Subscription => "global::HotChocolate.Types.OperationTypeNames.Subscription",
            _ => throw new InvalidOperationException()
        };

    public override string ToString()
        => _sb.ToString();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        PooledObjects.Return(_sb);
        _sb = null!;
        _writer = null!;
        _disposed = true;
    }
}
