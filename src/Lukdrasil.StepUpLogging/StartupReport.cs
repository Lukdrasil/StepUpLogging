using System.Reflection;
using Microsoft.Extensions.Configuration;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// What the library writes once at startup through the bypass logger: one Information line with the effective
/// configuration, the root cutoffs included (ADR 0049), unless <see cref="StepUpLoggingOptions.WriteStartupSummary"/>
/// is false, a Warning when the options come from the deprecated <c>SerilogStepUp</c> section or when that section is
/// ignored because <c>StepUp</c> is set, a Warning for each key under the options section that binds to nothing, for each option set to a value
/// that has no effect and for each <c>Serilog:MinimumLevel:Override</c> entry that hides events the library would
/// export (ADR 0047), a Warning for each <c>Serilog:WriteTo</c> or <c>Serilog:AuditTo</c> Console or OpenTelemetry entry,
/// also one nested in the <c>Args:configure</c> list of any entry, that duplicates the library's console output or OTLP
/// log export, a Warning when a level cannot raise verbosity (ADR 0007 warn-not-fail), and in Diagnostic mode a
/// Warning with its window.
/// </summary>
internal static class StartupReport
{
    internal const string SummaryTemplate =
        "StepUp logging: Mode {Mode:l}, BaseLevel {BaseLevel:l}, StepUpLevel {StepUpLevel:l} for {DurationSeconds} s; outputs {Outputs:l}; framework defaults {FrameworkCategoryDefaults:l}; root cutoffs {RootCutoffs:l}; client IP logs {ClientIpLogging:l}, on client error {ClientIpLoggingOnClientError:l}, audit {ClientIpAudit:l}; sensitive query parameters {SensitiveQueryParameters:l}; request summary {RequestSummary:l}";

    internal const string LegacySectionTemplate = "The configuration section SerilogStepUp is deprecated: rename it to StepUp, and the environment variables SerilogStepUp__* to StepUp__*.";

    internal const string LegacySectionIgnoredTemplate = "The configuration section SerilogStepUp is ignored because StepUp is set: move its keys to StepUp (environment variables StepUp__*) and remove SerilogStepUp.";

    internal const string UnknownKeyTemplate = "Unknown configuration key {Key:l} is ignored; see the StepUpLoggingOptions properties for valid keys.";

    internal const string UnusedOptionTemplate = "{Option:l} has no effect: {Reason:l}";

    internal const string SerilogOverrideTemplate = "{Key:l} is {Level:l}: the category's events below that level are dropped before the step-up, the pre-error buffer and the trigger see them. {Advice:l}";

    internal const string DuplicateOutputTemplate = "{Key:l} duplicates the library's {Output:l} ({Option:l} is true): every event it receives is written twice. Remove the entry or set the option to false.";

    private const string UseFloorAdvice = "Use CategoryFloors instead.";

    private const string AboveFloorAdvice = "A CategoryFloors entry cannot go above Warning, so keep the override only if the category's errors must not be logged.";

