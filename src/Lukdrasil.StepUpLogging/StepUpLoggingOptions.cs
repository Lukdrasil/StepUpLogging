using System;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Controls the step-up logging behavior.
/// </summary>
public enum StepUpMode
{
    /// <summary>
    /// Automatically step-up logging level when errors are detected (default production mode).
    /// Logs at BaseLevel normally, steps up to StepUpLevel on errors.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Always log at StepUpLevel (development mode).
    /// Useful for local development to see all detailed logs.
    /// </summary>
    AlwaysOn = 1,

    /// <summary>
    /// Disable step-up mechanism, always log at BaseLevel (minimal logging).
    /// Step-up triggers are ignored.
    /// </summary>
    Disabled = 2,

    /// <summary>
    /// Entered only at startup: the switch sits at <see cref="StepUpLoggingOptions.DiagnosticLevel"/> for
    /// <see cref="StepUpLoggingOptions.DiagnosticDurationMinutes"/>, then the controller runs as <see cref="Auto"/>.
    /// </summary>
    Diagnostic = 3
}

/// <summary>
/// The format of the console sink enabled by <see cref="StepUpLoggingOptions.EnableConsoleLogging"/>.
/// </summary>
public enum ConsoleLogFormat
{
    /// <summary>
    /// Compact JSON (CLEF), one event per line with every property.
    /// </summary>
    Json = 0,

    /// <summary>
    /// One logfmt line per event with every item as <c>Key=value</c>: <c>Timestamp=</c>, <c>Level=</c>, the trace id as
    /// <c>TraceId=</c> or <c>traceparent=</c> (see <see cref="StepUpLoggingOptions.ConsoleTraceFormat"/>),
    /// <c>SourceContext=</c>, <c>Message=</c> and last <c>Exception=</c>. Of the properties not in the message, only
    /// <see cref="StepUpLoggingOptions.ConsoleTextProperties"/> are written. A value with a space, <c>=</c>, <c>"</c>,
    /// <c>\</c> or a control character is double-quoted and escaped. With <see cref="RequestSummaryDetail.Minimal"/>
    /// the keys are <c>t=</c>, <c>l=</c>, <c>tid=</c> or <c>tp=</c>, <c>src=</c>, <c>msg=</c> and <c>ex=</c>.
    /// </summary>
    Text = 1
}

/// <summary>
/// How the <see cref="ConsoleLogFormat.Text"/> console line writes the trace context.
/// </summary>
public enum ConsoleTraceFormat
{
    /// <summary>
    /// <c>TraceId=&lt;trace id&gt;</c>, the 32 hex digits of the trace id.
    /// </summary>
    TraceId = 0,

    /// <summary>
    /// The W3C <c>traceparent=00-&lt;trace id&gt;-&lt;span id&gt;-&lt;flags&gt;</c>, so a line can be pasted into a trace
    /// lookup. The flags come from the <c>TraceFlags</c> property as two hex digits, <c>00</c> when it is absent or not
    /// a number; an event without a span id is written as <c>TraceId=</c>.
    /// </summary>
    Traceparent = 1
}

/// <summary>
/// Which fields the inbound and outbound request summary carries, and under which keys. The rendered message is the
/// same in every mode.
/// </summary>
public enum RequestSummaryDetail
{
    /// <summary>
    /// Every field: the <see cref="Compact"/> fields plus, inbound, <c>Protocol</c>, <c>Scheme</c>, <c>Host</c>, the
    /// request and response content lengths, <c>IsAuthenticated</c>, <c>AuthScheme</c>, <c>EndpointName</c>,
    /// <c>QueryString</c>, <c>RouteParameters</c> and <c>ForwardedFor</c>; outbound, <c>Protocol</c>, the content
    /// lengths and <c>ExceptionType</c>.
    /// </summary>
    Full = 0,

    /// <summary>
    /// The template properties (<c>Direction</c>, <c>Method</c>, <c>Path</c>, <c>StatusCode</c>, <c>ElapsedMs</c>,
    /// <c>ClientKind</c>, <c>UserAgent</c>) plus, inbound, <c>Route</c>, <c>Aborted</c>, <c>ClientId</c>,
    /// <c>ClientIp</c>, <c>RemoteIp</c>, <c>RemotePort</c>, <c>Jti</c> and <c>Sid</c>; outbound, <c>HttpClientName</c> and <c>Host</c>.
    /// </summary>
    Compact = 1,

