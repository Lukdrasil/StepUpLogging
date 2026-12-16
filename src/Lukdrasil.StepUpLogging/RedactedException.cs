namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Stands in for an exported event's exception whose text held a redaction match (ADR 0022 D2 amendment): its
/// <see cref="Exception.Message"/>, <see cref="StackTrace"/> and <see cref="ToString"/> return the redacted text of the original,
/// whose type name stays at the start of the full text. It carries no inner exception, so no sink can walk to an
/// unredacted one.
/// </summary>
internal sealed class RedactedException(string message, string? stackTrace, string text) : Exception(message)
{
    public override string? StackTrace => stackTrace;

    public override string ToString() => text;
}
