using Microsoft.Extensions.Hosting;

namespace Mocha;

/// <summary>
/// Identifies an <see cref="IHostedService"/> that runs the messaging runtime or one of its workers.
/// </summary>
public interface IMessagingHostedService : IHostedService;
