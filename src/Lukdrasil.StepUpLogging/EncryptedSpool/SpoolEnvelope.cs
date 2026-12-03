using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

/// <summary>
/// The thin outer object the spool stores: the encryptor's opaque blob, plus the identity and
/// creation instant of the record in clear, so the drain worker can order and deduplicate without
/// decrypting anything (ADR 0017 D4).
/// </summary>
internal sealed record SpoolEnvelope
{
    /// <summary>The <c>EventId</c> of the audit record this envelope carries.</summary>
    [JsonPropertyName("eventId")]
    public required Guid EventId { get; init; }

    /// <summary>The instant the audit record was created.</summary>
    [JsonPropertyName("createdUtc")]
    public required DateTimeOffset CreatedUtc { get; init; }

    /// <summary>
    /// The opaque blob returned by <see cref="IAuditPayloadEncryptor.EncryptAsync"/>. The spool
    /// never interprets it.
    /// </summary>
    [JsonPropertyName("payload")]
    public required byte[] Payload { get; init; }

    /// <summary>Serializes this envelope to the bytes the spool stores on disk.</summary>
    public byte[] ToUtf8Bytes() => JsonSerializer.SerializeToUtf8Bytes(this, SpoolEnvelopeJsonContext.Default.SpoolEnvelope);

    /// <summary>
    /// Reads an envelope from the bytes the spool stores on disk: <see langword="null"/> for the
    /// JSON literal <c>null</c>, a <see cref="JsonException"/> for unparseable
    /// input or a missing required member.
    /// </summary>
    public static SpoolEnvelope? FromUtf8Bytes(ReadOnlySpan<byte> utf8Json) =>
        JsonSerializer.Deserialize(utf8Json, SpoolEnvelopeJsonContext.Default.SpoolEnvelope);

    /// <summary>
    /// Reads the envelopes concatenated in a group file (or in a <c>.tmp</c> holding one or more),
    /// each with its exact bytes, which are the bytes its own envelope file would hold. A
    /// <see cref="JsonException"/> for input that is truncated, unparseable, or holds anything but
    /// envelopes, the literal <c>null</c> included; an empty list for input with no value at all.
    /// </summary>
    public static List<(SpoolEnvelope Envelope, byte[] Bytes)> ManyFromUtf8Bytes(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { AllowMultipleValues = true });
        List<(SpoolEnvelope, byte[])> envelopes = [];
        while (reader.Read())
        {
            var start = checked((int)reader.TokenStartIndex);
            reader.Skip();
            var bytes = utf8Json[start..checked((int)reader.BytesConsumed)];
            var envelope = FromUtf8Bytes(bytes) ?? throw new JsonException("A spooled value is the JSON literal null, not an envelope.");
            envelopes.Add((envelope, bytes.ToArray()));
        }

        return envelopes;
    }
}