    /// <summary>
    /// The <see cref="Compact"/> fields under short keys: <c>dir</c>, <c>mth</c>, <c>path</c>, <c>sc</c>, <c>ms</c>,
    /// <c>ck</c>, <c>ua</c>, <c>rt</c>, <c>ab</c>, <c>cid</c>, <c>ip</c>, <c>rip</c>, <c>rport</c>, <c>jti</c>, <c>sid</c>, <c>hc</c> and <c>host</c>. The
    /// template uses the short keys too, so the rendered message is the same. The <see cref="ConsoleLogFormat.Text"/>
    /// console line writes short keys too (<c>t=</c>, <c>l=</c>, <c>tid=</c> or <c>tp=</c>, <c>src=</c>, <c>msg=</c>,
    /// <c>ex=</c>), and the default <see cref="StepUpLoggingOptions.ConsoleTextProperties"/> is
    /// <c>["jti", "mth", "path", "sc", "ms"]</c>.
    /// </summary>
    Minimal = 2
}

/// <summary>
/// Whether a failed inbound request keeps its request summary next to its request completion event (ADR 0043).
/// </summary>
public enum RequestSummaryOnErrorMode
{
    /// <summary>
    /// Every request writes its summary; a failed request also writes its completion event.
    /// </summary>
    Keep = 0,

    /// <summary>
    /// A request that fails (status 400 or above, or an unhandled exception) and whose completion event is exported
    /// writes no summary: the completion event carries the summary's fields instead, at
    /// <see cref="StepUpLoggingOptions.RequestSummaryDetail"/> under their long names. When the completion event is
    /// not exported, the summary is written as under <see cref="Keep"/>.
    /// </summary>
    Omit = 1
}

/// <summary>
/// Selects the built-in framework category rules applied under <see cref="StepUpLoggingOptions.CategoryFloors"/>.
/// </summary>
public enum FrameworkCategoryPreset
{
    /// <summary>
    /// No built-in rules: framework categories behave like application categories.
    /// </summary>
    None = 0,

    /// <summary>
    /// Framework categories whose Information events repeat the request summary or a span (ASP.NET Core hosting,
    /// routing, MVC, HTTP results, static files, HttpClient handlers, Polly, EF Core commands, Npgsql commands)
    /// export at <c>Warning</c> and above and are kept out of the pre-error buffer below <c>Warning</c>.
    /// CORS and the YARP forwarder export at <c>Warning</c> but stay in the buffer, since they explain a failure.
    /// Health check results get no floor, but their <c>Error</c> and <c>Fatal</c> events never trigger a step-up.
    /// </summary>
    Recommended = 1
}

/// <summary>
/// How much of the client IP address is written (ADR 0042): by the logs under
/// <see cref="StepUpLoggingOptions.ClientIpLogging"/>, by audit records under
/// <see cref="StepUpLoggingOptions.ClientIpAudit"/>.
/// </summary>
public enum ClientIpMode
{
    /// <summary>
    /// No client IP: the field is omitted. In the logs <c>ForwardedFor</c> is omitted too and the
    /// <c>X-Forwarded-For</c>, <c>Forwarded</c>, <c>X-Real-IP</c> and <c>X-Original-For</c> headers are redacted.
    /// </summary>
    Off = 0,

    /// <summary>
    /// The client prefix in CIDR form: /24 for IPv4 (<c>203.0.113.0/24</c>), /48 for IPv6
    /// (<c>2001:db8:1234::/48</c>). An IPv4-mapped IPv6 address is masked as IPv4. A value that does not parse as an
    /// address after redaction is omitted. In the logs each <c>ForwardedFor</c> entry is masked the same way and the
    /// four IP headers are redacted. This is pseudonymisation, not anonymisation.
    /// </summary>
    Prefix = 1,

    /// <summary>The full address, as 8.x wrote it. The logged headers are not changed.</summary>
    Full = 2
}

public sealed class StepUpLoggingOptions
{
    public StepUpMode Mode { get; set; } = StepUpMode.Auto;
    public string BaseLevel { get; set; } = "Warning";
    public string StepUpLevel { get; set; } = "Information";
    public int DurationSeconds { get; set; } = 3;

    /// <summary>
    /// Request paths excluded from request logging, matched case-insensitively. An entry ending in <c>*</c>
    /// matches every path with that prefix. <see langword="null"/> means not configured, and the built-in
    /// defaults <c>["/healthz", "/metrics", "/health"]</c> apply after configuration. A configured list
    /// replaces the defaults, and an empty list excludes nothing.
    /// </summary>
    public string[]? ExcludePaths { get; set; }

    /// <summary>
    /// Request paths appended to the effective <see cref="ExcludePaths"/>, after the built-in defaults apply
    /// when <see cref="ExcludePaths"/> is not configured. Matched like <see cref="ExcludePaths"/>
    /// (case-insensitive, an entry ending in <c>*</c> matches a prefix). <see langword="null"/> or empty adds nothing.
    /// </summary>
    public string[]? AdditionalExcludePaths { get; set; }

    public string? ServiceVersion { get; set; }

    public bool EnrichWithEnvironment { get; set; } = true;
    public bool EnrichWithExceptionDetails { get; set; } = true;
    public bool EnrichWithThreadId { get; set; }
    public bool EnrichWithProcessId { get; set; }
    public bool EnrichWithMachineName { get; set; } = true;
    public bool EnrichWithCallStack { get; set; } = false;