    private static readonly HashSet<string> OptionNames = typeof(StepUpLoggingOptions)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => p.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Option, string Reason, Func<StepUpLoggingOptions, bool> Applies)[] UnusedOptionRules =
    [
        (nameof(StepUpLoggingOptions.ConsoleFormat), "EnableConsoleLogging is false",
            opts => opts.ConsoleFormat != ConsoleLogFormat.Json && !opts.EnableConsoleLogging),
        (nameof(StepUpLoggingOptions.RedactLogEventProperties), "RedactionRegexes is empty",
            opts => opts.RedactLogEventProperties && StepUpSettings.NonBlank(opts.RedactionRegexes).Length == 0),
        (nameof(StepUpLoggingOptions.RequestSummaryDetail), "AlwaysLogRequestSummary and AlwaysLogOutboundRequestSummary are false",
            opts => opts.RequestSummaryDetail != RequestSummaryDetail.Full && !opts.AlwaysLogRequestSummary && !opts.AlwaysLogOutboundRequestSummary),
        (nameof(StepUpLoggingOptions.RequestSummaryOnError), "AlwaysLogRequestSummary is false",
            opts => opts.RequestSummaryOnError != RequestSummaryOnErrorMode.Keep && !opts.AlwaysLogRequestSummary),
    ];

    internal static void Write(Serilog.ILogger logger, StepUpSettings settings, OptionsSection section, IConfiguration appConfig, string? logFilePath, StepUpLoggingController controller)
    {
        var opts = settings.Options;
        if (opts.WriteStartupSummary)
        {
            logger.Information(SummaryTemplate,
                opts.Mode.ToString(), opts.BaseLevel, opts.StepUpLevel, opts.DurationSeconds, Outputs(opts, logFilePath),
                opts.FrameworkCategoryDefaults.ToString(), RootCutoffsText(controller), opts.ClientIpLogging.ToString(), opts.ClientIpLoggingOnClientError.ToString(), opts.ClientIpAudit.ToString(), SensitiveQueryParametersText(settings), RequestSummaryText(opts));
        }

        if (section.Legacy is LegacySectionUse.InUse)
        {
            logger.Warning(LegacySectionTemplate);
        }
        else if (section.Legacy is LegacySectionUse.Ignored)
        {
            logger.Warning(LegacySectionIgnoredTemplate);
        }

        foreach (var key in UnknownKeys(section.Section))
        {
            logger.Warning(UnknownKeyTemplate, key);
        }

        foreach (var (option, reason) in UnusedOptions(settings))
        {
            logger.Warning(UnusedOptionTemplate, option, reason);
        }

        foreach (var (key, level) in HidingOverrides(appConfig, settings))
        {
            logger.Warning(SerilogOverrideTemplate, key, level.ToString(), level > LogEventLevel.Warning ? AboveFloorAdvice : UseFloorAdvice);
        }

        foreach (var (key, output, option) in DuplicateOutputs(appConfig, opts))
        {
            logger.Warning(DuplicateOutputTemplate, key, output, option);
        }

        WriteLevelWarnings(logger, settings, controller.DiagnosticExpiresAt);
    }

    // A Serilog:WriteTo or Serilog:AuditTo entry, by its Name or as a plain sink name, that writes where a library
    // output already does, also inside the Args:configure list of any entry.
    private static IEnumerable<(string Key, string Output, string Option)> DuplicateOutputs(IConfiguration appConfig, StepUpLoggingOptions opts)
        => DuplicateOutputs(appConfig.GetSection(StepUpPipeline.WriteToSection), opts)
            .Concat(DuplicateOutputs(appConfig.GetSection(StepUpPipeline.AuditToSection), opts));

    private static IEnumerable<(string Key, string Output, string Option)> DuplicateOutputs(IConfigurationSection sinks, StepUpLoggingOptions opts)
    {
        foreach (var entry in sinks.GetChildren())
        {
            foreach (var nested in DuplicateOutputs(entry.GetSection("Args:configure"), opts))
            {
                yield return nested;
            }

            var sink = entry["Name"] ?? entry.Value;
            if (opts.EnableConsoleLogging && string.Equals(sink, "Console", StringComparison.OrdinalIgnoreCase))
            {
                yield return (entry.Path, "console output", nameof(StepUpLoggingOptions.EnableConsoleLogging));
            }
            else if (opts.EnableOtlpExporter && string.Equals(sink, "OpenTelemetry", StringComparison.OrdinalIgnoreCase))
            {
                yield return (entry.Path, "OTLP log export", nameof(StepUpLoggingOptions.EnableOtlpExporter));
            }
        }
    }

    // A StepUpLevel or DiagnosticLevel not strictly more verbose than BaseLevel (numerically >= it, since a more
    // verbose level is a lower LogEventLevel) cannot raise verbosity. AlwaysOn and Disabled ignore the ordering.
    private static void WriteLevelWarnings(Serilog.ILogger logger, StepUpSettings settings, DateTimeOffset diagnosticExpiresAt)
    {
        if (settings.Mode is StepUpMode.Auto or StepUpMode.Diagnostic && settings.StepUpLevel >= settings.BaseLevel)
        {
            logger.Warning(
                "StepUpLevel {StepUpLevel} is not more verbose than BaseLevel {BaseLevel}; step-up cannot increase verbosity in {Mode:l} mode.",
                settings.StepUpLevel, settings.BaseLevel, settings.Mode.ToString());
        }

        if (settings.Mode is not StepUpMode.Diagnostic)
        {
            return;
        }

        if (settings.DiagnosticLevel >= settings.BaseLevel)
        {
            logger.Warning(
                "DiagnosticLevel {DiagnosticLevel} is not more verbose than BaseLevel {BaseLevel}; Diagnostic mode cannot increase verbosity.",
                settings.DiagnosticLevel, settings.BaseLevel);
        }

        logger.Warning(
            "StepUp Diagnostic mode active at {DiagnosticLevel} for {DurationMinutes} min until {ExpiresAt}",
            settings.DiagnosticLevel, settings.Options.DiagnosticDurationMinutes, diagnosticExpiresAt);
    }

    internal static IEnumerable<string> UnknownKeys(IConfigurationSection section)
        => section.GetChildren().Where(c => !OptionNames.Contains(c.Key)).Select(c => c.Path);

    // An override hides nothing unless it is above the most verbose level the library can export at: BaseLevel,
    // StepUpLevel (also the buffer's level) or the level the switch starts at, which is DiagnosticLevel in Diagnostic.
    private static IEnumerable<(string Key, LogEventLevel Level)> HidingOverrides(IConfiguration appConfig, StepUpSettings settings)
    {
        var mostVerbose = new[] { settings.BaseLevel, settings.StepUpLevel, settings.InitialLevel }.Min();
        foreach (var entry in appConfig.GetSection(StepUpPipeline.OverrideSection).GetChildren())
        {
            if (OverrideLevel(appConfig, entry.Value) is { } level && level > mostVerbose)
            {
                yield return (entry.Path, level);
            }
        }
    }

    // An override is a level or the name of a switch under Serilog:LevelSwitches, where the leading $ is optional.
    private static LogEventLevel? OverrideLevel(IConfiguration appConfig, string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (Enum.TryParse<LogEventLevel>(value, ignoreCase: true, out var level)) return level;

        var switches = appConfig.GetSection(StepUpPipeline.LevelSwitchesSection);
        var initial = switches[value] ?? switches[value.TrimStart('$')];
        return Enum.TryParse(initial, ignoreCase: true, out level) ? level : null;
    }

    private static IEnumerable<(string Option, string Reason)> UnusedOptions(StepUpSettings settings)
        => UnusedOptionRules.Where(rule => rule.Applies(settings.Options)).Select(rule => (rule.Option, rule.Reason))
            .Concat(SensitiveVisibleOutboundHeaders(settings));

    private static IEnumerable<(string Option, string Reason)> SensitiveVisibleOutboundHeaders(StepUpSettings settings)
        => settings.VisibleOutboundHeaders.Where(settings.OutboundSensitiveHeaders.Contains).Select(header =>
            ($"{VisibleOutboundOption(settings.Options, header)} entry {header}", "it is a sensitive header, so it stays masked"));

    private static string VisibleOutboundOption(StepUpLoggingOptions opts, string header)
        => (opts.AdditionalVisibleOutboundHeaders ?? []).Contains(header, StringComparer.OrdinalIgnoreCase)
            ? nameof(StepUpLoggingOptions.AdditionalVisibleOutboundHeaders)
            : nameof(StepUpLoggingOptions.VisibleOutboundHeaders);

    private static string RootCutoffsText(StepUpLoggingController controller)
        => controller.RootCutoffs.Length == 0
            ? "none"
            : string.Join(", ", controller.RootCutoffs.Select(c => $"{c.Cutoff.Prefix} {c.Cutoff.Level}"));

    private static string SensitiveQueryParametersText(StepUpSettings settings)
        => settings.SensitiveQueryParameters.Count == 0 ? "none" : string.Join(", ", settings.SensitiveQueryParameters.Order(StringComparer.OrdinalIgnoreCase));

    private static string RequestSummaryText(StepUpLoggingOptions opts)
        => (opts.AlwaysLogRequestSummary, opts.AlwaysLogOutboundRequestSummary) switch
        {
            (false, false) => "off",
            (true, false) => $"inbound at {opts.RequestSummaryLevel}, {opts.RequestSummaryDetail}{OnErrorText(opts)}",
            (false, true) => $"outbound at {opts.RequestSummaryLevel}, {opts.RequestSummaryDetail}",
            (true, true) => $"inbound and outbound at {opts.RequestSummaryLevel}, {opts.RequestSummaryDetail}{OnErrorText(opts)}",
        };

    private static string OnErrorText(StepUpLoggingOptions opts)
        => opts.RequestSummaryOnError == RequestSummaryOnErrorMode.Omit ? ", omitted on error" : string.Empty;

    private static string Outputs(StepUpLoggingOptions opts, string? logFilePath)
    {
        List<string> outputs = [];
        if (opts.EnableOtlpExporter)
        {
            outputs.Add($"OTLP {OtlpEndpoint(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"))}");
        }

        if (opts.EnableConsoleLogging)
        {
            outputs.Add($"Console {opts.ConsoleFormat}");
        }

        if (!string.IsNullOrWhiteSpace(logFilePath))
        {
            outputs.Add($"File {logFilePath}");
        }

        return outputs.Count == 0 ? "none" : string.Join(", ", outputs);
    }

    // Scheme, host and port only, so credentials or a token in the URI never reach the log.
    internal static string OtlpEndpoint(string? endpoint)
        => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}" : "default localhost";
}
