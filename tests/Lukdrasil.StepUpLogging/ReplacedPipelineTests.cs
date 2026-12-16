using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Lukdrasil.StepUpLogging.Tests;

public class ReplacedPipelineTests : IDisposable
{
    private readonly ILogger _previousLogger = Log.Logger;

    public void Dispose() => Log.Logger = _previousLogger;

    public enum Foreign { ServicesAddSerilog, HostUseSerilog }

    public enum Correct { Default, ConfigureHook, SetStaticLoggerTrue, SetStaticLoggerFalse, SecondAddStepUpLogging, ForeignAddSerilogBefore }

    [Theory]
    [InlineData(Foreign.ServicesAddSerilog)]
    [InlineData(Foreign.HostUseSerilog)]
    public async Task SerilogRegisteredAfterAddStepUpLogging_UseStepUpRequestLoggingThrows(Foreign foreign)
    {
        var builder = NewBuilder();
        builder.AddStepUpLogging();
        if (foreign == Foreign.ServicesAddSerilog)
        {
            builder.Services.AddSerilog((_, lc) => lc.MinimumLevel.Information());
        }
        else
        {
            builder.Host.UseSerilog((_, lc) => lc.MinimumLevel.Information());
        }

        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.UseStepUpRequestLogging());
        Assert.Contains("AddSerilog", error.Message, StringComparison.Ordinal);
        Assert.Contains("UseSerilog", error.Message, StringComparison.Ordinal);
        Assert.Contains("call AddStepUpLogging last", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Correct.Default)]
    [InlineData(Correct.ConfigureHook)]
    [InlineData(Correct.SetStaticLoggerTrue)]
    [InlineData(Correct.SetStaticLoggerFalse)]
    [InlineData(Correct.SecondAddStepUpLogging)]
    [InlineData(Correct.ForeignAddSerilogBefore)]
    public async Task StepUpPipelineBuilt_UseStepUpRequestLoggingDoesNotThrow(Correct setup)
    {
        var builder = NewBuilder();
        switch (setup)
        {
            case Correct.ConfigureHook:
                builder.AddStepUpLogging((_, _) => { });
                break;
            case Correct.SetStaticLoggerTrue:
            case Correct.SetStaticLoggerFalse:
                builder.AddStepUpLogging(o => o.SetStaticLogger = setup == Correct.SetStaticLoggerTrue);
                break;
            case Correct.SecondAddStepUpLogging:
                builder.AddStepUpLogging();
                builder.AddStepUpLogging(o => o.DurationSeconds = 7);
                break;
            case Correct.ForeignAddSerilogBefore:
                builder.Services.AddSerilog((_, lc) => lc.MinimumLevel.Information());
                builder.AddStepUpLogging();
                break;
            default:
                builder.AddStepUpLogging();
                break;
        }

        await using var app = builder.Build();

        app.UseStepUpRequestLogging();
    }

    private static WebApplicationBuilder NewBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnableConsoleLogging"] = "false",
        });
        return builder;
    }
}
