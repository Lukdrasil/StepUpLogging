using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Lukdrasil.StepUpLogging.Tests;

public class ApplicationLogRedactionTests
{
    private static Regex Compile(string pattern) =>
        new(pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    private static LogEvent MakeEvent(params LogEventProperty[] properties)
    {
        var parser = new MessageTemplateParser();
        return new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null, parser.Parse("msg"), properties);
    }

    // ─── direct enricher tests ─────────────────────────────────────────────────

    [Fact]
    public void Enrich_RedactsMatchingScalarStringProperty()
    {
        var patterns = new CompiledRedactionPatterns([Compile("token=[^&]+")]);
        var enricher = new RedactionEnricher(patterns);
        var logEvent = MakeEvent(new LogEventProperty("Message", new ScalarValue("token=secret123")));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal("[REDACTED]", ((ScalarValue)logEvent.Properties["Message"]).Value);
    }

    [Fact]
    public void Enrich_NonMatchingStringProperty_LeftUnchanged()
    {
        var patterns = new CompiledRedactionPatterns([Compile("token=[^&]+")]);
        var enricher = new RedactionEnricher(patterns);
        var logEvent = MakeEvent(new LogEventProperty("Message", new ScalarValue("nothing to see here")));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal("nothing to see here", ((ScalarValue)logEvent.Properties["Message"]).Value);
    }

