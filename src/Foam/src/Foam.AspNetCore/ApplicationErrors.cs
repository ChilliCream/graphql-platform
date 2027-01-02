using System.Runtime.CompilerServices;
using Microsoft.Extensions.Hosting;

namespace Foam.AspNetCore;

internal sealed class ApplicationErrors
{
    private static readonly ConditionalWeakTable<IHostApplicationLifetime, ApplicationErrors> s_applications = [];

    public List<ErrorMapping> Mappings { get; } = [];

    public bool HasDeclaredErrors { get; set; }

    public bool PipelineHookInstalled { get; set; }

    public bool StartedHookInstalled { get; set; }

    public bool Checked { get; set; }

    public static ApplicationErrors For(IHostApplicationLifetime lifetime)
        => s_applications.GetValue(lifetime, static _ => new ApplicationErrors());
}