    /// <summary>
    /// Regular expression patterns for redacting sensitive data in logs.
    /// Patterns are applied to the request path (including <c>http.target</c>, the hosting scope's
    /// <c>RequestPath</c> on every event and the <c>Path</c> of
    /// <c>Microsoft.AspNetCore.Hosting.Diagnostics</c> events), query strings,
    /// headers, route parameters, and request bodies, and,
    /// when <see cref="RedactLogEventProperties"/> is also set, to the string-valued and URI-like
    /// (<c>PathString</c>, <c>QueryString</c>, <c>HostString</c>, <c>Uri</c>) values of application log
    /// event properties as well, including those nested in structures, sequences and dictionaries.
    /// </summary>
    /// <remarks>
    /// SCOPE: on its own, this covers request metadata (request path, query string, headers, route
    /// values, request body) only, and the request path wherever an exported event repeats it as the
    /// scope <c>RequestPath</c> or the Hosting <c>Path</c>, whatever <see cref="RedactLogEventProperties"/> is set to. A route value whose text sits inside a redacted part of the path
    /// becomes <c>[REDACTED]</c>; <see cref="ExcludePaths"/> still matches the raw path — it does NOT scan the rendered text of arbitrary log messages, so e.g. a secret
    /// passed as a message template argument (<c>logger.LogInformation("token={T}", secret)</c>) is
    /// not redacted. Set <see cref="RedactLogEventProperties"/> to cover that case too; see its own
    /// doc for exactly what it does and does not reach. An interpolated template
    /// (<c>logger.LogInformation($"token={t}")</c>) is never redacted by either setting — it produces
    /// no property. Do not log secrets in interpolated message templates.
    /// </remarks>
    public string[] RedactionRegexes { get; set; } = [];

    /// <summary>
    /// Property names whose values are never passed through <see cref="RedactionRegexes"/>, for identifiers such as
    /// <c>Jti</c> that a broad pattern (a bare UUID, say) would otherwise mask. Names are matched ordinal and
    /// case-sensitive; blank entries are ignored. Default: <c>["Jti", "Sid"]</c>, applied after configuration (ADR 0045
    /// D2). A configured list replaces the default; <c>[""]</c> exempts nothing.
    /// </summary>
    /// <remarks>
    /// Applies to the <see cref="RedactLogEventProperties"/> sweep and to <c>Jti</c> and <c>Sid</c> on the request summary and the
    /// request completion event. The request inputs — path, query string, headers, route values, <c>User-Agent</c>,
    /// <c>X-Forwarded-For</c> and the request body — are always redacted, whatever this list holds (ADR 0031 D1).
    /// </remarks>
    public string[]? RedactionExemptProperties { get; set; }

