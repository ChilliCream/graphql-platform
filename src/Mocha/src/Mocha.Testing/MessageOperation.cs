namespace Mocha.Testing;

/// <summary>
/// Identifies the operation used to dispatch a message.
/// </summary>
public enum MessageOperation
{
    /// <summary>Published to subscribers.</summary>
    Publish,

    /// <summary>Sent to a receiver.</summary>
    Send,

    /// <summary>Requested a response or acknowledgement.</summary>
    Request,

    /// <summary>Replied to a request.</summary>
    Reply,

    /// <summary>Scheduled a publication.</summary>
    SchedulePublish,

    /// <summary>Scheduled a send.</summary>
    ScheduleSend
}
