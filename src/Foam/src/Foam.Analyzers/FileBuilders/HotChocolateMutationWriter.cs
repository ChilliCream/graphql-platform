using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints how the declared errors of a step become the errors of a mutation payload.
/// </summary>
internal sealed class HotChocolateMutationWriter(CodeWriter code, EquatableArray<HotChocolateResolverInfo> fields)
{
    private const string Field =
        "global::HotChocolate.Types.IDescriptorExtension<"
        + "global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration>";

    /// <summary>
    /// Gets whether the file completes a mutation field.
    /// </summary>
    public bool HasMutations { get; } = fields.Any(IsMutation);

    public static bool IsMutation(HotChocolateResolverInfo field)
        => field.Kind is HotChocolateResolverKind.MutationType or HotChocolateResolverKind.MutationMethod;

    /// <summary>
    /// Gets the errors that the payload can contain.
    /// </summary>
    public static ErrorTypeInfo[] FindPayloadErrors(HotChocolateResolverInfo field)
        => field.HasMutationConventions ? [.. field.Errors.Where(static error => error.CanBeGraphQLObject)] : [];

    /// <summary>
    /// Writes the calls that add the errors to the field.
    /// </summary>
    public void WriteAddErrors(IEnumerable<(ErrorTypeInfo Error, string Message)> errors)
    {
        code.Line("static (mutation, field) =>");
        code.OpenBlock();
        foreach (var (error, message) in errors)
        {
            var hasMessage = error.HasRequiredMessage ? "true" : "false";
            code.Line($"mutation.AddError<{error.Name}>(field, {hasMessage}, static error => {message});");
        }
        code.Close("));");
    }

