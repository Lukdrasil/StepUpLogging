using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Applies <see cref="CompiledRedactionPatterns.Redact(string)"/> to the properties of a log event other than
/// <see cref="ExcludedProperties"/> and the <see cref="CompiledRedactionPatterns.ExemptProperties"/>, so a secret a
/// consumer logs through an application log, not just through the HTTP request pipeline, is masked before export
/// (ADR 0022 D1). A scalar is redacted when its value is a <see cref="string"/> or a URI-like value
/// (<see cref="PathString"/>, <see cref="QueryString"/>, <see cref="HostString"/>, <see cref="Uri"/>); a URI-like value
/// is redacted through its <c>ToString()</c> form (for <see cref="Uri"/> the decoded form the exporter renders) and
/// replaced by the redacted string only when a pattern matched; otherwise it keeps its type. Structure properties,
/// sequence elements and dictionary values are redacted the same way, recursively (ADR 0022 D1 amendment), so a
/// destructured object, a list, a dictionary or the structured <c>ExceptionDetail</c> is covered; only the branches
/// that changed are rebuilt, and dictionary keys and other non-string scalars are left as they are.
/// </summary>
internal sealed class RedactionEnricher(CompiledRedactionPatterns patterns) : ILogEventEnricher
{
    /// <summary>
    /// Properties the library itself stamps that must never be redacted: mangling
    /// <c>ServiceInstanceId</c> — a GUID that can match a hex-pattern secret — would split OTLP
    /// resource identity, mangling <c>SourceContext</c> would silently break the
    /// <see cref="StepUpLoggingOptions.NeverStepUpCategories"/> deny-list, which matches on it
    /// (ADR 0021, ADR 0022 D6), and mangling <c>CallStack</c> would leave the stack the library
    /// recorded unreadable while protecting nothing.
    /// </summary>
    // ponytail: matching by name means a consumer property under one of these names wins over the
    // library's AddPropertyIfAbsent stamp and escapes redaction with it. Accepted in D6 — telling
    // the two apart needs per-event state the enricher deliberately does not carry; the public doc
    // on StepUpLoggingOptions.RedactLogEventProperties names the hole so it is not silent. The
    // consumer's RedactionExemptProperties are matched by name the same way (ADR 0031 D1).
    private static readonly FrozenSet<string> ExcludedProperties = new[]
    {
        "TraceId", "SpanId", "ParentSpanId", "TraceFlags", "TraceState", "SourceContext",
        "Application", "Environment", "MachineName", "ServiceVersion", "ServiceInstanceId",
        "CallStack",
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly FrozenSet<string> _skipped = ExcludedProperties.Union(patterns.ExemptProperties).ToFrozenSet(StringComparer.Ordinal);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        // Replacements are applied after the walk: AddOrUpdateProperty mutates the dictionary the
        // walk enumerates. Most events replace nothing, so the list is created on the first hit.
        List<LogEventProperty>? replacements = null;
        foreach (var property in logEvent.Properties)
        {
            if (_skipped.Contains(property.Key)) continue;
            var redacted = Redacted(property.Value);
            if (redacted is null) continue;
            (replacements ??= []).Add(new LogEventProperty(property.Key, redacted));
        }

        replacements?.ForEach(logEvent.AddOrUpdateProperty);
    }

    /// <summary>The redacted value, or <see langword="null"/> when it is not redactable or nothing in it changed.</summary>
    private LogEventPropertyValue? Redacted(LogEventPropertyValue value) => value switch
    {
        ScalarValue { Value: string or PathString or QueryString or HostString or Uri } scalar => RedactedScalar(scalar),
        StructureValue structure => RedactedStructure(structure),
        SequenceValue sequence => RedactedSequence(sequence),
        DictionaryValue dictionary => RedactedDictionary(dictionary),
        _ => null,
    };

    private ScalarValue? RedactedScalar(ScalarValue scalar)
    {
        var original = scalar.Value!.ToString()!;
        var redacted = patterns.Redact(original);
        return string.Equals(redacted, original, StringComparison.Ordinal) ? null : new ScalarValue(redacted);
    }

    private StructureValue? RedactedStructure(StructureValue structure)
    {
        var properties = structure.Properties;
        LogEventProperty[]? rebuilt = null;
        for (var i = 0; i < properties.Count; i++)
        {
            var redacted = Redacted(properties[i].Value);
            if (redacted is null) continue;
            rebuilt ??= [.. properties];
            rebuilt[i] = new LogEventProperty(properties[i].Name, redacted);
        }

        return rebuilt is null ? null : new StructureValue(rebuilt, structure.TypeTag);
    }

    private SequenceValue? RedactedSequence(SequenceValue sequence)
    {
        var elements = sequence.Elements;
        LogEventPropertyValue[]? rebuilt = null;
        for (var i = 0; i < elements.Count; i++)
        {
            var redacted = Redacted(elements[i]);
            if (redacted is null) continue;
            rebuilt ??= [.. elements];
            rebuilt[i] = redacted;
        }

        return rebuilt is null ? null : new SequenceValue(rebuilt);
    }

    private DictionaryValue? RedactedDictionary(DictionaryValue dictionary)
    {
        List<KeyValuePair<ScalarValue, LogEventPropertyValue>>? rebuilt = null;
        var index = 0;
        foreach (var entry in dictionary.Elements)
        {
            var redacted = Redacted(entry.Value);
            if (redacted is not null)
            {
                rebuilt ??= [.. dictionary.Elements];
                rebuilt[index] = new(entry.Key, redacted);
            }

            index++;
        }

        return rebuilt is null ? null : new DictionaryValue(rebuilt);
    }
}
