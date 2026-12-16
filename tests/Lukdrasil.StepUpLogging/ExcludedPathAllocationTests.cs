using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Pins what a request on an excluded path costs through <c>UseStepUpRequestLogging()</c> when its Verbose completion
/// event is dropped: the middleware collects no headers, addresses, token ids or route values for it.
/// </summary>
public class ExcludedPathAllocationTests
{
    private const int HeaderCount = 32;
    private const long MaxBytesPerExcludedRequest = 2048;

    private static IHost BuildHost()
    {
        var builder = TestHosts.NewBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:RedactionRegexes:0"] = "token=[^&]+",
        });
        builder.AddStepUpLogging();
        return builder.Build();
    }

    private static DefaultHttpContext HealthRequest()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/health";
        context.Request.QueryString = new QueryString("?probe=1&token=abc");
        context.Request.RouteValues = new RouteValueDictionary { ["probe"] = "liveness" };
        context.Request.Headers.UserAgent = "kube-probe/1.31";
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.7, 10.0.0.1";
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        for (var i = 0; i < HeaderCount; i++)
        {
            context.Request.Headers[$"X-Custom-{i}"] = $"custom value {i}";
        }

        return context;
    }

    private static long AllocatedBytesOfSecondRun(Func<Task> run)
    {
        run().GetAwaiter().GetResult();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var pending = run();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(pending.IsCompletedSuccessfully, "the request did not complete synchronously, so its bytes were not all counted");
        return allocated;
    }

    [Fact]
    public void ExcludedPathRequest_CompletionEventDropped_AllocatesUnderTheBound()
    {
        using var host = BuildHost();
        var app = new ApplicationBuilder(host.Services);
        app.UseStepUpRequestLogging();
        app.Run(_ => Task.CompletedTask);
        var pipeline = app.Build();
        var context = HealthRequest();

        var allocated = AllocatedBytesOfSecondRun(() => pipeline(context));

        Assert.True(
            allocated < MaxBytesPerExcludedRequest,
            $"{allocated} B per excluded-path request, expected under {MaxBytesPerExcludedRequest} B");
    }
}
