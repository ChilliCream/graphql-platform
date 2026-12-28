namespace Mocha;

/// <summary>
/// Describes whether a registered failure check can match a consumer's declared response type.
/// </summary>
internal interface IFailureCheckConsumer
{
    bool CanCheckResponse { get; }
}
