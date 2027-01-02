namespace Foam.Analyzers.Models;

/// <summary>
/// Resolves the handler signature, response, and pipeline before emission.
/// </summary>
internal sealed record MochaHandlerInfo(
    string Interface,
    string Arguments,
    string Task,
    (string Name, string Pipeline) Dispatch,
    MochaHandlerInfo.HandlerResponse Response)
{
    public string Return => Response.Return;
    public string? RuntimeResponse => Response.RuntimeResponse;

    public string Parameter => Dispatch.Name;
    public string Pipeline => Dispatch.Pipeline;

    internal sealed record HandlerResponse(string Return, string? RuntimeResponse);

    public static MochaHandlerInfo Create(MediatorMessageInfo message, RecordGenerationInfo model, string record)
    {
        var response = message.Response switch
        {
            ResponseKind.Result => record + ".Result",
            ResponseKind.Value => model.Contract.Value,
            _ => null
        };
        var kind = message.IsQuery ? "Query" : "Command";
        var parameter = message.IsQuery ? "query" : "command";
        return new(
            $"I{kind}Handler",
            response is null ? record : record + ", " + response,
            "global::System.Threading.Tasks.ValueTask" + (response is null ? "" : $"<{response}>"),
            (parameter, !message.IsQuery && response is not null ? "CommandResponse" : kind),
            new(
                message.HasResult ? $"return {response}.From(outcome);"
                    : response is null ? "_ = outcome.Value;" : "return outcome.Value;",
                response is null ? null
                    : message.HasResult ? response : model.Shape.RuntimeValue));
    }
}
