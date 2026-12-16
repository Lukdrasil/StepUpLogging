using System.Collections.Frozen;
using System.Text;

namespace Lukdrasil.StepUpLogging;

internal static class RequestQueryRedaction
{
    private const string Redacted = "[REDACTED]";

    /// <summary>
    /// The query of an inbound request as every log writes it: the value of each parameter in
    /// <paramref name="sensitiveParameters"/> masked, then redacted by <paramref name="patterns"/>. A
    /// <see langword="null"/> query is written as an empty one.
    /// </summary>
    internal static string Redact(string? query, FrozenSet<string> sensitiveParameters, CompiledRedactionPatterns patterns)
        => patterns.Redact(MaskSensitiveParameters(query ?? string.Empty, sensitiveParameters));

    /// <summary>
    /// <paramref name="query"/> with the value of every parameter whose decoded name is in <paramref name="names"/>
    /// replaced by <c>[REDACTED]</c>, the raw name kept. Parameters are split on <c>&amp;</c>, as ASP.NET Core reads
    /// them; a parameter without <c>=</c> has no value and stays. Returns <paramref name="query"/> itself when nothing
    /// was masked.
    /// </summary>
    private static string MaskSensitiveParameters(string query, FrozenSet<string> names)
    {
        if (query.Length == 0 || names.Count == 0) return query;

        var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
        StringBuilder? masked = null;
        var copied = 0;
        for (var start = query[0] == '?' ? 1 : 0; start < query.Length;)
        {
            var end = query.IndexOf('&', start);
            if (end < 0) end = query.Length;
            var equals = query.IndexOf('=', start, end - start);
            if (equals >= 0 && IsSensitive(query.AsSpan(start, equals - start), lookup))
            {
                masked ??= new StringBuilder(query.Length);
                masked.Append(query, copied, equals + 1 - copied).Append(Redacted);
                copied = end;
            }

            start = end + 1;
        }

        return masked is null ? query : masked.Append(query, copied, query.Length - copied).ToString();
    }

    private static bool IsSensitive(ReadOnlySpan<char> rawName, FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> lookup)
        => rawName.ContainsAny('%', '+')
            ? lookup.Set.Contains(Uri.UnescapeDataString(rawName.ToString().Replace('+', ' ')))
            : lookup.Contains(rawName);
}