    /// <summary>
    /// When true, applies <see cref="RedactionRegexes"/> to the string-valued and URI-like
    /// (<c>PathString</c>, <c>QueryString</c>, <c>HostString</c>, <c>Uri</c>) values of log event
    /// properties on the root pipeline, including the values nested in a structure (<c>{@user}</c>, the
    /// structured <c>ExceptionDetail</c>), a sequence or a dictionary. A URI-like value is matched on its
    /// <c>ToString()</c> form (for <c>Uri</c> the decoded form) and exported as the redacted string only
    /// when a pattern matched. A value with no match keeps its instance, type and structure; only the
    /// branch that holds a match is rebuilt. The message, stack trace and full text of an exported event's
    /// exception are redacted too, on the gated and the bypass output. Default: false.
    /// </summary>
    /// <remarks>
    /// Sweeps log event properties for secrets logged through <c>ILogger</c>, <c>LogImmediate*</c>,
    /// <c>[LoggerMessage]</c> methods, and properties added by your own enrichers — not just the
    /// request-metadata fields the always-on redaction covers. The sweep runs after enrichers.
    /// A value whose redaction fails — a pattern that times out, for example — is replaced by
    /// <c>[REDACTION-ERROR]</c>; any remaining patterns then run against that sentinel and may
    /// rewrite part of it, so the exported text is not always the sentinel verbatim — the original
    /// value is never emitted either way. Enabling this is opt-in so an existing
    /// <see cref="RedactionRegexes"/> configuration does not change behavior on upgrade; with no
    /// patterns configured the flag has no effect either.
    ///
    /// The sweep sits on the root pipeline, behind the same enrichment gate as the library's other
    /// root enrichers: it runs on an event at or above <c>min(live level switch, StepUpLevel, Error)</c>
    /// or marked <c>IsImmediate</c> or <c>IsRequestSummary</c>, and not on an event no sink will use, such as a
    /// Debug event the switch drops. It costs one regex replace per pattern per non-excluded
    /// string-valued value, nested ones included, on every such event, which is why <see cref="RedactionRegexes"/> is best
    /// kept short and each pattern narrow; when every pattern is linear-time and they share their options, one
    /// scan for the whole list replaces the per-pattern replaces on a value that matches none of them. The gate is
    /// off when the <c>configure</c> hook is set, and then the sweep runs on every event that reaches the root. A
    /// root <c>Serilog:Filter</c> still sees the properties of a skipped event unredacted; a filter only decides and
    /// exports nothing, but one that logs or forwards those properties reads the raw values.
    ///
    /// What the sweep does NOT reach:
    /// <list type="bullet">
    /// <item>Message template text. An interpolated <c>logger.LogInformation($"token={t}")</c> bakes the
    /// value into the template itself and produces no property, so it is logged verbatim.</item>
    /// <item>The original exception type of a redacted exception: an event whose exception text holds a match is
    /// exported with a replacement exception that returns the redacted text, so the OTLP <c>exception.type</c> names
    /// the replacement type and the original type name appears only at the start of the full text. An event whose
    /// exception holds no match keeps its exception. A sink added on the root through the <c>configure</c> hook
    /// receives the original exception.</item>
    /// <item>Dictionary keys, and anything that is not a string or URI-like scalar: other non-string
    /// scalars (numbers, GUIDs, dates) are left as they are.</item>
    /// <item>The properties the library stamps itself — <c>TraceId</c>, <c>SpanId</c>,
    /// <c>ParentSpanId</c>, <c>TraceFlags</c>, <c>TraceState</c>, <c>SourceContext</c>,
    /// <c>Application</c>, <c>Environment</c>, <c>MachineName</c>, <c>ServiceVersion</c>,
    /// <c>ServiceInstanceId</c> and <c>CallStack</c>. Redacting these would break trace
    /// correlation, OTLP resource identity and the <see cref="NeverStepUpCategories"/> deny-list,
    /// which matches on <c>SourceContext</c>. The exclusion is by property NAME: a property of
    /// your own under one of those names wins over the library's stamp and then escapes redaction
    /// with it. <see cref="RedactionExemptProperties"/> is a second hole by name: a property listed there is not
    /// redacted on any event, whoever stamped it. Both lists name top-level properties only: a field of the same
    /// name inside a structure is swept.</item>
    /// <item>Events the library writes straight to the bypass logger — the inbound and outbound request summary, the
    /// startup warning about level ordering, and the step-up and step-down warnings — which never
    /// pass root enrichment.</item>
    /// </list>
    /// </remarks>
    public bool RedactLogEventProperties { get; set; } = false;

    /// <summary>
    /// Adds to an event that logs an exception the log scopes (<c>BeginScope</c> and <c>LogContext</c>) that were open
    /// where that exception or one of its inner exceptions was thrown, so the request completion event, the exception
    /// handler event and a <c>catch</c> outside the scope still carry them. A property the event already has keeps its
    /// value. Default: <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// Each thrown exception, handled or not, records its scopes, and they live as long as the exception object.
    /// Set <see langword="false"/> for code that throws exceptions as control flow at a high rate.
    /// </remarks>
    public bool CaptureScopesOnException { get; set; } = true;

    /// <summary>
    /// Enables capture of request bodies (POST, PUT, PATCH) in logs when logging is stepped-up.
    /// Default: false (to avoid performance impact in normal operation)
    /// </summary>
    public bool CaptureRequestBody { get; set; } = false;

    /// <summary>
    /// Maximum amount of request body to capture. Default: 16KB.
    /// </summary>
    /// <remarks>
    /// Despite the name, this value bounds the number of CHARACTERS read from the UTF-8 decoded
    /// body, not the number of raw bytes: a multi-byte (non-ASCII) body therefore consumes more
    /// underlying bytes than this limit implies. Must be greater than zero — a non-positive value
    /// fails options validation at startup.
    /// </remarks>
    public int MaxBodyCaptureBytes { get; set; } = 16 * 1024;

    /// <summary>
    /// Additional sensitive header names, matched ignoring case, whose values are masked in the logged headers of inbound
    /// requests and in the header logs of <c>IHttpClientFactory</c> clients. Built-in sensitive headers (Authorization,
    /// Cookie, Set-Cookie, X-API-Key, X-Auth-Token, X-Access-Token, Authorization-Token, Proxy-Authorization,
    /// Proxy-Authenticate, Authentication-Info, X-Amz-Security-Token, Sec-WebSocket-Key) are always masked in both directions.
    /// </summary>
    public string[] AdditionalSensitiveHeaders { get; set; } = [];

