using System.Collections.Frozen;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// The <see cref="StepUpLoggingOptions"/> resolved once from <c>IOptions&lt;StepUpLoggingOptions&gt;</c>, after binding,
/// defaults and validation (ADR 0007): typed levels, durations, the <see cref="CategoryPolicy"/>, the excluded
/// request paths and the sensitive headers. It is the only reader of the options at runtime; every module reads these
/// instead of interpreting the raw options again.
/// </summary>
internal sealed class StepUpSettings
{
    private static readonly string[] BuiltInSensitiveHeaders =
    [
        "Authorization", "Cookie", "Set-Cookie", "X-API-Key", "X-Auth-Token", "X-Access-Token", "Authorization-Token",
        "Proxy-Authorization", "Proxy-Authenticate", "Authentication-Info", "X-Amz-Security-Token", "Sec-WebSocket-Key"
    ];

    // Redacted in the logged headers unless the client IP mode of the request is Full (ADR 0042 D5, ADR 0044).
    private static readonly string[] ClientIpHeaders = ["X-Forwarded-For", "Forwarded", "X-Real-IP", "X-Original-For"];

    // The outbound headers whose values factory clients log (ADR 0048 D1).
    private static readonly string[] BuiltInVisibleOutboundHeaders =
    [
        "User-Agent", "Accept", "Content-Type", "Content-Length", "traceparent", "X-Request-Id", "X-Correlation-Id",
        "Request-Id", "Date", "Allow", "Retry-After", "RateLimit", "RateLimit-Policy", "X-RateLimit-Limit",
        "X-RateLimit-Remaining", "X-RateLimit-Reset", "Server", "Via"
    ];

    // The query parameters whose values are masked when SensitiveQueryParameters is not configured.
    private static readonly string[] BuiltInSensitiveQueryParameters =
    [
        "password", "passwd", "pwd", "secret", "client_secret", "token", "access_token", "refresh_token", "id_token",
        "api_key", "apikey", "code", "sig", "signature", "X-Amz-Signature", "X-Amz-Credential", "X-Amz-Security-Token"
    ];

    private readonly ClientIpMode _clientIpLogging;
    private readonly ClientIpMode _clientErrorIpLogging;
    private readonly IReadOnlySet<string> _sensitiveHeaders;
    private readonly IReadOnlySet<string> _clientErrorSensitiveHeaders;

    internal StepUpSettings(StepUpLoggingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        Mode = options.Mode;
        BaseLevel = Level(options.BaseLevel);
        StepUpLevel = Level(options.StepUpLevel);
        DiagnosticLevel = Level(options.DiagnosticLevel);
        RequestSummaryLevel = Level(options.RequestSummaryLevel);
        StepUpDuration = TimeSpan.FromSeconds(options.DurationSeconds);
        MaxContinuousStepUp = TimeSpan.FromSeconds(options.MaxContinuousStepUpSeconds);
        StepUpCooldown = TimeSpan.FromSeconds(options.StepUpCooldownSeconds);
        DiagnosticDuration = TimeSpan.FromMinutes(options.DiagnosticDurationMinutes);
        Categories = new CategoryPolicy(options);
        ExcludedPaths = new ExcludedPaths(options.ExcludePaths ?? []);
        _clientIpLogging = options.ClientIpLogging;
        _clientErrorIpLogging = (ClientIpMode)Math.Max((int)options.ClientIpLogging, (int)options.ClientIpLoggingOnClientError);
        _sensitiveHeaders = SensitiveHeadersUnder(_clientIpLogging, options.AdditionalSensitiveHeaders);
        _clientErrorSensitiveHeaders = SensitiveHeadersUnder(_clientErrorIpLogging, options.AdditionalSensitiveHeaders);
        VisibleOutboundHeaders = new HashSet<string>(options.VisibleOutboundHeaders ?? [], StringComparer.OrdinalIgnoreCase);
        SensitiveQueryParameters = FrozenSet.Create(
            StringComparer.OrdinalIgnoreCase,
            [.. options.SensitiveQueryParameters ?? BuiltInSensitiveQueryParameters, .. options.AdditionalSensitiveQueryParameters ?? []]);
        ActivityInstrumentation = options.EnableActivityInstrumentation;
        TrustForwardedHeaders = options.TrustForwardedHeaders;
        ClientIpAudit = options.ClientIpAudit;
        RequestSummaryDetail = options.RequestSummaryDetail;
        AlwaysLogRequestSummary = options.AlwaysLogRequestSummary;
        RequestSummaryOnError = options.RequestSummaryOnError;
        AlwaysLogOutboundRequestSummary = options.AlwaysLogOutboundRequestSummary;
        TreatServerErrorStatusAsError = options.TreatServerErrorStatusAsError;
        CaptureRequestBody = options.CaptureRequestBody;
        MaxBodyCaptureBytes = options.MaxBodyCaptureBytes;
    }

