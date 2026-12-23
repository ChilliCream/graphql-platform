using System.Collections.Immutable;
using HotChocolate.Features;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.Fusion.Policies.PolicyTestHelper;

namespace HotChocolate.Fusion.Policies;

public sealed class PolicyEvaluationContextTests
{
    [Fact]
    public void Verdicts_Should_BeUnanswered_When_NoEntryWasTouched()
    {
        // arrange
        var selections = CreateSelections();
        var policy = AuthenticatedPolicy.Instance;
        var context = CreateContext(
            Anonymous(),
            CreateEntry(selections[1], policy),
            CreateEntry(selections[2], policy));

        // act
        var outcomes = Outcomes(context);

        // assert
        Assert.Equal([PolicyDecision.Unanswered, PolicyDecision.Unanswered], outcomes);
    }

    [Fact]
    public void Allow_Should_OnlyAnswerTheGivenEntry_When_CalledForOneEntry()
    {
        // arrange
        var selections = CreateSelections();
        var policy = AuthenticatedPolicy.Instance;
        var context = CreateContext(
            Anonymous(),
            CreateEntry(selections[1], policy),
            CreateEntry(selections[2], policy));

        // act
        context.Allow(context.Entries[1]);

        // assert
        Assert.Equal([PolicyDecision.Unanswered, PolicyDecision.Allowed], Outcomes(context));
    }

    [Fact]
    public void Allow_Should_Throw_When_EntryWasDeniedBefore()
    {
        // arrange
        var selections = CreateSelections();
        var context = CreateContext(
            Anonymous(),
            CreateEntry(selections[1], AuthenticatedPolicy.Instance));
        context.Deny(context.Entries[0], "no");

        // act
        void Act() => context.Allow(context.Entries[0]);

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal(
            "The policy 'p' already answered the entry of the field 'Product.id'. "
            + "An entry takes exactly one verdict.",
            exception.Message);
        Assert.Equal(new PolicyVerdict(PolicyDecision.Denied, "no", null), context.Verdicts[0]);
    }

    [Fact]
    public void Deny_Should_Throw_When_EntryWasAllowedBefore()
    {
        // arrange
        var selections = CreateSelections();
        var auditData = ImmutableDictionary<string, string>.Empty.Add("rule", "r1");
        var context = CreateContext(
            Anonymous(),
            CreateEntry(selections[1], AuthenticatedPolicy.Instance));
        context.Allow(context.Entries[0], auditData);

        // act
        void Act() => context.Deny(context.Entries[0], "later");

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal(
            "The policy 'p' already answered the entry of the field 'Product.id'. "
            + "An entry takes exactly one verdict.",
            exception.Message);
        Assert.Same(auditData, context.Verdicts[0].AuditData);
    }

    [Fact]
    public void Allow_Should_Throw_When_EntryWasAllowedBefore()
    {
        // arrange
        var selections = CreateSelections();
        var context = CreateContext(
            Anonymous(),
            CreateEntry(
                selections[2],
                AuthenticatedPolicy.Instance,
                DirectiveNames.Authenticated.Name,
                policyName: null));
        context.Allow(context.Entries[0]);

        // act
        void Act() => context.Allow(context.Entries[0]);

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal(
            "The policy 'authenticated' already answered the entry of the field 'Product.name'. "
            + "An entry takes exactly one verdict.",
            exception.Message);
    }

    [Fact]
    public void Deny_Should_RecordReasonAndAuditData_When_Provided()
    {
        // arrange
        var selections = CreateSelections();
        var context = CreateContext(
            Anonymous(),
            CreateEntry(selections[1], AuthenticatedPolicy.Instance));
        var auditData = ImmutableDictionary<string, string>.Empty.Add("rule", "r1");

        // act
        context.Deny(context.Entries[0], "no", auditData);

        // assert
        var verdict = context.Verdicts[0];
        Assert.Equal(PolicyDecision.Denied, verdict.Decision);
        Assert.Equal("no", verdict.Reason);
        Assert.Same(auditData, verdict.AuditData);
    }

    [Fact]
    public void Allow_Should_Throw_When_EntryIsNotPartOfTheContext()
    {
        // arrange
        var selections = CreateSelections();
        var policy = AuthenticatedPolicy.Instance;
        var context = CreateContext(Anonymous(), CreateEntry(selections[1], policy));
        var foreign = CreateEntry(selections[1], policy);

        // act
        void Act() => context.Allow(foreign);

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("The policy entry is not part of this evaluation context.", exception.Message);
    }

    [Fact]
    public void Plan_Should_ExposeTheOperationPlan_When_ContextIsCreated()
    {
        // arrange
        var plan = CreatePlan();

        // act
        var context = new PolicyEvaluationContext(
            Anonymous(),
            new FeatureCollection(),
            new ServiceCollection().BuildServiceProvider(),
            plan,
            0,
            []);

        // assert
        Assert.Same(plan, context.Plan);
        Assert.Equal("GetProduct", context.Plan.Operation.Name);
    }

    [Fact]
    public void Constructor_Should_Throw_When_PlanIsNull()
    {
        // arrange
        var services = new ServiceCollection().BuildServiceProvider();

        // act
        void Act()
            => _ = new PolicyEvaluationContext(
                Anonymous(),
                new FeatureCollection(),
                services,
                null!,
                0,
                []);

        // assert
        var exception = Assert.Throws<ArgumentNullException>(Act);
        Assert.Equal("plan", exception.ParamName);
    }
}