    public void WriteStepMutation()
    {
        code.Line();
        code.Line("// Passes the failure of a step to the mutation conventions of Hot Chocolate.");
        code.Line("file sealed class StepMutation(");
        code.IncreaseIndent();
        code.Line("global::System.Func<global::Foam.Failure, global::System.Type?> findPayloadError,");
        code.Line($"global::System.Action<StepMutation, {Field}> addErrors)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("private const string ErrorKey = \"Foam.Generated.StepMutation.Error\";");
        code.Line("private const string DeclaredTypeKey = \"Foam.Generated.StepMutation.DeclaredType\";");
        code.Line();
        code.Line("private readonly global::System.Collections.Generic.HashSet<global::System.Type> _payloadErrors");
        code.IncreaseIndent();
        code.Line("= new();");
        code.DecreaseIndent();
        code.Line();
        code.Line($"internal void AddErrors({Field} field) => addErrors(this, field);");
        code.Line();
        code.Line("// Gives the declared type of the error, and null when the payload has no such error.");
        code.Line("// An exception can implement the declared interface, whose fields could send its stack trace.");
        code.Line("internal global::System.Type? FindPayloadError(global::Foam.Failure failure)");
        code.IncreaseIndent();
        code.Line("=> failure.Value is not global::System.Exception");
        code.IncreaseIndent();
        code.Line("&& findPayloadError(failure) is { } declaredType");
        code.Line("&& _payloadErrors.Contains(declaredType)");
        code.IncreaseIndent();
        code.Line("? declaredType");
        code.Line(": null;");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Line();
        WriteAddMiddleware();
        code.Line();
        code.Line("internal static void SetError(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Resolvers.IResolverContext context,");
        code.Line("object error)");
        code.Line("=> context.LocalContextData = context.LocalContextData.SetItem(ErrorKey, error);");
        code.DecreaseIndent();
        code.Line();
        code.Line("internal static void SetPayloadError(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Resolvers.IResolverContext context,");
        code.Line("object error,");
        code.Line("global::System.Type declaredType)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("SetError(context, new global::HotChocolate.FieldError(error));");
        code.Line("// The fields of the payload read it, and local state ends at a field with a middleware.");
        code.Line("context.ScopedContextData = context.ScopedContextData.SetItem(");
        code.IncreaseIndent();
        code.Line("DeclaredTypeKey,");
        code.Line("(error, declaredType));");
        code.DecreaseIndent();
        code.Close();
        if (fields.Any(static field => FindPayloadErrors(field).Length > 0))
        {
            code.Line();
            WriteAddError();
        }
        code.Close();
    }

    private void WriteAddMiddleware()
    {
        code.Line("// Gives false when the mutation conventions do not apply to the field.");
        code.Line("internal static bool AddMiddleware(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration configuration)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("var hasConventions = false;");
        code.Open("foreach (var middleware in configuration.MiddlewareConfigurations)");
        code.Line("hasConventions |= middleware.Key == global::HotChocolate.WellKnownMiddleware.MutationResult;");
        code.Close();
        code.Open("if (!hasConventions)");
        code.Line("return false;");
        code.Close();
        code.Line();
        code.Line("// The last middleware runs directly after the result formatters.");
        code.Line("// They would format an error like a value.");
        code.Line("configuration.MiddlewareConfigurations.Add(new(static next => async context =>");
        code.OpenBlock();
        code.Line("await next(context).ConfigureAwait(false);");
        code.Open("if (context.LocalContextData.TryGetValue(ErrorKey, out var error))");
        code.Line("context.Result = error;");
        code.Close();
        code.Close("));");
        code.Line("return true;");
        code.Close();
    }

    private void WriteAddError()
    {
        code.Line("internal void AddError<TError>(");
        code.IncreaseIndent();
        code.Line($"{Field} field,");
        code.Line("bool hasMessage,");
        code.Line("global::System.Func<object, string> getMessage)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("var context = field.Context;");
        code.Open("if (!context.Features.TryGet<global::HotChocolate.Types.MutationConventionOptions>(out _))");
        code.Line("return;");
        code.Close();
        code.Line();
        code.Open("if (hasMessage)");
        code.Line("AddErrorType<TError>(context, field.Configuration);");
        code.Close();
        code.Open("else");
        code.Line("// The type can need another 'message'. All types that other resolvers use are known by then.");
        code.Line("field.OnBeforeNaming((completion, configuration) =>");
        code.OpenBlock();
        code.Open("if (IsUsedByOthers<TError>(context, completion))");
        code.Line("return;");
        code.Close();
        code.Line();
        code.Open("if (typeof(TError) == typeof(global::Foam.ValidationFailed))");
        code.Line("Configure<TError>(context, \"Fields\", static descriptor =>");
        code.IncreaseIndent();
        code.Line("descriptor.Extend().OnBeforeCreate(RemoveFields));");
        code.DecreaseIndent();
        code.Close();
        code.Line("AddErrorType<TError>(context, configuration);");
        code.Close(");");
        code.Close();
        code.Line();
        code.Line("Configure<TError>(context, \"Error\", descriptor =>");
        code.IncreaseIndent();
        code.Line("// The members of a type extension are in the configuration by then.");
        code.Line("descriptor.Extend().OnBeforeCompletion((completion, configuration) =>");
        code.OpenBlock();
        code.Open("if (FindErrorType<TError>(context, completion) == completion.Type)");
        code.Line("SetIsOfType<TError>(completion, configuration);");
        code.Line("SetMessage(completion, configuration, getMessage);");
        code.Close();
        code.Close("));");
        code.DecreaseIndent();
        code.Close();
        code.Line();

        code.Line("private void AddErrorType<TError>(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.IDescriptorContext context,");
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration configuration)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("global::HotChocolate.Types.ErrorObjectFieldConfigurationExtensions.AddErrorType(");
        code.IncreaseIndent();
        code.Line("configuration,");
        code.Line("context,");
        code.Line("typeof(TError));");
        code.DecreaseIndent();
        code.Line("_payloadErrors.Add(typeof(TError));");
        code.Close();
        code.Line();

        code.Line("private static void Configure<TError>(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.IDescriptorContext context,");
        code.Line("string key,");
        code.Line("global::System.Action<global::HotChocolate.Types.IObjectTypeDescriptor<TError>> configure)");
        code.Line("=> context.TypeConfiguration.TryAdd<TError>(");
        code.IncreaseIndent();
        code.Line("$\"Foam:{key}:{typeof(TError).AssemblyQualifiedName}\",");
        code.Line("() => configure);");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Line();

        code.Line("// The schema has one type for the error, so a change for the payload changes all resolvers.");
        code.Line("private static bool IsUsedByOthers<TError>(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.IDescriptorContext context,");
        code.Line("global::HotChocolate.Configuration.ITypeCompletionContext completion)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("var isUsed = completion.TryGetType<global::HotChocolate.Types.IType>(");
        code.IncreaseIndent();
        code.Line("context.TypeInspector.GetTypeRef(");
        code.IncreaseIndent();
        code.Line("typeof(TError),");
        code.Line("global::HotChocolate.Types.TypeContext.Output),");
        code.DecreaseIndent();
        code.Line("out _);");
        code.DecreaseIndent();
        code.Line("// An ordinary resolver that declares the type as an error uses the type of the payload.");
        code.Line("return isUsed");
        code.IncreaseIndent();
        code.Line("&& (typeof(TError) == typeof(global::Foam.ValidationFailed)");
        code.IncreaseIndent();
        code.Line("|| FindErrorType<TError>(context, completion) is null);");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Close();
        code.Line();

        code.Line("// Finds the type that Hot Chocolate makes for a declared error.");
        code.Line("private static global::HotChocolate.Types.ObjectType? FindErrorType<TError>(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.IDescriptorContext context,");
        code.Line("global::HotChocolate.Configuration.ITypeCompletionContext completion)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("// The class of the type is internal. An empty field gives the reference to it.");
        code.Line("var field = new global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration();");
        code.Line("global::HotChocolate.Types.ErrorObjectFieldConfigurationExtensions.AddErrorType(");
        code.IncreaseIndent();
        code.Line("field,");
        code.Line("context,");
        code.Line("typeof(TError));");
        code.DecreaseIndent();
        code.Line("return completion.TryGetType<global::HotChocolate.Types.ObjectType>(");
        code.IncreaseIndent();
        code.Line("field.Dependencies[0].Type,");
        code.Line("out var type)");
        code.IncreaseIndent();
        code.Line("? type");
        code.Line(": null;");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Close();
        code.Line();

        code.Line("// Gives the type that the step declares for the error. Gives null for any other object,");
        code.Line("// because the type also belongs to the resolvers that return no step.");
        code.Line("private static global::System.Type? FindDeclaredType(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Resolvers.IResolverContext context,");
        code.Line("object? value)");
        code.Line("=> context.ScopedContextData.TryGetValue(DeclaredTypeKey, out var data)");
        code.IncreaseIndent();
        code.Line("&& data is global::System.ValueTuple<object, global::System.Type> declared");
        code.Line("&& ReferenceEquals(declared.Item1, value)");
        code.IncreaseIndent();
        code.Line("? declared.Item2");
        code.Line(": null;");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Line();

        code.Line("// The error of a step can be derived from the declared one.");
        code.Line("private static void SetIsOfType<TError>(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Configuration.ITypeCompletionContext completion,");
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectTypeConfiguration configuration)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("var type = (global::HotChocolate.Types.ObjectType)completion.Type;");
        code.Line("var isOfType = configuration.IsOfType;");
        code.Line("var defaultIsOfType = completion.IsOfType;");
        code.Line("configuration.IsOfType = (context, value) =>");
        code.IncreaseIndent();
        code.Line("FindDeclaredType(context, value) is { } declaredType ? declaredType == typeof(TError)");
        code.Line(": isOfType is not null ? isOfType(context, value)");
        code.Line(": defaultIsOfType is not null ? defaultIsOfType(type, context, value)");
        code.Line(": value is null || value.GetType() == typeof(TError);");
        code.DecreaseIndent();
        code.Close();
        code.Line();

        code.Line("private static void SetMessage(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Configuration.ITypeCompletionContext completion,");
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectTypeConfiguration configuration,");
        code.Line("global::System.Func<object, string> getMessage)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration? message = null;");
        code.Open("foreach (var field in configuration.Fields)");
        code.Open("if (field.Name == \"message\")");
        code.Line("message = field;");
        code.Close();
        code.Close();
        code.Line("// The error interface of the project can do without a 'message', or allow null for it.");
        code.Line("var requiredMessage = FindRequiredMessage(completion, configuration);");
        code.Line("var isMissing = requiredMessage is not null");
        code.IncreaseIndent();
        code.Line("&& (message?.Type is null");
        code.IncreaseIndent();
        code.Line("|| !completion.TryGetType<global::HotChocolate.Types.NonNullType>(message.Type, out _));");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Open("if (isMissing && !IsText(message?.ResultType))");
        code.Open("if (message is not null)");
        code.Line("configuration.Fields.Remove(message);");
        code.Close();
        code.Line("message = new(\"message\", pureResolver: context => getMessage(context.Parent<object>()));");
        code.Line("message.ResultType = typeof(string);");
        code.Line("configuration.Fields.Insert(0, message);");
        code.Close();
        code.Open("else if (IsText(message?.ResultType))");
        code.Line("message!.FormatterConfigurations.Add(new((context, result) =>");
        code.IncreaseIndent();
        code.Line("FindDeclaredType(context, context.Parent<object>()) is not null || isMissing && result is null");
        code.IncreaseIndent();
        code.Line("? getMessage(context.Parent<object>())");
        code.Line(": result));");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Close();
        code.Open("if (isMissing)");
        code.Line("message!.Type = global::HotChocolate.Types.Descriptors.TypeReference.Parse(");
        code.IncreaseIndent();
        code.Line("\"String!\",");
        code.Line("global::HotChocolate.Types.TypeContext.Output);");
        code.DecreaseIndent();
        code.Close();
        code.Open("if (requiredMessage?.IsDeprecated is false)");
        code.Line("// A field cannot be deprecated when the field of the interface is not.");
        code.Line("message!.DeprecationReason = null;");
        code.Close();
        code.Close();
        code.Line();

        code.Line("// Finds the 'message: String!' of an interface of the type.");
        code.Line("private static global::HotChocolate.Types.InterfaceField? FindRequiredMessage(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Configuration.ITypeCompletionContext completion,");
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectTypeConfiguration configuration)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Open("foreach (var reference in configuration.Interfaces)");
        code.Line("if (completion.TryGetType<global::HotChocolate.Types.InterfaceType>(reference, out var type)");
        code.IncreaseIndent();
        code.Line("&& type.Fields.TryGetField(\"message\", out var message)");
        code.Line("&& message.Type is global::HotChocolate.Types.NonNullType)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("return message;");
        code.Close();
        code.Close();
        code.Line("return null;");
        code.Close();
        code.Line();

        code.Line("private static bool IsText(global::System.Type? type)");
        code.IncreaseIndent();
        code.Line("=> type == typeof(string)");
        code.IncreaseIndent();
        code.Line("|| type == typeof(global::System.Threading.Tasks.Task<string>)");
        code.Line("|| type == typeof(global::System.Threading.Tasks.ValueTask<string>);");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Line();

        code.Line("// The errors of a validation have no declared types, and the documentation of the type is written");
        code.Line("// for the author of a step.");
        code.Line("private static void RemoveFields(");
        code.IncreaseIndent();
        code.Line("global::HotChocolate.Types.Descriptors.Configurations.ObjectTypeConfiguration configuration)");
        code.DecreaseIndent();
        code.OpenBlock();
        code.Line("configuration.Fields.Clear();");
        code.Line("configuration.Description = null;");
        code.Close();
    }
}
