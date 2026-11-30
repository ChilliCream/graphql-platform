using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Authorization;

public class AuthorizeValidationRuleTests
{
    [Fact]
    public async Task Validate_Should_RejectAgain_When_DocumentExceededRepeatedFragmentNodes()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<Query>()
            .AddAuthorizationHandler<AllowHandler>()
            .BuildRequestExecutorAsync();

        var validator = new ServiceCollection()
            .AddValidation()
            .ConfigureValidation(c => c.RulesModifiers.Add((_, r) => r.Rules.Clear()))
            .TryAddValidationRule((_, _) => new AuthorizeValidationRule(new AuthorizationCache()))
            .ModifyValidationOptions(o => o.MaxAllowedRepeatedFragmentNodes = 10)
            .Services
            .BuildServiceProvider()
            .GetRequiredService<IDocumentValidatorFactory>()
            .CreateValidator();

        var documentId = new OperationDocumentId("abc");
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            fragment F on Query { secret }
            """);

        // act
        var first = await validator.ValidateAsync(
            executor.Schema,
            document,
            documentId,
            new Dictionary<string, object?>(),
            onlyNonCacheable: false);
        var second = await validator.ValidateAsync(
            executor.Schema,
            document,
            documentId,
            new Dictionary<string, object?>(),
            onlyNonCacheable: false);

        // assert
        Assert.Equal("HC0143", Assert.Single(first.Errors).Code);
        var error = Assert.Single(second.Errors);
        Assert.Equal("Maximum allowed repeated fragment nodes were exceeded.", error.Message);
        Assert.Equal("HC0143", error.Code);
    }

    public sealed class Query
    {
        [Authorize("READ_SECRET", ApplyPolicy.Validation)]
        public string Secret() => "secret";
    }

    public sealed class AllowHandler : IAuthorizationHandler
    {
        public ValueTask<AuthorizeResult> AuthorizeAsync(
            IMiddlewareContext context,
            AuthorizeDirective directive,
            CancellationToken cancellationToken = default)
            => new(AuthorizeResult.Allowed);

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            AuthorizationContext context,
            IReadOnlyList<AuthorizeDirective> directives,
            CancellationToken cancellationToken = default)
            => new(AuthorizeResult.Allowed);
    }
}