    /// <summary>
    /// The options as bound, read only while the logger is built: by the pipeline, its output sinks, the redaction
    /// patterns and the startup report. Modules that run per event or per request read the members below.
    /// </summary>
    internal StepUpLoggingOptions Options { get; }

    internal StepUpMode Mode { get; }

    internal LogEventLevel BaseLevel { get; }

    internal LogEventLevel StepUpLevel { get; }

    internal LogEventLevel DiagnosticLevel { get; }

    internal LogEventLevel RequestSummaryLevel { get; }

    /// <summary>The level the switch starts at: <c>StepUpLevel</c> in AlwaysOn, <c>DiagnosticLevel</c> in Diagnostic, else <c>BaseLevel</c>.</summary>
    internal LogEventLevel InitialLevel => Mode switch
    {
        StepUpMode.AlwaysOn => StepUpLevel,
        StepUpMode.Diagnostic => DiagnosticLevel,
        _ => BaseLevel,
    };

    /// <summary>Whether <c>Trigger()</c> can raise the level at all: false in AlwaysOn and Disabled mode.</summary>
    internal bool CanStepUp => Mode is not (StepUpMode.AlwaysOn or StepUpMode.Disabled);

    internal TimeSpan StepUpDuration { get; }

    /// <summary>The longest continuous step-up (ADR 0010); <see cref="TimeSpan.Zero"/> means no cap.</summary>
    internal TimeSpan MaxContinuousStepUp { get; }

    internal TimeSpan StepUpCooldown { get; }

    internal TimeSpan DiagnosticDuration { get; }

    /// <summary>Every category option resolved into one policy (ADR 0021, ADR 0024, ADR 0028, ADR 0029).</summary>
    internal CategoryPolicy Categories { get; }

    internal ExcludedPaths ExcludedPaths { get; }

    /// <summary>
    /// The built-in sensitive headers, the client IP headers unless the client IP mode for <paramref name="status"/>
    /// is <see cref="ClientIpMode.Full"/>, plus <see cref="StepUpLoggingOptions.AdditionalSensitiveHeaders"/>.
    /// </summary>
    internal IReadOnlySet<string> SensitiveHeadersFor(int status) => IsClientError(status) ? _clientErrorSensitiveHeaders : _sensitiveHeaders;

    /// <summary>The outbound headers whose values the header logs of factory clients show (ADR 0048 D1), compared ignoring case.</summary>
    internal IReadOnlySet<string> VisibleOutboundHeaders { get; }

    /// <summary>
    /// The headers no factory client shows (ADR 0048 D3): the built-in sensitive headers, the client IP headers unless
    /// <c>ClientIpLogging</c> is <see cref="ClientIpMode.Full"/>, plus <see cref="StepUpLoggingOptions.AdditionalSensitiveHeaders"/>.
    /// </summary>
    internal IReadOnlySet<string> OutboundSensitiveHeaders => _sensitiveHeaders;

