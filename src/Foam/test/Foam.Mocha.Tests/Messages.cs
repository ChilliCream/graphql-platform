using static Foam.Flow;
using M = global::Mocha.Mediator;

[assembly: M.MediatorModule("Contract")]

namespace Foam.Mocha.Tests;

internal sealed class Probe
{
    public CancellationToken Token { get; set; }
    public int Calls { get; set; }
    public Task? Resume { get; set; }
    public Action<CancellationToken>? AfterRead { get; set; }
}

internal sealed record Rejected(int Id);

[Step]
internal sealed partial record Lookup(int Id) : M.IQuery<Lookup.Result>
{
    private async ValueTask<Result<int>> Execute(Probe probe, CancellationToken cancellationToken)
    {
        probe.Token = cancellationToken;
        probe.Calls++;
        await Task.Yield();
        if (probe.Resume is { } resume)
        {
            await resume.WaitAsync(cancellationToken);
        }
        probe.AfterRead?.Invoke(cancellationToken);
        return Id == 0 ? Error(new Rejected(Id)) : Ok(Id);
    }
}

[Step]
internal sealed partial record LookupMessage(int Id) : M.IQuery<LookupMessage.Result>
{
    private IStep<int> Execute() => new Lookup(Id);
}

internal sealed record Gone(int Id);

[Step]
internal sealed partial record LookupWithMappedError(int Id) : M.IQuery<LookupWithMappedError.Result>
{
    private IStep<int> Execute()
        => new Lookup(Id).MapError(error =>
            error switch
            {
                Rejected rejected => new Gone(rejected.Id),
                _ => error
            }
        );
}

[Step]
internal sealed partial record LookupWithOpenError(int Id, object Replacement)
{
    private IStep<int> Execute() => new Lookup(Id).MapError(_ => Replacement);
}

[Step]
internal sealed partial record LookupWithHandledOpenError(int Id) : M.IQuery<int>
{
    private IStep<int> Execute()
        => new LookupWithOpenError(Id, new Gone(Id)).OrElse(error =>
            error switch
            {
                _ => Ok(-1)
            }
        );
}

[Step]
internal sealed partial record ReadOrDefault(int Id) : M.IQuery<int>
{
    private IStep<int> Execute()
        => new Lookup(Id).OrElse(failure =>
            failure switch
            {
                Rejected => Ok(-1),
                _ => failure
            }
        );
}

[Step]
internal readonly partial record struct Current(string? Name) : M.IQuery<string?>
{
    private Result<string?> Execute() => Ok(Name);
}

[Step]
internal sealed partial record Count : M.ICommand<int>
{
    private async Task<Result<int>> Execute(Probe probe)
    {
        await Task.Yield();
        return Ok(++probe.Calls);
    }
}

[Step]
internal sealed partial record Clear : M.ICommand
{
    private Result<Unit> Execute(Probe probe)
    {
        probe.Calls = 0;
        return Ok();
    }
}

[Step]
internal sealed partial record Version : M.IQuery<Version.Result>
{
    private Result<int> Execute() => Ok(1);
}

[Step]
internal sealed partial record Explode : M.ICommand<Explode.Result>
{
    private Result<Unit> Execute() => throw new InvalidOperationException("boom");
}