    [Fact]
    public void Enrich_NonStringScalarProperty_LeftUntouched()
    {
        var patterns = new CompiledRedactionPatterns([Compile(".*")]);
        var enricher = new RedactionEnricher(patterns);
        var logEvent = MakeEvent(new LogEventProperty("Count", new ScalarValue(42)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal(42, ((ScalarValue)logEvent.Properties["Count"]).Value);
    }

    [Fact]
    public void Enrich_NestedMatch_RebuildsOnlyTheChangedBranch()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile("hunter2")]));
        var name = new ScalarValue("ann");
        var address = new StructureValue([new LogEventProperty("City", new ScalarValue("Brno"))], "Address");
        var tags = new SequenceValue([new ScalarValue("plain")]);
        var credentials = new SequenceValue([new ScalarValue("plain"), new ScalarValue("hunter2")]);
        var user = new StructureValue(
            [
                new LogEventProperty("Name", name),
                new LogEventProperty("Address", address),
                new LogEventProperty("Tags", tags),
                new LogEventProperty("Credentials", credentials),
            ],
            "User");
        var logEvent = MakeEvent(new LogEventProperty("User", user));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        var redacted = Assert.IsType<StructureValue>(logEvent.Properties["User"]);
        Assert.Equal("User", redacted.TypeTag);
        Assert.Same(name, redacted.Properties[0].Value);
        Assert.Same(address, redacted.Properties[1].Value);
        Assert.Same(tags, redacted.Properties[2].Value);
        var rebuilt = Assert.IsType<SequenceValue>(redacted.Properties[3].Value);
        Assert.Same(credentials.Elements[0], rebuilt.Elements[0]);
        Assert.Equal("[REDACTED]", ((ScalarValue)rebuilt.Elements[1]).Value);
    }

    [Fact]
    public void Enrich_DictionaryValue_RedactsValuesNotKeys()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile("hunter2")]));
        var untouched = new ScalarValue("text/plain");
        var dictionary = new DictionaryValue(new[]
        {
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue("hunter2"), new ScalarValue("Bearer hunter2")),
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue("Accept"), untouched),
        });
        var logEvent = MakeEvent(new LogEventProperty("Map", dictionary));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        var redacted = Assert.IsType<DictionaryValue>(logEvent.Properties["Map"]);
        Assert.Equal(["hunter2", "Accept"], redacted.Elements.Keys.Select(k => (string)k.Value!));
        Assert.Equal("Bearer [REDACTED]", ((ScalarValue)redacted.Elements[new ScalarValue("hunter2")]).Value);
        Assert.Same(untouched, redacted.Elements[new ScalarValue("Accept")]);
    }

    [Fact]
    public void Enrich_NestedValueWithoutMatch_KeepsItsInstance()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile("hunter2")]));
        var structure = new StructureValue([new LogEventProperty("Tags", new SequenceValue([new ScalarValue("plain")]))]);
        var logEvent = MakeEvent(new LogEventProperty("User", structure));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Same(structure, logEvent.Properties["User"]);
    }

    [Fact]
    public void Enrich_NestedValue_FailsClosedWhenPatternThrows()
    {
        var pattern = new Regex("(a+)+$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1));
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([pattern]));
        var secret = new string('a', 40) + "!";
        var logEvent = MakeEvent(new LogEventProperty("User", new StructureValue([new LogEventProperty("Secret", new ScalarValue(secret))])));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        var redacted = Assert.IsType<StructureValue>(logEvent.Properties["User"]);
        Assert.Equal(CompiledRedactionPatterns.RedactionError, ((ScalarValue)redacted.Properties[0].Value).Value);
    }

    [Theory]
    [InlineData("ServiceInstanceId")]
    [InlineData("TraceId")]
    [InlineData("SpanId")]
    public void Enrich_ExcludedProperty_NeverRedacted_EvenWhenPatternMatches(string excludedName)
    {
        // A GUID-in-"N"-form-shaped pattern is exactly the API-key shape D6 argues from.
        var patterns = new CompiledRedactionPatterns([Compile("[0-9a-f]{32}")]);
        var enricher = new RedactionEnricher(patterns);
        var guid = Guid.NewGuid().ToString("N");
        var logEvent = MakeEvent(new LogEventProperty(excludedName, new ScalarValue(guid)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal(guid, ((ScalarValue)logEvent.Properties[excludedName]).Value);
    }

    private const string Uuid = "3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b";
    private const string UuidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

    [Fact]
    public void Enrich_ExemptProperty_IsNotSwept_OtherPropertyIs()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile(UuidPattern)], ["Jti"]));
        var logEvent = MakeEvent(
            new LogEventProperty("Jti", new ScalarValue("onrtac:" + Uuid)),
            new LogEventProperty("UserId", new ScalarValue(Uuid)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal("onrtac:" + Uuid, ((ScalarValue)logEvent.Properties["Jti"]).Value);
        Assert.Equal("[REDACTED]", ((ScalarValue)logEvent.Properties["UserId"]).Value);
    }

    [Fact]
    public void Enrich_EmptyExemptList_RedactsAsBefore()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile(UuidPattern)], []));
        var logEvent = MakeEvent(new LogEventProperty("Jti", new ScalarValue("onrtac:" + Uuid)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal("onrtac:[REDACTED]", ((ScalarValue)logEvent.Properties["Jti"]).Value);
    }

    [Fact]
    public void Enrich_UnchangedValue_DoesNotCreateReplacementProperty()
    {
        var patterns = new CompiledRedactionPatterns(Array.Empty<Regex>());
        var enricher = new RedactionEnricher(patterns);
        var original = new ScalarValue("nothing to redact");
        var logEvent = MakeEvent(new LogEventProperty("Message", original));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Same(original, logEvent.Properties["Message"]);
    }

    [Theory]
    [InlineData("PathString")]
    [InlineData("QueryString")]
    [InlineData("Uri")]
    [InlineData("HostString")]
    public void Enrich_MatchingUriLikeScalar_ReplacedByRedactedString(string kind)
    {
        var (value, pattern) = kind switch
        {
            "PathString" => ((object)new PathString("/api/v2/Public/ActionLinks/abc123"), "/Public/ActionLinks/[^/?]+"),
            "QueryString" => (new QueryString("?next=/Public/ActionLinks/abc123"), "/Public/ActionLinks/[^/?&]+"),
            "Uri" => (new Uri("https://h/api/v2/Public/ActionLinks/abc123"), "/Public/ActionLinks/[^/?]+"),
            _ => (new HostString("abc123.example.com"), @"abc123\.example\.com"),
        };
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile(pattern)]));
        var logEvent = MakeEvent(new LogEventProperty("Value", new ScalarValue(value)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        var redacted = Assert.IsType<string>(((ScalarValue)logEvent.Properties["Value"]).Value);
        Assert.Contains("[REDACTED]", redacted);
        Assert.DoesNotContain("abc123", redacted);
    }

    [Fact]
    public void Enrich_UnmatchedPathString_KeepsItsType()
    {
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile("token=[^&]+")]));
        var logEvent = MakeEvent(new LogEventProperty("Path", new ScalarValue(new PathString("/api/v2/orders"))));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Equal(new PathString("/api/v2/orders"), ((ScalarValue)logEvent.Properties["Path"]).Value);
    }

    [Fact]
    public void Enrich_UnmatchedUri_KeepsItsType()
    {
        var uri = new Uri("https://h/api/v2/orders");
        var enricher = new RedactionEnricher(new CompiledRedactionPatterns([Compile("token=[^&]+")]));
        var logEvent = MakeEvent(new LogEventProperty("Target", new ScalarValue(uri)));

        enricher.Enrich(logEvent, new SimpleLogEventPropertyFactory());

        Assert.Same(uri, ((ScalarValue)logEvent.Properties["Target"]).Value);
    }

    // ─── end-to-end pipeline tests ─────────────────────────────────────────────

    [Fact]
    public void FlagOn_PatternConfigured_ApplicationLogProperty_IsRedactedAtSink()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
            ["SerilogStepUp:Mode"] = "AlwaysOn",
            ["SerilogStepUp:RedactLogEventProperties"] = "true",
            ["SerilogStepUp:RedactionRegexes:0"] = "token=[^&]+",
        });
        var collector = new CollectingSink();
        builder.AddStepUpLogging((_, lc) => lc.WriteTo.Sink(collector));

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<Serilog.ILogger>();
            logger.Information("checkout with {Token}", "token=super-secret");
        }

        var evt = Assert.Single(collector.Events);
        Assert.Equal("[REDACTED]", ((ScalarValue)evt.Properties["Token"]).Value);
    }

    [Fact]
    public void FlagOff_ApplicationLogProperty_IsUnchangedFromToday()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
            ["SerilogStepUp:Mode"] = "AlwaysOn",
            ["SerilogStepUp:RedactLogEventProperties"] = "false",
            ["SerilogStepUp:RedactionRegexes:0"] = "token=[^&]+",
        });
        var collector = new CollectingSink();
        builder.AddStepUpLogging((_, lc) => lc.WriteTo.Sink(collector));

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<Serilog.ILogger>();
            logger.Information("checkout with {Token}", "token=super-secret");
        }

        var evt = Assert.Single(collector.Events);
        Assert.Equal("token=super-secret", ((ScalarValue)evt.Properties["Token"]).Value);
    }

    [Fact]
    public void FlagOn_BufferedPreErrorEvent_ReachesBypassRedactedExactlyOnce()
    {
        // ADR 0022 D4: the enricher is registered on the root configuration only. Root enrichment
        // runs before every sink, so PreErrorBufferSink buffers an already-redacted event and
        // re-emits that same reference to the bypass logger on flush — a second registration in
        // ApplyCommonEnrichers would sweep it again. \w+ matches its own replacement, so a second
        // pass is visible as [[REDACTED]] rather than being idempotent and invisible.
        // Not wrapped in try/finally: on assertion failure the file is left on disk as evidence
        // rather than deleted before anyone can inspect it.
        var tempFile = Path.Combine(Path.GetTempPath(), $"stepup-redaction-preerror-{Guid.NewGuid():N}.log");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "true",
            ["SerilogStepUp:Mode"] = "Auto",
            ["SerilogStepUp:BaseLevel"] = "Warning",
            ["SerilogStepUp:StepUpLevel"] = "Information",
            ["SerilogStepUp:RedactLogEventProperties"] = "true",
            ["SerilogStepUp:RedactionRegexes:0"] = @"\w+",
            ["Serilog:Using:0"] = "Serilog.Sinks.File",
            ["Serilog:WriteTo:0:Name"] = "File",
            ["Serilog:WriteTo:0:Args:path"] = tempFile,
            // shared:true is required once a config File sink attaches to both the gated and the
            // bypass logger, or the two writers contend for the file lock (ADR 0003).
            ["Serilog:WriteTo:0:Args:shared"] = "true",
        });
        builder.AddStepUpLogging();

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<Serilog.ILogger>();
            // Below BaseLevel, so the gated sink drops it: the bypass flush is its only route
            // to the file.
            logger.Information("checkout {Token}", "token=secret123");
            logger.Error("boom");
        }

        var contents = File.ReadAllText(tempFile);
        Assert.Contains("[REDACTED]=[REDACTED]", contents);
        Assert.DoesNotContain("[[REDACTED]]", contents);

        File.Delete(tempFile);
    }

    [Fact]
    public void FlagOn_CallStackStampedByLibrary_IsNotRedacted()
    {
        // ADR 0022 D6: EnrichWithCallStack stamps a string property the library itself owns, so a
        // broad consumer pattern must not be allowed to mangle the stack it records.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
            ["SerilogStepUp:Mode"] = "AlwaysOn",
            ["SerilogStepUp:EnrichWithCallStack"] = "true",
            ["SerilogStepUp:RedactLogEventProperties"] = "true",
            ["SerilogStepUp:RedactionRegexes:0"] = @"\w+",
        });
        var collector = new CollectingSink();
        builder.AddStepUpLogging((_, lc) => lc.WriteTo.Sink(collector));

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<Serilog.ILogger>();
            logger.Information("event");
        }

        var evt = Assert.Single(collector.Events);
        var callStack = Assert.IsType<string>(((ScalarValue)evt.Properties["CallStack"]).Value);
        Assert.Contains(nameof(FlagOn_CallStackStampedByLibrary_IsNotRedacted), callStack);
    }

    [Fact]
    public void FlagOn_PropertyStampedByConfigureHookEnricher_IsStillRedacted()
    {
        // Pins ADR 0022 D5: the redaction enricher must run AFTER configure?.Invoke, not before —
        // otherwise a property a consumer's own enricher adds through the configure hook escapes
        // the sweep entirely.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
            ["SerilogStepUp:Mode"] = "AlwaysOn",
            ["SerilogStepUp:RedactLogEventProperties"] = "true",
            ["SerilogStepUp:RedactionRegexes:0"] = "consumer-secret",
        });
        var collector = new CollectingSink();
        builder.AddStepUpLogging((_, lc) => lc
            .Enrich.WithProperty("ConsumerStamped", "consumer-secret")
            .WriteTo.Sink(collector));

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<Serilog.ILogger>();
            logger.Information("event");
        }

        var evt = Assert.Single(collector.Events);
        Assert.Equal("[REDACTED]", ((ScalarValue)evt.Properties["ConsumerStamped"]).Value);
    }

    private static LogEvent LogWarningThroughPipeline(object value)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:EnablePreErrorBuffering"] = "false",
            ["SerilogStepUp:Mode"] = "AlwaysOn",
            ["SerilogStepUp:RedactLogEventProperties"] = "true",
            ["SerilogStepUp:RedactionRegexes:0"] = "(?i)/Public/ActionLinks/[^/?]+",
        });
        var collector = new CollectingSink();
        builder.AddStepUpLogging((_, lc) => lc.WriteTo.Sink(collector));

        using (var host = builder.Build())
        {
            var logger = host.Services.GetRequiredService<ILogger<ApplicationLogRedactionTests>>();
            logger.LogWarning("Request to {Value}", value);
        }

        return Assert.Single(collector.Events);
    }

    [Fact]
    public void FlagOn_PathStringValue_IsExportedRedacted()
    {
        var evt = LogWarningThroughPipeline(new PathString("/api/v2/Public/ActionLinks/abc123"));

        Assert.Equal("\"/api/v2[REDACTED]\"", evt.Properties["Value"].ToString());
    }

    [Fact]
    public void FlagOn_QueryStringValue_IsExportedRedacted()
    {
        var evt = LogWarningThroughPipeline(new QueryString("?next=/Public/ActionLinks/abc123"));

        Assert.Equal("\"?next=[REDACTED]\"", evt.Properties["Value"].ToString());
    }

    [Fact]
    public void FlagOn_UriValue_IsExportedRedacted()
    {
        var evt = LogWarningThroughPipeline(new Uri("https://h/api/v2/Public/ActionLinks/abc123"));

        Assert.Equal("\"https://h/api/v2[REDACTED]\"", evt.Properties["Value"].ToString());
    }

    [Fact]
    public void FlagOn_UriWithUnreservedPercentEscape_IsExportedRedacted()
    {
        var evt = LogWarningThroughPipeline(new Uri("https://h/api/v2/Public/Action%4Cinks/abc123"));

        Assert.Equal("\"https://h/api/v2[REDACTED]\"", evt.Properties["Value"].ToString());
    }
}
