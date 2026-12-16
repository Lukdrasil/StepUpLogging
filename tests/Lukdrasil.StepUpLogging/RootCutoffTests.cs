using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DiagnosticHost = Lukdrasil.StepUpLogging.Tests.DiagnosticModeTests.DiagnosticHost;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// ADR 0049: a framework default not kept in the pre-error buffer is cut on the root, so <c>ILogger.IsEnabled</c> is
/// false below its floor, while what is exported, held or triggered does not change.
/// </summary>
public class RootCutoffTests
{
    private const string HttpClientHandler = "System.Net.Http.HttpClient.Keycloak.ClientHandler";
    private const string OtherHttpClient = "System.Net.Http.HttpClient.Billing.ClientHandler";
    private const string Hosting = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string Cors = "Microsoft.AspNetCore.Cors.Infrastructure.CorsService";
    private const string Yarp = "Yarp.ReverseProxy.Forwarder.HttpForwarder";
    private const string AppCategory = "MyApp.Tokens";

    [Fact]
    public void FrameworkDefault_BelowItsFloor_IsNotEnabled()
    {
        using var run = Start();

        Assert.False(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Trace));
        Assert.False(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Information));
        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Warning));
        Assert.False(Logger(run, Hosting).IsEnabled(LogLevel.Information));
    }

    [Theory]
    [InlineData(Cors)]
    [InlineData(Yarp)]
    [InlineData(AppCategory)]
    public void KeptInBufferDefaultsAndApplicationCategories_AreNotCut(string category)
    {
        using var run = Start();

        Assert.True(Logger(run, category).IsEnabled(LogLevel.Trace));
    }

    [Fact]
    public void UserSerilogOverride_ForTheSameKey_ReplacesTheCutoff()
    {
        using var run = Start([], ("Serilog:MinimumLevel:Override:System.Net.Http.HttpClient", "Debug"));

        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Debug));
        Assert.False(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Trace));
    }

    [Fact]
    public void UserSerilogOverride_AboveTheCutoff_KeepsHostingWarningsDropped()
    {
        using var run = Start([], ("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Error"));

        Assert.False(Logger(run, Hosting).IsEnabled(LogLevel.Warning));
        Assert.True(Logger(run, Hosting).IsEnabled(LogLevel.Error));
    }

    [Fact]
    public void UserSerilogOverride_AboveTheCutoff_StillGovernsInDiagnosticMode()
    {
        using var run = Start([("Mode", "Diagnostic"), ("DiagnosticLevel", "Verbose")], ("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Error"));

        Assert.True(run.Controller.IsDiagnosticActive);
        Assert.False(Logger(run, Hosting).IsEnabled(LogLevel.Information));
    }

    [Theory]
    [InlineData("System.Net.Http.HttpClient")]
    [InlineData("System.Net.Http.HttpClient.Keycloak")]
    public void UserFloorBelowAUserSerilogOverride_GetsNoCarveOutThatBeatsIt(string overrideKey)
    {
        using var run = Start(
            [("CategoryFloors:System.Net.Http.HttpClient.Keycloak.ClientHandler", "Debug")],
            ("Serilog:MinimumLevel:Override:" + overrideKey, "Warning"));

        Assert.False(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Information));
        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Warning));
    }

    [Fact]
    public void UserSerilogOverride_BelowTheCutoff_KeepsTheCutoffForTheRestOfThePrefix()
    {
        using var run = Start([], ("Serilog:MinimumLevel:Override:System.Net.Http.HttpClient.Keycloak", "Debug"));

        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Debug));
        Assert.False(Logger(run, OtherHttpClient).IsEnabled(LogLevel.Information));
    }

    [Fact]
    public void ConfigureHook_RegistersNoRootCutoffs_SoTheConsumerRootSinkSeesFrameworkEvents()
    {
        var consumer = new CollectingSink();
        using var run = DiagnosticHost.Start([("Mode", "Auto")], registerFakeTime: false,
            builder => builder.AddStepUpLogging((_, lc) => lc.WriteTo.Sink(consumer)));

        Logger(run, Hosting).LogInformation("RC_HOSTING_INFO");

        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Trace));
        Assert.Single(consumer.Events, e => e.MessageTemplate.Text == "RC_HOSTING_INFO");
    }

    [Fact]
    public void UserFloorBelowTheDefault_StillReachesThePolicy_WhileTheRestOfThePrefixIsCut()
    {
        using var run = Start([("CategoryFloors:System.Net.Http.HttpClient.Keycloak", "Debug"), ("StepUpLevel", "Debug")]);
        TestHosts.StepUp(run.Controller);

        Logger(run, HttpClientHandler).LogDebug("RC_KEYCLOAK_DEBUG");

        Assert.True(Logger(run, HttpClientHandler).IsEnabled(LogLevel.Trace));
        Assert.False(Logger(run, OtherHttpClient).IsEnabled(LogLevel.Information));
        Assert.Equal(1, run.Count("RC_KEYCLOAK_DEBUG"));
    }

    [Fact]
    public void CutFrameworkWarningAndError_AreExported_AndTheErrorTriggers()
    {
        using var run = Start();

        Logger(run, HttpClientHandler).LogWarning("RC_HTTPCLIENT_WARN");
        Logger(run, HttpClientHandler).LogError("RC_HTTPCLIENT_ERR");

        Assert.True(SpinWait.SpinUntil(() => run.Controller.IsSteppedUp, 2000));
        Assert.Equal(1, run.Count("RC_HTTPCLIENT_WARN"));
        Assert.Equal(1, run.Count("RC_HTTPCLIENT_ERR"));
    }

    private static ILogger Logger(DiagnosticHost run, string category)
        => run.Host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    private static DiagnosticHost Start((string Key, string Value)[]? stepUp = null, params (string Key, string Value)[] appSettings)
        => DiagnosticHost.Start([("Mode", "Auto"), .. stepUp ?? []], registerFakeTime: false, builder =>
        {
            builder.Configuration.AddInMemoryCollection(appSettings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)));
            builder.AddStepUpLogging();
        });
}