    /// <summary>
    /// The sensitive query parameters: <see cref="StepUpLoggingOptions.SensitiveQueryParameters"/>, else the built-in
    /// list, plus <see cref="StepUpLoggingOptions.AdditionalSensitiveQueryParameters"/>, compared ignoring case.
    /// </summary>
    internal FrozenSet<string> SensitiveQueryParameters { get; }

    /// <summary>
    /// The client IP mode of the logs for a request answered with <paramref name="status"/>: on a client error
    /// request (400 to 499) the higher of <c>ClientIpLogging</c> and <c>ClientIpLoggingOnClientError</c> (ADR 0044),
    /// else <c>ClientIpLogging</c>.
    /// </summary>
    internal ClientIpMode ClientIpLoggingFor(int status) => IsClientError(status) ? _clientErrorIpLogging : _clientIpLogging;

    private static bool IsClientError(int status) => status is >= 400 and <= 499;

    private static HashSet<string> SensitiveHeadersUnder(ClientIpMode mode, string[]? additional)
        => new([.. BuiltInSensitiveHeaders, .. mode == ClientIpMode.Full ? [] : ClientIpHeaders, .. additional ?? []], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the library starts its own activities (<see cref="StepUpLoggingOptions.EnableActivityInstrumentation"/>).</summary>
    internal bool ActivityInstrumentation { get; }

    internal bool TrustForwardedHeaders { get; }

    internal ClientIpMode ClientIpAudit { get; }

    internal RequestSummaryDetail RequestSummaryDetail { get; }

    internal bool AlwaysLogRequestSummary { get; }

    internal RequestSummaryOnErrorMode RequestSummaryOnError { get; }

    internal bool AlwaysLogOutboundRequestSummary { get; }

    internal bool TreatServerErrorStatusAsError { get; }

    internal bool CaptureRequestBody { get; }

    internal int MaxBodyCaptureBytes { get; }

    /// <summary>
    /// Fills the defaults of the options whose default depends on other options; runs as the options PostConfigure.
    /// </summary>
    internal static void ApplyDefaults(StepUpLoggingOptions options)
    {
        options.ExcludePaths ??= ["/healthz", "/metrics", "/health"];
        options.ExcludePaths = [.. options.ExcludePaths, .. options.AdditionalExcludePaths ?? []];
        options.VisibleOutboundHeaders = NonBlank([.. options.VisibleOutboundHeaders ?? BuiltInVisibleOutboundHeaders, .. options.AdditionalVisibleOutboundHeaders ?? []]);
        options.NeverStepUpCategories ??= ["Microsoft.EntityFrameworkCore.Database.Command"];
        options.RedactionExemptProperties ??= [LogProperties.Jti, LogProperties.Sid];
        string[] textProperties = [LogProperties.Jti, "Method", "Path", "StatusCode", "ElapsedMs"];
        options.ConsoleTextProperties ??= options.RequestSummaryDetail == RequestSummaryDetail.Minimal
            ? [.. textProperties.Select(p => RequestSummary.MinimalKeys[p])]
            : textProperties;
    }

    /// <summary>
    /// The entries that are not blank. A blank category prefix is a configuration typo that would match dot-rooted
    /// <c>SourceContext</c>s and cost a comparison on every event, and a blank pattern or property name means nothing.
    /// </summary>
    internal static string[] NonBlank(IEnumerable<string>? values)
        => [.. (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v))];

    internal static FrameworkCategoryRule[] FrameworkDefaultsFor(FrameworkCategoryPreset preset)
        => preset == FrameworkCategoryPreset.Recommended ? FrameworkCategoryDefaultTable.Recommended : [];

    // The validator rejects a level that does not parse (ADR 0007), so there is no fallback here.
    internal static LogEventLevel Level(string value) => Enum.Parse<LogEventLevel>(value, ignoreCase: true);
}
