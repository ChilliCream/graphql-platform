using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the partial methods that give the fields of step resolvers their type and run the step.
/// </summary>
internal sealed partial class HotChocolateFileBuilder(EquatableArray<HotChocolateResolverInfo> fields) : FileBuilderBase
{
    private const string Field =
        "global::HotChocolate.Types.IDescriptorExtension<"
        + "global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration>";

    private const string Describer = "global::System.Func<global::Foam.Failure, (string Code, string Message)?>";

    /// <summary>
    /// The message of a failure whose type says nothing that the client may read.
    /// </summary>
    public const string FixedFailureMessage = "The step failed.";

    private HotChocolateMutationWriter Mutations => field ??= new(Writer, fields);

    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable", "CS1591");
        // The type of a value can be experimental. The user allows that where the resolver is and cannot do it here.
        Writer.Line("#pragma warning disable");
        WriteExternAliases();

        foreach (var type in fields.GroupBy(static field => (field.Namespace, field.Class)))
        {
            Writer.Line();
            if (type.Key.Namespace.Length > 0)
            {
                BeginNamespace(type.Key.Namespace);
            }
            BeginType("partial class " + CSharpIdentifier.Escape(type.Key.Class));
            foreach (var field in type)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteConfigureMethod(field);
            }
            EndType();
            if (type.Key.Namespace.Length > 0)
            {
                EndNamespace();
            }
        }

        WriteStepField();
    }

    private void WriteExternAliases()
    {
        var aliases = fields
            .SelectMany(static field =>
                field.Errors.Select(static error => error.Name).Concat([field.StepType, field.Value!])
            )
            .Select(static type => SyntaxFactory.ParseTypeName(type))
            .SelectMany(static type => type.DescendantNodesAndSelf().OfType<AliasQualifiedNameSyntax>())
            .Select(static name => name.Alias.Identifier)
            .Where(static alias => !alias.IsKind(SyntaxKind.GlobalKeyword))
            .Select(static alias => alias.Text);
        foreach (var alias in new SortedSet<string>(aliases, StringComparer.Ordinal))
        {
            Writer.Line($"extern alias {alias};");
        }
    }

    private void WriteConfigureMethod(HotChocolateResolverInfo field)
    {
        if (field is { Kind: HotChocolateResolverKind.ObjectType, IsNodeResolver: true })
        {
            WriteConfigureNodeMethod(field);
            return;
        }

        Writer.Line($"static partial void {field.ConfigureMethod}({Field} field)");
        Writer.IncreaseIndent();
        Writer.Line($"=> global::Foam.Generated.StepField.Configure<{field.StepType}, {field.Value}>(");
        Writer.IncreaseIndent();
        WriteDescribeFunction(field.Errors);
        var isMutation = HotChocolateMutationWriter.IsMutation(field);
        var end = field.NeedsNullability ? $", nullable: [{GetNullability(field.Value!)}]" : "";
        end += isMutation ? ","
            : field.IsNodeResolver ? ", isNodeResolver: true);"
            : ");";
        if (!field.HasPostProcessor && FindItemOfQuery(field.Value!) is { } item)
        {
            Writer.Line($"field, static {field.Value} () => throw null!,");
            Writer.Line($"global::HotChocolate.Execution.ListPostProcessor<{item}>.Default{end}");
        }
        else
        {
            Writer.Line($"field, static {field.Value} () => throw null!{end}");
        }
        if (isMutation)
        {
            WriteMutationArgument(field);
        }
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
    }

    private void WriteMutationArgument(HotChocolateResolverInfo field)
    {
        var payloadErrors = HotChocolateMutationWriter.FindPayloadErrors(field);
        if (payloadErrors.Length == 0)
        {
            Writer.Line("mutation: new(static _ => null, static (_, _) => { }));");
            return;
        }

        Writer.Line("mutation: new(");
        Writer.IncreaseIndent();
        WriteFailureFunction(
            field.Errors,
            error => payloadErrors.Contains(error) ? $"typeof({error.Name})" : "null");
        Mutations.WriteAddErrors(payloadErrors.Select(static error => (error, GetMessage(error, "error"))));
        Writer.DecreaseIndent();
    }

    // Gives the code and the message of a declared error.
    private void WriteDescribeFunction(EquatableArray<ErrorTypeInfo> errors)
        => WriteFailureFunction(
            errors,
            static error => $"({Literal(error.ShortName)}, {GetMessage(error, "failure.Value")})");

    // Finds the declared error of a failure. Gives null for an error that the step does not declare.
    private void WriteFailureFunction(EquatableArray<ErrorTypeInfo> errors, Func<ErrorTypeInfo, string> getResult)
    {
        if (errors.Count == 0)
        {
            Writer.Line("static _ => null,");
            return;
        }

        Writer.Line("static failure =>");
        Writer.IncreaseIndent();
        foreach (var error in errors)
        {
            Writer.Line($"failure.Type == typeof({error.Name}) ? {getResult(error)} :");
        }
        // The step can also return a derived error. A derived type has all bases of its base type and one more.
        foreach (var error in errors
            .Where(static error => error.IsRuntimeTagBound)
            .OrderByDescending(static error => error.Bases.Count))
        {
            Writer.Line($"typeof({error.Name}).IsAssignableFrom(failure.Type) ? {getResult(error)} :");
        }
        Writer.Line("null,");
        Writer.DecreaseIndent();
    }

    /// <summary>
    /// Gets the text for the client when the error has no message that generated code can read.
    /// </summary>
    public static string GetDefaultMessage(ErrorTypeInfo error)
        => error.HasDescriptiveName
            ? DefaultErrorMessage.FromTypeName(error.ShortName, error.IsInterface)
            : FixedFailureMessage;

    private static string GetMessage(ErrorTypeInfo error, string value)
    {
        var text = Literal(GetDefaultMessage(error));
        return error.HasMessage
            ? "global::Foam.Generated.StepField.GetMessage"
                + $"<{error.Name}>({value}, static error => error.Message, {text})"
            : text;
    }

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    // Gets the item type of the values that Hot Chocolate's list post-processor reads into a list.
    private static string? FindItemOfQuery(string value)
    {
        var type = SyntaxFactory.ParseTypeName(value);
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }
        return type is QualifiedNameSyntax { Right: GenericNameSyntax name } qualified
            && $"{qualified.Left}.{name.Identifier.Text}"
                is "global::System.Collections.Generic.IAsyncEnumerable"
                    or "global::System.Linq.IQueryable"
                    or "global::HotChocolate.IExecutable"
                ? name.TypeArgumentList.Arguments[0].ToString()
                : null;
    }

    private void WriteStepField()
    {
        var hasNullability = fields.Any(static field => field.NeedsNullability);
        Writer.Line();
        BeginNamespace("Foam.Generated");
        BeginType("file static class StepField");

        Writer.Line("// The value is never requested. Hot Chocolate reads its nullability from the attributes that the");
        Writer.Line("// compiler writes on the method, as it does for a resolver that returns the value.");
        if (hasNullability)
        {
            Writer.Line("// The project sets the compiler feature 'nullablePublicOnly', which leaves these attributes");
            Writer.Line("// out here. The flags in 'nullable' replace them.");
        }
        Writer.Line("internal static void Configure<TStep, T>(");
        Writer.IncreaseIndent();
        Writer.Line($"{Describer} describe,");
        Writer.Line($"{Field} field,");
        Writer.Line("global::System.Func<T> value,");
        Writer.Line("global::HotChocolate.Execution.IResolverResultPostProcessor? postProcessor = null,");
        if (hasNullability)
        {
            Writer.Line("bool?[]? nullable = null,");
        }
        if (Mutations.HasMutations)
        {
            Writer.Line("StepMutation? mutation = null,");
        }
        Writer.Line("bool isNodeResolver = false)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var configuration = field.Configuration;");
        Writer.Line("// Overloads share one field, which can belong to a method that returns no step.");
        Writer.Line("if (configuration.ResultType != typeof(TStep)");
        Writer.IncreaseIndent();
        Writer.Line("&& configuration.ResultType != typeof(global::System.Threading.Tasks.Task<TStep>)");
        Writer.Line("&& configuration.ResultType != typeof(global::System.Threading.Tasks.ValueTask<TStep>))");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("return;");
        Writer.Close();
        Writer.Line();
        Writer.Line("var type = configuration.Type switch");
        Writer.OpenBlock();
        Writer.Line("global::HotChocolate.Types.Descriptors.FactoryTypeReference factory => factory.TypeDefinition,");
        Writer.Line("var reference => reference as global::HotChocolate.Types.Descriptors.ExtendedTypeReference");
        Writer.Close(";");
        Writer.Line("// An attribute of the resolver can have given the field another type.");
        Writer.Open("if (type?.Type.Type == typeof(TStep))");
        Writer.Line("configuration.Type = field.Context.TypeInspector.GetReturnTypeRef(");
        Writer.IncreaseIndent();
        Writer.Line("value.Method,");
        Writer.Line("global::HotChocolate.Types.TypeContext.Output);");
        Writer.DecreaseIndent();
        if (hasNullability)
        {
            Writer.Open("if (nullable is not null)");
            Writer.Line("configuration.Type = GetTypeReference(field.Context.TypeInspector, typeof(T), nullable);");
            Writer.Close();
        }
        Writer.Close();
        Writer.Line();
        Writer.Line("configuration.ResultType = typeof(T);");
        Writer.Line("configuration.ResultPostProcessor ??= postProcessor;");
        if (Mutations.HasMutations)
        {
            Writer.Line("mutation?.AddErrors(field);");
        }
        Writer.Line("// The resolver is compiled by then. It has to return the value instead of the step,");
        Writer.Line("// because result formatters run before every middleware.");
        Writer.Line("field.OnBeforeCompletion((_, configuration) =>");
        Writer.OpenBlock();
        Writer.Open("if (configuration.Resolver is { } resolver)");
        if (Mutations.HasMutations)
        {
            Writer.Line("var payload = mutation is not null && StepMutation.AddMiddleware(configuration)");
            Writer.IncreaseIndent();
            Writer.Line("? mutation");
            Writer.Line(": null;");
            Writer.DecreaseIndent();
        }
        var payload = Mutations.HasMutations ? "payload, " : "";
        Writer.Line("configuration.Resolvers = isNodeResolver");
        Writer.IncreaseIndent();
        Writer.Line("? new(context => ExecuteNodeAsync<T>(resolver, describe, context))");
        Writer.Line($": new(context => ExecuteAsync<T>(resolver, describe, {payload}context));");
        Writer.DecreaseIndent();
        Writer.Close();
        Writer.Close(");");
        Writer.Close();
        Writer.Line();

        Writer.Line("// An exception can implement the declared interface. Its message is written for a log.");
        Writer.Line("internal static string GetMessage<TError>(");
        Writer.IncreaseIndent();
        Writer.Line("object error,");
        Writer.Line("global::System.Func<TError, string?> read,");
        Writer.Line("string defaultMessage)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var message = error is global::System.Exception ? null : read((TError)error);");
        Writer.Line("return string.IsNullOrWhiteSpace(message) ? defaultMessage : message;");
        Writer.Close();
        Writer.Line();

        Writer.Line("// Gives null for a type that the compiler named, such as '<>c' for a closure.");
        Writer.Open("private static string? GetCode(global::System.Type type)");
        Writer.Open("if (type.IsArray)");
        Writer.Line("return GetCode(type.GetElementType()!) is { } code ? code + \"[]\" : null;");
        Writer.Close();
        Writer.Open(
            "if (type.IsDefined("
                + "typeof(global::System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))");
        Writer.Line("return null;");
        Writer.Close();
        Writer.Line();
        Writer.Line("// The name of a file-local type is '<File>F0__Name', and that of a generic type ends with '`1'.");
        Writer.Line("var match = global::System.Text.RegularExpressions.Regex.Match(");
        Writer.IncreaseIndent();
        Writer.Line("type.Name,");
        Writer.Line("@\"^(?:<[^<>]*>F[0-9A-F]+__)?(?<name>[\\w\\p{Mc}\\p{Nl}\\p{Cf}]+)(?:`[0-9]+)?$\");");
        Writer.DecreaseIndent();
        Writer.Line("return match.Success ? match.Groups[\"name\"].Value : null;");
        Writer.Close();
        Writer.Line();

        WriteExecuteMethod("ExecuteAsync", returnsError: false);
        Writer.Line();
        WriteNodeMethods();
        if (hasNullability)
        {
            Writer.Line();
            WriteGetTypeReference();
        }

        EndType();
        if (Mutations.HasMutations)
        {
            Mutations.WriteStepMutation();
        }
        EndNamespace();
    }

    private void WriteExecuteMethod(string name, bool returnsError)
    {
        var hasPayload = Mutations.HasMutations && !returnsError;
        Writer.Line($"private static async global::System.Threading.Tasks.ValueTask<object?> {name}<T>(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.Resolvers.FieldResolverDelegate resolver,");
        Writer.Line($"{Describer} describe,");
        if (hasPayload)
        {
            Writer.Line("StepMutation? payload,");
        }
        Writer.Line("global::HotChocolate.Resolvers.IResolverContext context)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var resolved = await resolver(context).ConfigureAwait(false);");
        Writer.Open("if (resolved is not global::Foam.IStep<T> step)");
        Writer.Line("return resolved;");
        Writer.Close();
        Writer.Line();
        Writer.Line("var executor = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions");
        Writer.IncreaseIndent();
        Writer.Line(".GetRequiredService<global::Foam.IStepExecutor>(context.Services);");
        Writer.DecreaseIndent();
        Writer.Line("var result = await executor.ExecuteAsync<T>(step, context.RequestAborted).ConfigureAwait(false);");
        Writer.Open("if (result.IsOk)");
        Writer.Line("return result.Value;");
        Writer.Close();
        Writer.Line();
        Writer.Line("var failure = result.Error;");
        if (hasPayload)
        {
            Writer.Open("if (payload?.FindPayloadError(failure) is { } declaredType)");
            Writer.Line("StepMutation.SetPayloadError(context, failure.Value, declaredType);");
            Writer.Line("return null;");
            Writer.Close();
            Writer.Line();
        }
        Writer.Line("var (code, message) = describe(failure)");
        Writer.IncreaseIndent();
        Writer.Line($"?? (GetCode(failure.Type), {Literal(FixedFailureMessage)});");
        Writer.DecreaseIndent();
        Writer.Line("var error = global::HotChocolate.ErrorBuilder.New()");
        Writer.IncreaseIndent();
        Writer.Line(".SetMessage(message)");
        Writer.Line(".SetCode(code)");
        Writer.Line(".SetPath(context.Path)");
        Writer.Line(".Build();");
        Writer.DecreaseIndent();
        if (hasPayload)
        {
            Writer.Open("if (payload is not null)");
            Writer.Line("// The conventions replace null with an empty payload. An error makes the field itself null.");
            Writer.Line("StepMutation.SetError(context, error);");
            Writer.Line("return null;");
            Writer.Close();
            Writer.Line();
        }
        if (returnsError)
        {
            Writer.Line("return error;");
        }
        else
        {
            Writer.Line("// A result formatter would format a returned error like a value.");
            Writer.Line("context.ReportError(error);");
            Writer.Line("return null;");
        }
        Writer.Close();
    }
}