    /// <summary>
    /// The query parameter names whose values are masked as <c>[REDACTED]</c>, name kept, in every query the library
    /// writes for an inbound request: the request completion event <c>QueryString</c>, the request summary, the
    /// <c>LogRequest</c> span <c>http.target</c> and the <c>QueryString</c> of <c>Microsoft.AspNetCore.Hosting.Diagnostics</c>
    /// events. Matched on the decoded name, ignoring case; a parameter given more than once is masked each time. The
    /// masking runs before <see cref="RedactionRegexes"/>, which still apply afterwards. <see langword="null"/> means not
    /// configured, and the built-in list (<c>password</c>, <c>passwd</c>, <c>pwd</c>, <c>secret</c>, <c>client_secret</c>,
    /// <c>token</c>, <c>access_token</c>, <c>refresh_token</c>, <c>id_token</c>, <c>api_key</c>, <c>apikey</c>,
    /// <c>code</c>, <c>sig</c>, <c>signature</c>, <c>X-Amz-Signature</c>, <c>X-Amz-Credential</c>,
    /// <c>X-Amz-Security-Token</c>) applies. A configured list replaces it, and an empty list masks no parameter.
    /// Blank entries fail validation.
    /// </summary>
    public string[]? SensitiveQueryParameters { get; set; }

    /// <summary>
    /// Query parameter names appended to the effective <see cref="SensitiveQueryParameters"/>, after the built-in list
    /// applies when <see cref="SensitiveQueryParameters"/> is not configured. Default: empty. Blank entries fail validation.
    /// </summary>
    public string[] AdditionalSensitiveQueryParameters { get; set; } = [];

    /// <summary>
    /// The headers whose values the header logs of <c>IHttpClientFactory</c> clients show, matched ignoring case; every
    /// other value is logged as <c>*</c>. <see langword="null"/> means not configured, and the built-in list
    /// (<c>User-Agent</c>, <c>Accept</c>, <c>Content-Type</c>, <c>Content-Length</c>, <c>traceparent</c>,
    /// <c>X-Request-Id</c>, <c>X-Correlation-Id</c>, <c>Request-Id</c>, <c>Date</c>, <c>Allow</c>, <c>Retry-After</c>,
    /// <c>RateLimit</c>, <c>RateLimit-Policy</c>, <c>X-RateLimit-Limit</c>, <c>X-RateLimit-Remaining</c>,
    /// <c>X-RateLimit-Reset</c>, <c>Server</c>, <c>Via</c>) applies after configuration. A configured list replaces it,
    /// and an empty list masks every header. A sensitive header stays masked even when listed here.
    /// </summary>
    public string[]? VisibleOutboundHeaders { get; set; }

    /// <summary>
    /// Headers appended to the effective <see cref="VisibleOutboundHeaders"/>, after the built-in list applies when
    /// <see cref="VisibleOutboundHeaders"/> is not configured. <see langword="null"/> or empty adds nothing.
    /// </summary>
    public string[]? AdditionalVisibleOutboundHeaders { get; set; }

