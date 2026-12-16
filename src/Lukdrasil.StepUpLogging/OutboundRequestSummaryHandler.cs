using System.Diagnostics;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Writes one outbound request summary per call through an <c>IHttpClientFactory</c> client (ADR 0032 D4), after the
/// call ends or fails. A failed call is rethrown unchanged; writing the summary never fails the call.
/// </summary>
internal sealed class OutboundRequestSummaryHandler(string clientName, RequestSummaryWriter summaries) : DelegatingHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => ObserveAsync(request, cancellationToken, synchronous: false);

    /// <inheritdoc />
    /// <remarks>With <c>synchronous</c> set <see cref="ObserveAsync"/> awaits nothing, so this never blocks on a task.</remarks>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => ObserveAsync(request, cancellationToken, synchronous: true).GetAwaiter().GetResult();

    private async Task<HttpResponseMessage> ObserveAsync(HttpRequestMessage request, CancellationToken cancellationToken, bool synchronous)
    {
        var start = Stopwatch.GetTimestamp();
        HttpResponseMessage? response = null;
        Exception? failure = null;
        try
        {
            response = synchronous
                ? base.Send(request, cancellationToken)
                : await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response;
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            summaries.WriteOutbound(clientName, request, response, failure, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
