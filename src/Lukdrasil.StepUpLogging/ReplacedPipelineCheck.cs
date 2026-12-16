using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Stops host startup when an <c>AddSerilog</c> or <c>UseSerilog</c> registered after <c>AddStepUpLogging</c>
/// replaced the StepUp pipeline, in every host type. <c>UseStepUpRequestLogging</c> runs the same check earlier in
/// web apps. A host that is built but never started runs no hosted service, so it is not checked.
/// </summary>
internal sealed class ReplacedPipelineCheck(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ThrowIfReplaced(services);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Throws when the StepUp pipeline was not built.</summary>
    internal static void ThrowIfReplaced(IServiceProvider services)
    {
        // Resolving the logger factory builds the logger; only the StepUp pipeline attaches the controller's bypass logger.
        services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>();
        if (!services.GetRequiredService<StepUpLoggingController>().HasBypassLogger)
        {
            throw new InvalidOperationException(
                "The StepUp logging pipeline was not built. Another AddSerilog or UseSerilog registered after " +
                "AddStepUpLogging replaced the logging pipeline, so no StepUp output, step-up or startup report runs. " +
                "Remove that registration, or call AddStepUpLogging last.");
        }
    }
}
