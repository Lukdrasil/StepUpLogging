using System.Globalization;

namespace Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

/// <summary>
/// The naming rule for spool files, shared by everything that reads or writes the spool
/// directory (ADR 0020 D3).
/// </summary>
internal static class SpoolFile
{
    private const string CreatedUtcFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";

    /// <summary>The characters <see cref="CreatedUtcFormat"/> produces: the instant a file name starts with.</summary>
    private const int CreatedUtcLength = 23;

    /// <summary>Extension of a complete, readable spool file.</summary>
    internal const string EnvelopeExtension = ".env";

    /// <summary>
    /// Extension of a group file: the records one fsync committed together, their envelopes
    /// concatenated in the order they arrived (ADR 0020 D1, D3 as amended).
    /// </summary>
    internal const string GroupExtension = ".grp";

    /// <summary>Extension of a file still being written, invisible to readers.</summary>
    internal const string TemporaryExtension = ".tmp";

    /// <summary>
    /// The file name of <paramref name="envelope"/>: the creation instant first, so lexicographic
    /// order is chronological order, then the event id, so two records created in the same tick
    /// cannot collide.
    /// </summary>
    internal static string NameFor(SpoolEnvelope envelope) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{envelope.CreatedUtc.UtcDateTime.ToString(CreatedUtcFormat, CultureInfo.InvariantCulture)}-{envelope.EventId:D}{EnvelopeExtension}");

    /// <summary>
    /// The file name of a group of <paramref name="count"/> records whose first record would be named
    /// <paramref name="firstRecordFileName"/>: it sorts where that record would, and names its record
    /// count, so a measure of the directory counts every record without opening the file.
    /// </summary>
    internal static string GroupNameFor(string firstRecordFileName, int count) =>
        string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(firstRecordFileName)}.{count}{GroupExtension}");

    /// <summary>True for a file the drain reads: an envelope file or a group file, never one still being written.</summary>
    internal static bool IsSpooled(string path) =>
        path.EndsWith(EnvelopeExtension, StringComparison.Ordinal) || path.EndsWith(GroupExtension, StringComparison.Ordinal);

    /// <summary>
    /// How many records the file at <paramref name="path"/> holds by its name: the count a group
    /// file's name carries, 1 for every other file (an envelope, a <c>.tmp</c>, a foreign name).
    /// </summary>
    internal static int RecordCountOf(string path)
    {
        if (!path.EndsWith(GroupExtension, StringComparison.Ordinal))
        {
            return 1;
        }

        var stem = Path.GetFileNameWithoutExtension(path.AsSpan());
        var count = stem[(stem.LastIndexOf('.') + 1)..];
        return int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var records) && records > 0 ? records : 1;
    }

    /// <summary>The creation instant in the name of <paramref name="path"/>, or <see langword="null"/> for a foreign name.</summary>
    internal static DateTimeOffset? CreatedUtcOrNull(string path)
    {
        var name = Path.GetFileName(path.AsSpan());
        return name.Length >= CreatedUtcLength
            && DateTimeOffset.TryParseExact(
                name[..CreatedUtcLength],
                CreatedUtcFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var createdUtc)
                ? createdUtc
                : null;
    }
}