    /// <summary>
    /// Enables the OpenTelemetry Protocol (OTLP) log exporter and, unless the app registered the OpenTelemetry SDK
    /// first, the SDK's OTLP exporter. Defaults to <see langword="true"/> when the <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>
    /// environment variable is set and <see langword="false"/> otherwise; set it to <see langword="true"/> to export to
    /// the default <c>localhost:4317</c> without the variable. The endpoint, protocol and headers come from
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, <c>OTEL_EXPORTER_OTLP_PROTOCOL</c> and <c>OTEL_EXPORTER_OTLP_HEADERS</c>.
    /// Whether the SDK exporter is registered is read once at registration from the configuration section and
    /// <c>configureOptions</c>.
    /// </summary>
    public bool EnableOtlpExporter { get; set; } = OtlpEndpointIsSet(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));

    internal static bool OtlpEndpointIsSet(string? endpoint) => !string.IsNullOrWhiteSpace(endpoint);

    /// <summary>
    /// Lets the library start its own activities (default: true): <c>LogRequest</c>, <c>CaptureRequestBody</c> and
    /// <c>ApplyRedaction</c> for request logging, <c>TriggerStepUp</c> and <c>PerformStepDown</c> for step-up
    /// transitions. An activity is created only when a listener such as OpenTelemetry has its source registered
    /// (<c>AddSource</c>). Set to false to start none of them. The pre-error buffer's <c>FlushBufferedEvents</c>
    /// activity is not affected.
    /// </summary>
    public bool EnableActivityInstrumentation { get; set; } = true;

    /// <summary>
    /// Enables console sink for log output (typically for development/debugging).
    /// Logs are formatted as set by <see cref="ConsoleFormat"/>.
    /// </summary>
    public bool EnableConsoleLogging { get; set; } = false;

    /// <summary>
    /// The console sink's format: <see cref="ConsoleLogFormat.Json"/> or <see cref="ConsoleLogFormat.Text"/>.
    /// Only the console changes; the OTLP exporter and the file sink stay structured. Default: <see cref="ConsoleLogFormat.Json"/>.
    /// </summary>
    public ConsoleLogFormat ConsoleFormat { get; set; } = ConsoleLogFormat.Json;

    /// <summary>
    /// How the <see cref="ConsoleLogFormat.Text"/> console line writes the trace context: <see cref="ConsoleTraceFormat.TraceId"/>
    /// (<c>TraceId=&lt;trace id&gt;</c>) or <see cref="ConsoleTraceFormat.Traceparent"/> (W3C <c>traceparent=</c>). An event
    /// without a trace id gets no trace token. Default: <see cref="ConsoleTraceFormat.TraceId"/>.
    /// </summary>
    public ConsoleTraceFormat ConsoleTraceFormat { get; set; } = ConsoleTraceFormat.TraceId;

    /// <summary>
    /// Properties written after the message in the <see cref="ConsoleLogFormat.Text"/> console format as
    /// <c>Name=value</c>, when the event has them, so identity such as the token id stays on the console without
    /// OTLP. <see langword="null"/> means not configured, and the built-in default
    /// <c>["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]</c> applies after configuration, or with
    /// <see cref="RequestSummaryDetail.Minimal"/> its short keys <c>["jti", "mth", "path", "sc", "ms"]</c>. A configured list replaces the default; blank entries are ignored.
    /// </summary>
    public string[]? ConsoleTextProperties { get; set; }

    /// <summary>
    /// Enables structured exception details in logs (includes stack traces, inner exceptions, etc.)
    /// </summary>
    public bool StructuredExceptionDetails { get; set; } = true;

    /// <summary>
    /// Service instance ID, added to every event as <c>ServiceInstanceId</c>. If not set, the property is not added.
    /// </summary>
    public string? ServiceInstanceId { get; set; }

    /// <summary>
    /// Enables pre-error buffering: recent log events are stored in-memory per request/activity
    /// and flushed when an Error/Fatal event occurs. Useful for diagnosing issues by including
    /// context prior to the error.
    /// </summary>
    /// <remarks>
    /// Only events at or above the resolved <see cref="StepUpLevel"/> are buffered/flushed;
    /// events below that floor are never stored. Set <see cref="StepUpLevel"/> to
    /// <c>"Verbose"</c> to buffer every event.
    /// </remarks>
    public bool EnablePreErrorBuffering { get; set; } = true;

    /// <summary>
    /// Maximum number of events to retain per logical context (Activity/Trace). Oldest events
    /// are dropped when the capacity is exceeded.
    /// </summary>
    /// <remarks>
    /// This limit applies only to events at or above the resolved <see cref="StepUpLevel"/> —
    /// the buffer's implicit level floor — since events below it are never buffered.
    /// </remarks>
    public int PreErrorBufferSize { get; set; } = 100;

    /// <summary>
    /// Maximum number of concurrent logical contexts tracked by the buffer. When exceeded,
    /// the least recently used context of its stripe is evicted to bound memory usage.
    /// </summary>
    /// <remarks>
    /// The contexts are split into one stripe per 64 of the cap, at most 16 (a cap of 1024 or more gives 16 stripes of
    /// at least 64 each); a context belongs to one stripe, so a stripe evicts its own least recently used context while
    /// others are still below their share. Below 128 the buffer uses one stripe holding the whole cap and the eviction
    /// is exactly least recently used.
    /// </remarks>
    public int PreErrorMaxContexts { get; set; } = 1024;

    /// <summary>
    /// <c>SourceContext</c> prefixes whose events below <c>Warning</c> are never held in the pre-error buffer, so an
    /// <c>Error</c> or <c>Fatal</c> in their trace does not export them. Default: empty.
    /// </summary>
    /// <remarks>
    /// Matching is the one ordinal prefix rule of every category option: equal, or followed by a <c>.</c>. Only the
    /// buffer is filtered: an event the switch or a <see cref="CategoryFloors"/> floor lets through is still exported,
    /// so <see cref="StepUpMode.Diagnostic"/> still exports the listed categories at <see cref="DiagnosticLevel"/>, and
    /// their <c>Warning</c> events are still held and flushed. Other categories of the same trace still flush. Blank
    /// entries are ignored.
    /// </remarks>
    public string[] PreErrorBufferExcludeCategories { get; set; } = [];

    /// <summary>
    /// When true, emit a single request summary log for every HTTP request regardless of the BaseLevel.
    /// The summary is emitted via a bypass Serilog logger that is configured to always accept verbose events.
    /// Default: false (opt-in).
    /// </summary>
    public bool AlwaysLogRequestSummary { get; set; } = false;

    /// <summary>
    /// The level to use for request summary logs (e.g., "Information").
    /// </summary>
    public string RequestSummaryLevel { get; set; } = "Information";

    /// <summary>
    /// Which fields the inbound and outbound request summary carries. Default: <see cref="RequestSummaryDetail.Full"/>,
    /// every field. <see cref="RequestSummaryDetail.Compact"/> keeps the template properties and the fields that
    /// identify the caller; <see cref="RequestSummaryDetail.Minimal"/> writes the Compact fields under short keys. The
    /// rendered message is the same in every mode.
    /// </summary>
    public RequestSummaryDetail RequestSummaryDetail { get; set; } = RequestSummaryDetail.Full;

    /// <summary>
    /// Whether a failed inbound request (status 400 or above, or an unhandled exception) also writes its request
    /// summary when its request completion event is exported. <see cref="RequestSummaryOnErrorMode.Omit"/> writes one
    /// line per failed request: the completion event, carrying the summary's fields. Applies only with
    /// <see cref="AlwaysLogRequestSummary"/>. Default: <see cref="RequestSummaryOnErrorMode.Keep"/>, both lines.
    /// </summary>
    public RequestSummaryOnErrorMode RequestSummaryOnError { get; set; } = RequestSummaryOnErrorMode.Keep;

    /// <summary>
    /// When true, write a request summary with <c>Direction</c> <c>Outbound</c> for every call through an
    /// <c>IHttpClientFactory</c> client, outermost in its handler chain so a retried call is summarized once. The
    /// library's own audit client and the OTLP exporter clients (<c>OtlpTraceExporter</c>, <c>OtlpMetricExporter</c>,
    /// <c>OtlpLogExporter</c>) are excluded; an <c>HttpClient</c> created with <c>new HttpClient()</c> is not covered.
    /// Default: false (opt-in).
    /// Read once at registration from the configuration section and <c>configureOptions</c>.
    /// </summary>
    public bool AlwaysLogOutboundRequestSummary { get; set; } = false;

    /// <summary>
    /// When true, the logged <c>ClientIp</c> is taken from the first entry of the
    /// <c>X-Forwarded-For</c> header. Only enable this behind a reverse proxy you control AND with
    /// ForwardedHeadersMiddleware configured; the header is client-supplied and spoofable.
    /// Default: false — <c>ClientIp</c> comes from <c>Connection.RemoteIpAddress</c>.
    /// </summary>
    public bool TrustForwardedHeaders { get; set; } = false;

    /// <summary>
    /// How much of the client IP the logs write (ADR 0042): <c>ClientIp</c> in the request summary and in the
    /// request completion event, the summary's <c>ForwardedFor</c>, and the IP headers in the logged
    /// <c>Headers</c>. The request's own headers are never changed. Default: <see cref="ClientIpMode.Off"/>.
    /// </summary>
    public ClientIpMode ClientIpLogging { get; set; } = ClientIpMode.Off;

    /// <summary>
    /// How much of the client IP the logs write for a client error request, one answered with a status from 400 to
    /// 499 (ADR 0044): the higher of this and <see cref="ClientIpLogging"/> applies to the same fields. Under an
    /// effective <see cref="ClientIpMode.Full"/> the logs also write <c>RemotePort</c>, and <c>RemoteIp</c> when
    /// <see cref="TrustForwardedHeaders"/> is on. <see cref="ClientIpMode.Off"/> turns the escalation off. Default:
    /// <see cref="ClientIpMode.Full"/>.
    /// </summary>
    public ClientIpMode ClientIpLoggingOnClientError { get; set; } = ClientIpMode.Full;

    /// <summary>
    /// How much of the client IP audit records carry in <see cref="AuditEvent.SourceIp"/> (ADR 0042), independent of
    /// <see cref="ClientIpLogging"/>. Default: <see cref="ClientIpMode.Off"/>.
    /// </summary>
    public ClientIpMode ClientIpAudit { get; set; } = ClientIpMode.Off;

    /// <summary>
    /// When true, a request that completes with a status code &gt;= 500 but no exception is logged at
    /// <c>Error</c> — which also triggers step-up and flushes the pre-error buffer. Set this to false in
    /// a reverse proxy or BFF, where most 5xx responses are relayed from a backend and say nothing about
    /// this application; such requests are then logged at <c>Warning</c> instead. An unhandled exception
    /// is still logged at <c>Error</c> either way. Default: true (existing behaviour).
    /// </summary>
    public bool TreatServerErrorStatusAsError { get; set; } = true;

    /// <summary>
    /// When true, <c>AddStepUpLogging</c> assigns the built logger to Serilog's static <c>Log.Logger</c>,
    /// and disposing the host calls <c>Log.CloseAndFlush()</c>, as before 5.0.0. Default: false, the
    /// static logger is left unchanged; resolve <c>ILogger&lt;T&gt;</c> from DI instead.
    /// Read once at registration from the configuration section and <c>configureOptions</c>.
    /// </summary>
    public bool SetStaticLogger { get; set; } = false;

    /// <summary>
    /// When true, the startup report writes its one Information line with the effective configuration to every
    /// output. Set it to false in a command-line tool, where that line is written once per command. The report's
    /// Warnings (unknown keys, options with no effect, <c>Serilog:MinimumLevel:Override</c> entries that hide events)
    /// are written either way. Default: true.
    /// </summary>
    public bool WriteStartupSummary { get; set; } = true;

    /// <summary>
    /// Upper bound, in seconds, on how long step-up may stay continuously active. When exceeded the
    /// level is forced back to BaseLevel and further triggers are ignored for StepUpCooldownSeconds.
    /// Default: 0 (no bound).
    /// </summary>
    public int MaxContinuousStepUpSeconds { get; set; } = 0;

    /// <summary>
    /// Seconds during which triggers are ignored after MaxContinuousStepUpSeconds forces a step-down.
    /// Ignored when the cap is disabled. Default: 300.
    /// </summary>
    public int StepUpCooldownSeconds { get; set; } = 300;

    /// <summary>
    /// Serilog <c>SourceContext</c> prefixes that the step-up must never raise above
    /// <see cref="BaseLevel"/>: while the step-up switch is elevated, events from a listed
    /// category are still exported no lower than <see cref="BaseLevel"/> instead of the
    /// raised step-up level.
    /// </summary>
    /// <remarks>
    /// Matching is ordinal: a category matches when its <c>SourceContext</c> equals a prefix
    /// exactly, or begins with a prefix immediately followed by a <c>.</c> separator. The list
    /// has no effect in <see cref="StepUpMode.AlwaysOn"/> (nothing steps up there), and the
    /// pre-error buffer is never filtered by it — buffered events still flush on error.
    /// <see langword="null"/> means not configured, and the built-in default
    /// <c>["Microsoft.EntityFrameworkCore.Database.Command"]</c> applies after configuration. A configured list,
    /// from appsettings or code, replaces the default; <c>[]</c> pins nothing (pre-3.1.0 behaviour). With
    /// <see cref="FrameworkCategoryDefaults"/> <see cref="FrameworkCategoryPreset.Recommended"/> the EF command
    /// category is already floored at <c>Warning</c>, so the pin matters only with <see cref="FrameworkCategoryPreset.None"/>
    /// or a <see cref="BaseLevel"/> above <c>Warning</c>. The default suppresses the Entity Framework Core SQL command log, which would otherwise
    /// flood the export during a step-up window — and, unless <see cref="RedactLogEventProperties"/>
    /// is also set, carry unredacted SQL.
    /// </remarks>
    public string[]? NeverStepUpCategories { get; set; }

    /// <summary>
    /// <c>SourceContext</c> prefix to level. A floor raises the category's minimum to
    /// <c>max(switch, floor)</c> and never makes it more verbose; the most specific prefix wins.
    /// Keys must be non-blank and values valid levels no higher than <c>Warning</c>. Default: empty.
    /// </summary>
    public Dictionary<string, string> CategoryFloors { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Prefixes that keep their floor during <see cref="StepUpMode.Diagnostic"/>. Each non-blank entry
    /// must be matched by a <see cref="CategoryFloors"/> key or, with <see cref="FrameworkCategoryDefaults"/>
    /// <c>Recommended</c>, by a built-in default prefix. Default: empty.
    /// </summary>
    public string[] DiagnosticExemptCategories { get; set; } = [];

    /// <summary>
    /// Built-in floors for framework categories, consulted only when no <see cref="CategoryFloors"/> key matches the
    /// <c>SourceContext</c>, so a <see cref="CategoryFloors"/> entry overrides a built-in rule, at any level. The rules
    /// are lifted in <see cref="StepUpMode.Diagnostic"/> unless a <see cref="DiagnosticExemptCategories"/> entry keeps
    /// them, and not applied in <see cref="StepUpMode.AlwaysOn"/>. Default: <see cref="FrameworkCategoryPreset.Recommended"/>.
    /// </summary>
    public FrameworkCategoryPreset FrameworkCategoryDefaults { get; set; } = FrameworkCategoryPreset.Recommended;

    /// <summary>
    /// The level the switch sits at during <see cref="StepUpMode.Diagnostic"/>. Default: <c>"Debug"</c>.
    /// </summary>
    public string DiagnosticLevel { get; set; } = "Debug";

    /// <summary>
    /// How long <see cref="StepUpMode.Diagnostic"/> lasts, in minutes, from 1 to 120. Default: 30.
    /// </summary>
    public int DiagnosticDurationMinutes { get; set; } = 30;

    /// <summary>
    /// Prefixes whose events are exported once, at any level, through the immediate path. Default: empty.
    /// </summary>
    public string[] AlwaysExportCategories { get; set; } = [];

    /// <summary>
    /// Prefixes whose <c>Error</c>/<c>Fatal</c> events never trigger step-up; they still export and
    /// flush their trace buffer. Default: empty.
    /// </summary>
    public string[] NeverTriggerCategories { get; set; } = [];
}
