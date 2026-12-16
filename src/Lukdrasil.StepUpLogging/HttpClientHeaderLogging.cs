using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// The only class that touches <see cref="HttpClientFactoryOptions"/> (ADR 0048). Registered as a client default, so it
/// runs before a client's own <c>RedactLoggedHeaders</c>, which replaces it (D2). It masks the value of every header
/// that is not in <see cref="StepUpSettings.VisibleOutboundHeaders"/> (D1), except for the library's own clients, which
/// keep .NET's mask-everything default (D4). A post-configure step then masks every header in
/// <see cref="StepUpSettings.OutboundSensitiveHeaders"/> on every client, whatever predicate the client chose (D2, D3).
/// </summary>
internal sealed class HttpClientHeaderLogging(StepUpSettings settings)
    : IConfigureNamedOptions<HttpClientFactoryOptions>, IPostConfigureOptions<HttpClientFactoryOptions>
{
    /// <inheritdoc />
    public void Configure(string? name, HttpClientFactoryOptions options)
    {
        if (!OutboundRequestSummaryFilter.IsExcluded(name))
        {
            options.ShouldRedactHeaderValue = header => !settings.VisibleOutboundHeaders.Contains(header);
        }
    }

    /// <inheritdoc />
    public void Configure(HttpClientFactoryOptions options) => Configure(Options.DefaultName, options);

    /// <inheritdoc />
    public void PostConfigure(string? name, HttpClientFactoryOptions options)
    {
        var inner = options.ShouldRedactHeaderValue;
        options.ShouldRedactHeaderValue = header => settings.OutboundSensitiveHeaders.Contains(header) || inner(header);
    }
}
