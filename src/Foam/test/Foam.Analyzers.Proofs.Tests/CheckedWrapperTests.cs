using static Foam.Analyzers.Tests.WrapperProofFixture;

namespace Foam.Analyzers.Tests;

public sealed class CheckedWrapperTests
{
    [Theory]
    // The check before the wrapper.
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetProject(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetProject(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetFace(Id))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GuardedLast(GetItem(Id), p)).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GetItem(Id).GuardedLast(p)).Map(y => y.Id)")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, GetItem(Id)) select y.Id")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetBox(Id).Map(b => b.First))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Within(GetItem(Id)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Id > 0 ? GetItem(Id) : GetItem(3))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded<Item>(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetItems(Id).Do(p => CanWriteAll(p)).Then(p => GuardedMany(p, GetItem(Id))).Map(y => y.Id)")]
    // The type of the child is known only once the plan is linked.
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetNumber(Id).Map(_ => p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p with { Id = 3 }))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(Id > 3 ? p : p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p.Choose(3)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok((p, 1).Item1))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(new[] { p }[0]))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GetBox(Id).Then(b => Guarded(p, Ok(b.First)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Within(Ok(p with { Id = 3 })))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Id > 3 ? Ok(p with { Id = 3 }) : Ok(p))).Map(y => y.Id)")]
    [InlineData("WhenAll(GetItem(Id), Ok(new Item(3))).Then((p, q) => CanWrite(p).Then(_ => Guarded(p, Ok(q with { Id = Id })))).Map(y => y.Id)")]
    [InlineData("ForEach(new[] { Id }, n => GetItem(n)).Then(all => ForEach(all, i => CanWrite(i).Then(_ => Guarded(i, Ok(i with { Id = 3 }))))).Map(y => y[0].Id)")]
    [InlineData("WhenAll(GetItem(Id), GetItem(3)).Then(t => GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(t.Item2)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p!))).Map(y => y.Id)")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, Ok(p!)) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Ok(p!).GuardedLast(p) select y.Id")]
    // The checked value comes last.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Ok(p with { Id = 3 }).GuardedLast(p) select y.Id")]
    // A wrapper in a condition, with and without a guard.
    [InlineData("from p in GetItem(Id) from a in IsWritable(p) from y in a ? (IStep<Item>)Guarded(p, GetItem(Id)) : GetItem(3) select y.Id")]
    [InlineData("from p in GetItem(Id) from y in Id > 0 ? (IStep<Item>)Unguarded(p, GetItem(Id)) : GetItem(3) select y.Id")]
    [InlineData("from p in GetItem(Id) from y in Id > 0 ? Unguarded(p, GetItem(Id)) : Unguarded(p, GetItem(3)) select y.Id")]
    public Task Generate_Should_PassTheCheckedObject_When_TheValueOfAWrapperIsChecked(string body)
        => AssertPassesCheckedObjectAsync(body);
}
