using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

public class HttpClientHeaderLoggingTests
{
    private const string ClientName = "billing";

    public static TheoryData<string> BuiltInVisibleHeaders =>
    [
        "User-Agent", "Accept", "Content-Type", "Content-Length", "traceparent", "X-Request-Id", "X-Correlation-Id",
        "Request-Id", "Date", "Allow", "Retry-After", "RateLimit", "RateLimit-Policy", "X-RateLimit-Limit",
        "X-RateLimit-Remaining", "X-RateLimit-Reset", "Server", "Via",
    ];

    public static TheoryData<string> BuiltInSensitiveHeaders =>
    [
        "Authorization", "Cookie", "Set-Cookie", "X-API-Key", "X-Auth-Token", "X-Access-Token", "Authorization-Token",
        "Proxy-Authorization", "Proxy-Authenticate", "Authentication-Info", "X-Amz-Security-Token", "Sec-WebSocket-Key",
    ];

    public static TheoryData<string> ClientIpHeaders => ["X-Forwarded-For", "Forwarded", "X-Real-IP", "X-Original-For"];

    public static TheoryData<string> LibraryClients => [.. OutboundRequestSummaryFilter.ExcludedClients];

    private static IHost Build(Action<HostApplicationBuilder>? before = null, Action<HostApplicationBuilder>? after = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
        });
        before?.Invoke(builder);
        builder.AddStepUpLogging();
        after?.Invoke(builder);
        return builder.Build();
    }

    private static object? HeaderValue(LogEventPropertyValue value) => value switch
    {
        ScalarValue scalar => scalar.Value,
        SequenceValue { Elements: [ScalarValue only] } => only.Value,
        _ => throw new Xunit.Sdk.XunitException($"Unexpected header property shape: {value}"),
    };

    private static Func<string, bool> Redacts(IHost host, string clientName)
        => host.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(clientName).ShouldRedactHeaderValue;

    [Theory]
    [MemberData(nameof(BuiltInVisibleHeaders))]
    public void PlainClient_BuiltInVisibleHeader_IsNotMasked(string header)
    {
        using var host = Build(after: b => b.Services.AddHttpClient(ClientName));

        Assert.False(Redacts(host, ClientName)(header));
    }

    [Fact]
    public void PlainClient_UnlistedHeader_IsMasked()
    {
        using var host = Build(after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)("X-Custom"));
    }

    [Theory]
    [InlineData("user-agent")]
    [InlineData("USER-AGENT")]
    [InlineData("TraceParent")]
    public void PlainClient_HeaderNames_MatchIgnoringCase(string header)
    {
        using var host = Build(after: b => b.Services.AddHttpClient(ClientName));

        Assert.False(Redacts(host, ClientName)(header));
    }

    [Fact]
    public void ConfiguredVisibleOutboundHeaders_ReplaceTheBuiltInList()
    {
        using var host = Build(
            before: b =>
            {
                b.Configuration["SerilogStepUp:VisibleOutboundHeaders:0"] = "User-Agent";
                b.Configuration["SerilogStepUp:VisibleOutboundHeaders:1"] = "X-Custom";
            },
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)("Server"));
        Assert.False(Redacts(host, ClientName)("x-custom"));
        Assert.False(Redacts(host, ClientName)("User-Agent"));
    }

    [Fact]
    public void EmptyVisibleOutboundHeaders_MasksEveryHeader()
    {
        using var host = Build(
            before: b => b.Configuration.AddJsonStream(new MemoryStream("""{ "SerilogStepUp": { "VisibleOutboundHeaders": [] } }"""u8.ToArray())),
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)("User-Agent"));
        Assert.True(Redacts(host, ClientName)("traceparent"));
    }

    [Fact]
    public void AdditionalVisibleOutboundHeaders_ExtendTheBuiltInList()
    {
        using var host = Build(
            before: b => b.Configuration["SerilogStepUp:AdditionalVisibleOutboundHeaders:0"] = "WWW-Authenticate",
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.False(Redacts(host, ClientName)("WWW-Authenticate"));
        Assert.False(Redacts(host, ClientName)("User-Agent"));
        Assert.True(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void BlankVisibleOutboundHeaderEntries_AreIgnored()
    {
        using var host = Build(
            before: b =>
            {
                b.Configuration["SerilogStepUp:VisibleOutboundHeaders:0"] = " ";
                b.Configuration["SerilogStepUp:VisibleOutboundHeaders:1"] = "X-Custom";
                b.Configuration["SerilogStepUp:AdditionalVisibleOutboundHeaders:0"] = "";
            },
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)(" "));
        Assert.True(Redacts(host, ClientName)(""));
        Assert.False(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void ClientWithOwnRedactLoggedHeaders_RegisteredBeforeAddStepUpLogging_KeepsItsOwnPredicate()
    {
        using var host = Build(before: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(h => h == "User-Agent"));

        Assert.True(Redacts(host, ClientName)("User-Agent"));
        Assert.False(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void ClientWithOwnRedactLoggedHeaders_RegisteredAfterAddStepUpLogging_KeepsItsOwnPredicate()
    {
        using var host = Build(after: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(h => h == "User-Agent"));

        Assert.True(Redacts(host, ClientName)("User-Agent"));
        Assert.False(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void ConsumerClientDefaults_RegisteredBeforeAddStepUpLogging_LibraryDefaultWins()
    {
        using var host = Build(
            before: b => b.Services.ConfigureHttpClientDefaults(c => c.RedactLoggedHeaders(_ => false)),
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)("X-Custom"));
        Assert.False(Redacts(host, ClientName)("User-Agent"));
    }

    [Fact]
    public void ConsumerClientDefaults_RegisteredAfterAddStepUpLogging_ConsumerDefaultWins()
    {
        using var host = Build(after: b =>
        {
            b.Services.ConfigureHttpClientDefaults(c => c.RedactLoggedHeaders(_ => false));
            b.Services.AddHttpClient(ClientName);
        });

        Assert.False(Redacts(host, ClientName)("X-Custom"));
    }

    [Theory]
    [MemberData(nameof(BuiltInSensitiveHeaders))]
    public void ClientThatUnmasksEverything_BuiltInSensitiveHeader_IsMasked(string header)
    {
        using var host = Build(after: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(_ => false));

        Assert.True(Redacts(host, ClientName)(header));
        Assert.False(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void ClientThatUnmasksEverything_AdditionalSensitiveHeader_IsMasked()
    {
        using var host = Build(
            before: b => b.Configuration["SerilogStepUp:AdditionalSensitiveHeaders:0"] = "X-Vendor-Secret",
            after: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(_ => false));

        Assert.True(Redacts(host, ClientName)("x-vendor-secret"));
    }

    [Theory]
    [MemberData(nameof(ClientIpHeaders))]
    public void ClientThatUnmasksEverything_ClientIpHeaderUnderPrefix_IsMasked(string header)
    {
        using var host = Build(
            before: b => b.Configuration["SerilogStepUp:ClientIpLogging"] = "Prefix",
            after: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(_ => false));

        Assert.True(Redacts(host, ClientName)(header));
    }

    [Theory]
    [MemberData(nameof(ClientIpHeaders))]
    public void ClientThatUnmasksEverything_ClientIpHeaderUnderFull_IsNotMasked(string header)
    {
        using var host = Build(
            before: b => b.Configuration["SerilogStepUp:ClientIpLogging"] = "Full",
            after: b => b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(_ => false));

        Assert.False(Redacts(host, ClientName)(header));
    }

    [Theory]
    [InlineData("VisibleOutboundHeaders")]
    [InlineData("AdditionalVisibleOutboundHeaders")]
    public void PlainClient_SensitiveHeaderListedAsVisible_IsMasked(string option)
    {
        using var host = Build(
            before: b => b.Configuration[$"SerilogStepUp:{option}:0"] = "Authorization",
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)("Authorization"));
    }

    [Theory]
    [MemberData(nameof(ClientIpHeaders))]
    public void PlainClient_ClientIpHeaderListedAsVisibleUnderDefaultClientIpLogging_IsMasked(string header)
    {
        using var host = Build(
            before: b => b.Configuration["SerilogStepUp:AdditionalVisibleOutboundHeaders:0"] = header,
            after: b => b.Services.AddHttpClient(ClientName));

        Assert.True(Redacts(host, ClientName)(header));
    }

    [Fact]
    public void AddStepUpLogging_CalledTwice_RegistersTheHeaderLoggingConfigureStepOnce()
    {
        using var host = Build(after: b =>
        {
            b.AddStepUpLogging();
            b.Services.AddHttpClient(ClientName);
        });

        Assert.Single(host.Services.GetServices<IConfigureOptions<HttpClientFactoryOptions>>().OfType<HttpClientHeaderLogging>());
        Assert.False(Redacts(host, ClientName)("User-Agent"));
        Assert.True(Redacts(host, ClientName)("X-Custom"));
    }

    [Fact]
    public void WwwAuthenticate_IsNotSensitive_ShownByClientThatUnmasksEverythingAndMaskedByLibraryDefault()
    {
        using var host = Build(after: b =>
        {
            b.Services.AddHttpClient(ClientName).RedactLoggedHeaders(_ => false);
            b.Services.AddHttpClient("plain");
        });

        Assert.False(Redacts(host, ClientName)("WWW-Authenticate"));
        Assert.True(Redacts(host, "plain")("WWW-Authenticate"));
    }

    [Theory]
    [MemberData(nameof(LibraryClients))]
    public void LibraryAndOtlpClients_MaskEveryHeader(string excludedClient)
    {
        using var host = Build(after: b => b.Services.AddHttpClient(excludedClient));

        Assert.True(Redacts(host, excludedClient)("User-Agent"));
        Assert.True(Redacts(host, excludedClient)("X-Custom"));
    }

    [Fact]
    public async Task PlainClient_HttpClientFloorLowered_RedactionRegexesApplyToTheLoggedUri()
    {
        var captureKey = Guid.NewGuid().ToString("N");
        try
        {
            using (var host = Build(
                before: b => b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SerilogStepUp:Mode"] = "AlwaysOn",
                    ["SerilogStepUp:StepUpLevel"] = "Verbose",
                    ["SerilogStepUp:CategoryFloors:System.Net.Http.HttpClient"] = "Verbose",
                    ["SerilogStepUp:RedactionRegexes:0"] = "(?i)/reset/[^/?]+",
                    ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
                    ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
                    ["Serilog:WriteTo:0:Args:key"] = captureKey,
                }),
                after: b => b.Services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => new StubHandler())))
            {
                using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
                using var response = await client.GetAsync("http://billing.test/a/reset/reset-secret?token=abc", TestContext.Current.CancellationToken);
            }

            var uris = KeyedCaptureSink.Events(captureKey)
                .Where(e => e.Properties.ContainsKey("Uri"))
                .Select(e => e.Properties["Uri"].ToString() + " " + e.RenderMessage())
                .ToList();
            Assert.NotEmpty(uris);
            Assert.All(uris, text => Assert.DoesNotContain("reset-secret", text, StringComparison.Ordinal));
            Assert.All(uris, text => Assert.DoesNotContain("abc", text, StringComparison.Ordinal));
        }
        finally
        {
            KeyedCaptureSink.Forget(captureKey);
        }
    }

    [Fact]
    public async Task PlainClient_HttpClientFloorLowered_RequestHeaderEventShowsVisibleValueAndMasksAuthorization()
    {
        var captureKey = Guid.NewGuid().ToString("N");
        try
        {
            using (var host = Build(
                before: b => b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SerilogStepUp:Mode"] = "AlwaysOn",
                    ["SerilogStepUp:StepUpLevel"] = "Verbose",
                    ["SerilogStepUp:CategoryFloors:System.Net.Http.HttpClient"] = "Verbose",
                    ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
                    ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
                    ["Serilog:WriteTo:0:Args:key"] = captureKey,
                }),
                after: b => b.Services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => new StubHandler())))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "http://billing.test/a");
                request.Headers.UserAgent.ParseAdd("billing-client/1.0");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret-token");
                using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
                using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            }

            var headers = Assert.Single(KeyedCaptureSink.Events(captureKey), e =>
                e.Properties.TryGetValue("EventId", out var id) && id is StructureValue s
                && s.Properties.Any(p => p.Name == "Id" && p.Value is ScalarValue { Value: 102 })
                && e.Properties["SourceContext"].ToString().EndsWith(".ClientHandler\"", StringComparison.Ordinal));
            var rendered = headers.RenderMessage();
            Assert.Contains("User-Agent: billing-client/1.0", rendered, StringComparison.Ordinal);
            Assert.Contains("Authorization: *", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-token", rendered, StringComparison.Ordinal);
            Assert.Equal("billing-client/1.0", HeaderValue(headers.Properties["User-Agent"]));
            Assert.Equal("*", HeaderValue(headers.Properties["Authorization"]));
        }
        finally
        {
            KeyedCaptureSink.Forget(captureKey);
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
