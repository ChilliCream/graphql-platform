namespace Mocha;

/// <summary>
/// A consume context that presents another one, such as the context of one message of a batch.
/// </summary>
internal interface IConsumeContextWrapper
{
    /// <summary>
    /// The context that is presented.
    /// </summary>
    IConsumeContext Inner { get; }
}
