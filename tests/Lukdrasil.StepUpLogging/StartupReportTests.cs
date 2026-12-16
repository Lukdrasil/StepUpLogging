using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Serilog.Events;
using Serilog.Parsing;
using DiagnosticHost = Lukdrasil.StepUpLogging.Tests.DiagnosticModeTests.DiagnosticHost;

namespace Lukdrasil.StepUpLogging.Tests;

public class StartupReportTests
{
    [Fact]
    public void Start_WritesOneInformationSummaryOfTheEffectiveConfiguration()
    {
        using var run = Start();

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.Equal(LogEventLevel.Information, summary.Level);
        var text = summary.RenderMessage();
        Assert.Contains("Mode Auto", text, StringComparison.Ordinal);
        Assert.Contains("BaseLevel Warning", text, StringComparison.Ordinal);
        Assert.Contains("StepUpLevel Information for 300 s", text, StringComparison.Ordinal);
        Assert.Contains("framework defaults Recommended", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_NamesTheRootCutoffsInEffect()
    {
        using var run = Start(("CategoryFloors:Polly.Retry", "Debug"));

        var text = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate)).RenderMessage();
        Assert.Contains("; root cutoffs Microsoft.AspNetCore.Hosting.Diagnostics Warning, Microsoft.AspNetCore.Routing Warning,", text, StringComparison.Ordinal);
        Assert.Contains(", Polly Warning, Polly.Retry Verbose, ", text, StringComparison.Ordinal);
        Assert.Contains(", Npgsql.Command Warning; ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_LeavesOutTheCutoffsAUserSerilogOverrideReplaces()
    {
        using var run = StartWithSerilog([], ("MinimumLevel:Override:Microsoft.AspNetCore", "Warning"));

        var text = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate)).RenderMessage();
        Assert.DoesNotContain("Microsoft.AspNetCore.", text, StringComparison.Ordinal);
        Assert.Contains("; root cutoffs System.Net.Http.HttpClient Warning, ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_WithTheConfigureHook_SaysNoRootCutoffs()
    {
        using var run = DiagnosticHost.Start([("Mode", "Auto")], registerFakeTime: false, builder => builder.AddStepUpLogging((_, _) => { }));

        var text = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate)).RenderMessage();
        Assert.Contains("; root cutoffs none; ", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FrameworkCategoryDefaults", "None")]
    [InlineData("Mode", "AlwaysOn")]
    public void Summary_WithoutRootCutoffs_SaysNone(string key, string value)
    {
        using var run = Start((key, value));

        var text = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate)).RenderMessage();
        Assert.Contains("; root cutoffs none; ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteStartupSummaryFalse_WritesNoSummary()
    {
        using var run = Start(("WriteStartupSummary", "false"));

        Assert.Empty(run.WithTemplate(StartupReport.SummaryTemplate));
    }

    [Fact]
    public void WriteStartupSummaryFalse_StillWarnsAnUnknownKey()
    {
        using var run = Start(("WriteStartupSummary", "false"), ("OtlpEndpoint", "http://collector:4317"));

        Assert.Single(run.WithTemplate(StartupReport.UnknownKeyTemplate));
    }

    [Fact]
    public void UnknownKey_IsWarnedByItsFullName()
    {
        using var run = Start(("OtlpEndpoint", "http://collector:4317"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.UnknownKeyTemplate));
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Contains("SerilogStepUp:OtlpEndpoint", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void KnownKeys_InAnyCaseAndWithChildren_AreNotWarned()
    {
        using var run = Start(("enableconsolelogging", "false"), ("CategoryFloors:MyApp", "Warning"), ("RedactionRegexes:0", "secret"));

        Assert.Empty(run.WithTemplate(StartupReport.UnknownKeyTemplate));
    }

    [Fact]
    public void ConsoleTextFormat_WithTheConsoleOff_IsWarnedAsUnused()
    {
        using var run = Start(("ConsoleFormat", "Text"));

        Assert.Contains(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("ConsoleFormat", StringComparison.Ordinal));
    }

    [Fact]
    public void RedactLogEventProperties_WithoutPatterns_IsWarnedAsUnused()
    {
        using var run = Start(("RedactLogEventProperties", "true"));

        Assert.Contains(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("RedactLogEventProperties", StringComparison.Ordinal));
    }

    [Fact]
    public void ConsoleTextFormat_WithTheConsoleOn_IsNotWarnedAsUnused()
    {
        using var run = Start(("EnableConsoleLogging", "true"), ("ConsoleFormat", "Text"));

        Assert.DoesNotContain(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("ConsoleFormat", StringComparison.Ordinal));
    }

    [Fact]
    public void RedactLogEventProperties_WithAPattern_IsNotWarnedAsUnused()
    {
        using var run = Start(("RedactLogEventProperties", "true"), ("RedactionRegexes:0", "secret"));

        Assert.DoesNotContain(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("RedactLogEventProperties", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("true", "false")]
    [InlineData("false", "true")]
    public void NotFullWithASummaryOn_IsNotWarnedAsUnused(string inbound, string outbound)
    {
        using var run = Start(("AlwaysLogRequestSummary", inbound), ("AlwaysLogOutboundRequestSummary", outbound), ("RequestSummaryDetail", "Compact"));

        Assert.DoesNotContain(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("RequestSummaryDetail", StringComparison.Ordinal));
    }

    [Fact]
    public void VisibleOutboundHeader_ThatIsSensitive_IsWarnedOnceAsStayingMasked()
    {
        using var run = Start(("VisibleOutboundHeaders:0", "User-Agent"), ("VisibleOutboundHeaders:1", "Authorization"), ("AdditionalVisibleOutboundHeaders:0", "authorization"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("uthorization", StringComparison.Ordinal));
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Contains("stays masked", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void AdditionalVisibleOutboundHeader_ThatIsAClientIpHeaderUnderOff_IsWarnedByItsOption()
    {
        using var run = Start(("AdditionalVisibleOutboundHeaders:0", "X-Forwarded-For"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("X-Forwarded-For", StringComparison.Ordinal));
        Assert.StartsWith("AdditionalVisibleOutboundHeaders", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void VisibleOutboundHeaders_WithoutASensitiveHeader_AreNotWarned()
    {
        using var run = Start(("AdditionalVisibleOutboundHeaders:0", "WWW-Authenticate"));

        Assert.DoesNotContain(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("VisibleOutboundHeaders", StringComparison.Ordinal));
    }

    [Fact]
    public void SerilogOverride_IsWarnedByCategoryAndLevel()
    {
        using var run = StartWithSerilog([], ("MinimumLevel:Override:Microsoft", "Warning"), ("MinimumLevel:Override:MyApp.Chatty", "Error"));

        var warnings = run.WithTemplate(StartupReport.SerilogOverrideTemplate);
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, w => Assert.Equal(LogEventLevel.Warning, w.Level));
        Assert.Contains(warnings, w => w.RenderMessage().Contains("Serilog:MinimumLevel:Override:Microsoft is Warning", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.RenderMessage().Contains("Serilog:MinimumLevel:Override:MyApp.Chatty is Error", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Warning", "Use CategoryFloors instead.")]
    [InlineData("Error", "A CategoryFloors entry cannot go above Warning")]
    [InlineData("Fatal", "A CategoryFloors entry cannot go above Warning")]
    public void SerilogOverride_AdviceIsAFloorOnlyWhereAFloorIsValid(string level, string advice)
    {
        using var run = StartWithSerilog([], ("MinimumLevel:Override:MyApp", level));

        Assert.Contains(advice, Assert.Single(run.WithTemplate(StartupReport.SerilogOverrideTemplate)).RenderMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Diagnostic", "Warning", "Information")]
    [InlineData("Disabled", "Debug", "Information")]
    public void SerilogOverride_AboveTheMostVerboseExportedLevel_IsWarned(string mode, string baseLevel, string level)
    {
        using var run = StartWithSerilog([("Mode", mode), ("BaseLevel", baseLevel)], ("MinimumLevel:Override:MyApp", level));

        Assert.Single(run.WithTemplate(StartupReport.SerilogOverrideTemplate));
    }

    [Fact]
    public void SerilogOverride_NamingALevelSwitch_IsWarnedAtTheSwitchLevel()
    {
        using var run = StartWithSerilog([], ("LevelSwitches:$chatty", "Fatal"), ("MinimumLevel:Override:MyApp", "$chatty"));

        Assert.Contains("Override:MyApp is Fatal", Assert.Single(run.WithTemplate(StartupReport.SerilogOverrideTemplate)).RenderMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MinimumLevel:Default", "Error")]
    [InlineData("MinimumLevel:Override:Microsoft", "Verbose")]
    [InlineData("MinimumLevel:Override:Microsoft", "Information")]
    public void SerilogLevel_ThatHidesNothingTheBufferHolds_IsNotWarned(string key, string level)
    {
        using var run = StartWithSerilog([], (key, level));

        Assert.Empty(run.WithTemplate(StartupReport.SerilogOverrideTemplate));
    }

    [Theory]
    [InlineData("WriteTo:1:Name", "Console")]
    [InlineData("WriteTo:1", "console")]
    public void ConsoleWriteTo_WithTheConsoleOn_IsWarnedAsADuplicate(string key, string name)
    {
        using var run = StartWithSerilog([("EnableConsoleLogging", "true")], (key, name));

        var warning = Assert.Single(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
        Assert.Equal("Serilog:WriteTo:1 duplicates the library's console output (EnableConsoleLogging is true): every event it receives is written twice. Remove the entry or set the option to false.", warning.RenderMessage());
    }

    [Fact]
    public void DuplicateOutputTemplate_NamesEachPropertyOnce_SoSerilogBindsEveryArgument()
    {
        var names = new MessageTemplateParser().Parse(StartupReport.DuplicateOutputTemplate).Tokens.OfType<PropertyToken>().Select(t => t.PropertyName).ToList();

        Assert.Equal(["Key", "Output", "Option"], names);
    }

    [Fact]
    public void OpenTelemetryWriteTo_WithOtlpExportOn_IsWarnedAsADuplicate()
    {
        using var run = StartWithSerilog([("EnableOtlpExporter", "true")], ("WriteTo:Otlp:Name", "OpenTelemetry"), ("WriteTo:Otlp:Args:endpoint", "http://127.0.0.1:1"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
        Assert.StartsWith("Serilog:WriteTo:Otlp duplicates the library's OTLP log export (EnableOtlpExporter is true)", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleInsideAsyncWriteTo_WithTheConsoleOn_IsWarnedWithItsFullKey()
    {
        using var run = StartWithSerilog([("EnableConsoleLogging", "true")], ("WriteTo:1:Name", "Async"), ("WriteTo:1:Args:configure:0:Name", "Console"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
        Assert.StartsWith("Serilog:WriteTo:1:Args:configure:0 duplicates the library's console output (EnableConsoleLogging is true)", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void OpenTelemetryNestedInTwoWrappers_WithOtlpExportOn_IsWarnedWithItsFullKey()
    {
        using var run = StartWithSerilog(
            [("EnableOtlpExporter", "true")],
            ("WriteTo:1:Name", "Async"),
            ("WriteTo:1:Args:configure:0:Name", "Async"),
            ("WriteTo:1:Args:configure:0:Args:configure:0:Name", "OpenTelemetry"),
            ("WriteTo:1:Args:configure:0:Args:configure:0:Args:endpoint", "http://127.0.0.1:1"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
        Assert.StartsWith("Serilog:WriteTo:1:Args:configure:0:Args:configure:0 duplicates the library's OTLP log export (EnableOtlpExporter is true)", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleUnderAuditTo_WithTheConsoleOn_IsWarnedWithItsFullKey()
    {
        using var run = StartWithSerilog([("EnableConsoleLogging", "true")], ("AuditTo:0:Name", "Console"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
        Assert.StartsWith("Serilog:AuditTo:0 duplicates the library's console output (EnableConsoleLogging is true)", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void NestedAndAuditToConsoleAndOpenTelemetry_WithBothLibraryOutputsOff_AreNotWarned()
    {
        using var run = StartWithSerilog(
            [("EnableConsoleLogging", "false")],
            ("WriteTo:1:Name", "Async"),
            ("WriteTo:1:Args:configure:0:Name", "Console"),
            ("WriteTo:1:Args:configure:1:Name", "OpenTelemetry"),
            ("WriteTo:1:Args:configure:1:Args:endpoint", "http://127.0.0.1:1"),
            ("AuditTo:0:Name", "Console"));

        Assert.Empty(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
    }

    [Fact]
    public void ConsoleAndOpenTelemetryWriteTo_WithBothLibraryOutputsOff_AreNotWarned()
    {
        using var run = StartWithSerilog([("EnableConsoleLogging", "false")], ("WriteTo:1:Name", "Console"), ("WriteTo:2:Name", "OpenTelemetry"), ("WriteTo:2:Args:endpoint", "http://127.0.0.1:1"));

        Assert.Empty(run.WithTemplate(StartupReport.DuplicateOutputTemplate));
    }

    [Fact]
    public void Summary_NamesTheConsoleAndTheLogFileAsOutputs()
    {
        var logFile = Path.Combine(Path.GetTempPath(), $"stepup-report-{Guid.NewGuid():N}.log");
        try
        {
            using (var run = DiagnosticHost.Start(
                [("Mode", "Auto"), ("EnableConsoleLogging", "true"), ("ConsoleFormat", "Text")],
                registerFakeTime: false,
                builder => builder.AddStepUpLogging(logFilePath: logFile)))
            {
                var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
                Assert.Contains($"; outputs Console Text, File {logFile}; ", summary.RenderMessage(), StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileNameWithoutExtension(logFile) + "*"))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void DefaultConfiguration_WarnsNothing()
    {
        using var run = Start();

        Assert.DoesNotContain(run.Events(), e => e.Level >= LogEventLevel.Warning);
    }

    [Theory]
    [InlineData("true", "true", "Compact", "request summary inbound and outbound at Information, Compact")]
    [InlineData("true", "false", "Full", "request summary inbound at Information, Full")]
    [InlineData("false", "true", "Full", "request summary outbound at Information, Full")]
    public void Summary_NamesDirectionsLevelAndDetail(string inbound, string outbound, string detail, string expected)
    {
        using var run = Start(("AlwaysLogRequestSummary", inbound), ("AlwaysLogOutboundRequestSummary", outbound), ("RequestSummaryDetail", detail));

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.EndsWith(expected, summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("true", "request summary inbound and outbound at Information, Full, omitted on error")]
    [InlineData("false", "request summary outbound at Information, Full")]
    public void Summary_NamesAnOmittedInboundSummaryOnError(string inbound, string expected)
    {
        using var run = Start(("AlwaysLogRequestSummary", inbound), ("AlwaysLogOutboundRequestSummary", "true"), ("RequestSummaryOnError", "Omit"));

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.EndsWith(expected, summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false", true)]
    [InlineData("true", false)]
    public void OmitOnError_WarnsUnusedOnlyWithoutTheInboundSummary(string inbound, bool warned)
    {
        using var run = Start(("AlwaysLogRequestSummary", inbound), ("RequestSummaryOnError", "Omit"));

        Assert.Equal(warned, run.WithTemplate(StartupReport.UnusedOptionTemplate).Any(e => e.RenderMessage().Contains("RequestSummaryOnError", StringComparison.Ordinal)));
    }

    [Fact]
    public void Summary_NamesTheClientIpModes()
    {
        using var run = Start(("ClientIpLogging", "Prefix"), ("ClientIpLoggingOnClientError", "Off"), ("ClientIpAudit", "Full"));

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.Contains("client IP logs Prefix, on client error Off, audit Full", summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_NamesTheBuiltInSensitiveQueryParameters()
    {
        using var run = Start();

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.Contains(
            "; sensitive query parameters password, passwd, pwd, secret, client_secret, token, access_token, refresh_token, id_token, api_key, apikey, code, sig, signature, X-Amz-Signature, X-Amz-Credential, X-Amz-Security-Token; ",
            summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_NamesTheReplacedAndAddedSensitiveQueryParameters()
    {
        using var run = Start(("SensitiveQueryParameters:0", "password"), ("AdditionalSensitiveQueryParameters:0", "otp"));

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.Contains("; sensitive query parameters password, otp; ", summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_BothOff_SaysOff()
    {
        using var run = Start();

        var summary = Assert.Single(run.WithTemplate(StartupReport.SummaryTemplate));
        Assert.EndsWith("request summary off", summary.RenderMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Compact")]
    [InlineData("Minimal")]
    public void NotFullWithBothSummariesOff_WarnsUnused(string detail)
    {
        using var run = Start(("RequestSummaryDetail", detail));

        Assert.Contains(run.WithTemplate(StartupReport.UnusedOptionTemplate), e => e.RenderMessage().Contains("RequestSummaryDetail", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://collector:4317", "http://collector:4317")]
    [InlineData("https://user:secret@collector:4318/v1/logs?token=abc", "https://collector:4318")]
    [InlineData(null, "default localhost")]
    public void OtlpEndpoint_IsReportedWithoutCredentialsPathOrQuery(string? endpoint, string expected)
    {
        Assert.Equal(expected, StartupReport.OtlpEndpoint(endpoint));
    }

    private static DiagnosticHost Start(params (string Key, string Value)[] overrides)
        => DiagnosticHost.Start([("Mode", "Auto"), .. overrides], registerFakeTime: false);

    private static DiagnosticHost StartWithSerilog((string Key, string Value)[] stepUp, params (string Key, string Value)[] serilog)
        => DiagnosticHost.Start([("Mode", "Auto"), .. stepUp], registerFakeTime: false, builder =>
        {
            builder.Configuration.AddInMemoryCollection(serilog.Select(s => KeyValuePair.Create("Serilog:" + s.Key, (string?)s.Value)));
            builder.AddStepUpLogging();
        });
}
