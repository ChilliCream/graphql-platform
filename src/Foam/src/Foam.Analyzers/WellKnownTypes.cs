namespace Foam.Analyzers;

/// <summary>
/// Names the metadata types used when binding Foam plans, Mocha messages and Hot Chocolate resolvers.
/// </summary>
internal static class WellKnownTypes
{
    public const string StepAttribute = "Foam.StepAttribute";
    public const string StepContractAttribute = "Foam.StepContractAttribute";
    public const string StepFactoryAttribute = "Foam.StepFactoryAttribute";
    public const string StepListAttribute = "Foam.StepListAttribute";
    public const string EmbeddedAttribute = "Microsoft.CodeAnalysis.EmbeddedAttribute";
    public const string GeneratedCode = "System.CodeDom.Compiler.GeneratedCode";
    public const string GeneratedCodeAttribute = GeneratedCode + "Attribute";
    public const string ResilienceForwardingAttribute = "Foam.Resilience.ForwardsPrimaryConstructorInputsAttribute";
    public const string ResilienceAssembly = "Foam.Resilience";
    public const string FactoryGenerator = "Foam";
    public const string FactoryGeneratorVersion = "1";
    public const string ScopedAttribute = "Foam.ScopedAttribute";
    public const string RequiresAttribute = "Foam.RequiresAttribute`1";
    public const string RequiresNameAttribute = "Foam.RequiresAttribute";
    public const string EnsuresAttribute = "Foam.EnsuresAttribute`1";
    public const string ProvesAttribute = "Foam.ProvesAttribute`1";
    public const string ProvesNameAttribute = "Foam.ProvesAttribute";
    public const string Runnable = "Foam.IRunnable`2";
    public const string Step = "Foam.IStep`1";
    public const string StepWithError = "Foam.IStep`2";
    public const string TypedStep = "Foam.ITypedStep`2";
    public const string StepReplacement = "Foam.StepReplacement";
    public const string Assumptions = "Foam.Testing.__FoamAssumptions";
    public const string Result = "Foam.Result`1";
    public const string Plan = "Foam.Plan`2";
    public const string Flow = "Foam.Flow";
    public const string Unit = "Foam.Unit";
    public const string StepExtensions = "Foam.StepExtensions";
    public const string StepContext = "Foam.StepContext";
    public const string Failure = "Foam.Failure";
    public const string ValidationFailed = "Foam.ValidationFailed";
    public const string StepRuntime = "Foam.StepRuntime";
    public const string StepExecutor = "Foam.IStepExecutor";
    public const string CallLog = "Foam.Testing.CallLog";
    public const string Func = "System.Func`2";
    public const string ReplacementCallback = "System.Func`3";
    public const string AsyncDisposable = "System.IAsyncDisposable";
    public const string Task = "System.Threading.Tasks.Task";
    public const string ValueTask = "System.Threading.Tasks.ValueTask";
    public const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";
    public const string MediatorHost = "Mocha.Mediator.IMediatorHostBuilder";
    public const string Query = "Mocha.Mediator.IQuery`1";
    public const string Command = "Mocha.Mediator.ICommand";
    public const string CommandResponse = "Mocha.Mediator.ICommand`1";
    public const string Sender = "Mocha.Mediator.ISender";
    public const string QueryHandler = "Mocha.Mediator.IQueryHandler`2";
    public const string CommandHandler = "Mocha.Mediator.ICommandHandler`1";
    public const string CommandResponseHandler = "Mocha.Mediator.ICommandHandler`2";
    public const string MediatorModuleAttributeName = "MediatorModuleAttribute";
    public const string EndpointExtensions = "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions";
    public const string StepEndpointExtensions = "Microsoft.AspNetCore.Builder.StepEndpointRouteBuilderExtensions";
    public const string AsParametersAttribute = "Microsoft.AspNetCore.Http.AsParametersAttribute";
    public const string GraphQLDescriptorExtension = "HotChocolate.Types.IDescriptorExtension`1";
    public const string GraphQLModuleAttribute = "HotChocolate.ModuleAttribute";
    public const string GraphQLQueryTypeAttribute = "HotChocolate.Types.QueryTypeAttribute";
    public const string GraphQLMutationTypeAttribute = "HotChocolate.Types.MutationTypeAttribute";
    public const string GraphQLObjectTypeAttribute = "HotChocolate.Types.ObjectTypeAttribute`1";
    public const string GraphQLQueryAttribute = "HotChocolate.QueryAttribute";
    public const string GraphQLMutationAttribute = "HotChocolate.MutationAttribute";
    public const string GraphQLSubscriptionAttribute = "HotChocolate.SubscriptionAttribute";
    public const string GraphQLSubscribeAttribute = "HotChocolate.Types.SubscribeAttribute";
    public const string GraphQLIgnoreAttribute = "HotChocolate.GraphQLIgnoreAttribute";
    public const string GraphQLNameAttribute = "HotChocolate.GraphQLNameAttribute";
    public const string GraphQLDeprecatedAttribute = "HotChocolate.GraphQLDeprecatedAttribute";
    public const string GraphQLTypeAttribute = "HotChocolate.GraphQLTypeAttribute";
    public const string GraphQLBatchResolverAttribute = "HotChocolate.Types.BatchResolverAttribute";
    public const string GraphQLNodeResolverAttribute = "HotChocolate.Types.Relay.NodeResolverAttribute";
    public const string GraphQLUsePagingAttribute = "HotChocolate.Types.UsePagingAttribute";
    public const string GraphQLUseOffsetPagingAttribute = "HotChocolate.Types.UseOffsetPagingAttribute";
    public const string GraphQLUsePostProcessorAttribute =
        "HotChocolate.Types.UseResolverResultPostProcessorAttribute`1";
    public const string GraphQLMutationConventionOptions = "HotChocolate.Types.MutationConventionOptions";
    public const string GraphQLErrorConfigurationExtensions =
        "HotChocolate.Types.ErrorObjectFieldConfigurationExtensions";
    public const string GraphQLDescriptorAttribute = "HotChocolate.Types.DescriptorAttribute";
    public const string DataLoaderAttribute = "GreenDonut.DataLoaderAttribute";
    public const string DataLoaderModuleAttribute = "GreenDonut.DataLoaderModuleAttribute";
}
