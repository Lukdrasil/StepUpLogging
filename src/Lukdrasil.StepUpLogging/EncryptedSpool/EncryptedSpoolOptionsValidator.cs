using Microsoft.Extensions.Options;

namespace Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

/// <summary>
/// Fails host start naming every <see cref="EncryptedSpoolOptions"/> requirement that is not met,
/// instead of surfacing on the first audited operation (ADR 0007). Registered by
/// <see cref="StepUpLoggingEncryptedSpoolExtensions.AddEncryptedSpoolAuditSink"/>.
/// </summary>
internal sealed class EncryptedSpoolOptionsValidator : IValidateOptions<EncryptedSpoolOptions>
{
    /// <summary>The largest batch a receiver is asked to take in one request.</summary>
    private const int MaxDeliveryBatchSize = 1024;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, EncryptedSpoolOptions options)
    {
        List<string> failures = [];

        RequireNonEmpty(options.SpoolDirectory, nameof(EncryptedSpoolOptions.SpoolDirectory), failures);
        RequireEndpointBaseUrl(options.EndpointBaseUrl, failures);
        RequireNonEmpty(options.ModuleName, nameof(EncryptedSpoolOptions.ModuleName), failures);
        RequireNonEmpty(options.Version, nameof(EncryptedSpoolOptions.Version), failures);
        RequirePositive(options.MaxPayloadBytes, nameof(EncryptedSpoolOptions.MaxPayloadBytes), failures);
        RequirePositive(options.SpoolMaxBytes, nameof(EncryptedSpoolOptions.SpoolMaxBytes), failures);
        RequirePositive(options.SpoolMaxEntries, nameof(EncryptedSpoolOptions.SpoolMaxEntries), failures);
        RequireDefined(options.FullSpoolBehavior, nameof(EncryptedSpoolOptions.FullSpoolBehavior), failures);
        RequirePositive(options.DrainInterval, nameof(EncryptedSpoolOptions.DrainInterval), failures);
        RequirePositive(options.MaxDrainBackoff, nameof(EncryptedSpoolOptions.MaxDrainBackoff), failures);
        RequirePositive(options.ShutdownDrainTimeout, nameof(EncryptedSpoolOptions.ShutdownDrainTimeout), failures);
        RequirePositive(options.UnreadableRetryLimit, nameof(EncryptedSpoolOptions.UnreadableRetryLimit), failures);
        RequireValidHttpClientTimeout(options.DeliveryTimeout, failures);
        RequireInRange(options.DeliveryBatchSize, 1, MaxDeliveryBatchSize, nameof(EncryptedSpoolOptions.DeliveryBatchSize), failures);
        RequirePositive(options.SpoolFullRecheckInterval, nameof(EncryptedSpoolOptions.SpoolFullRecheckInterval), failures);

        if (options.OldestRecordMaxAge is { } oldestRecordMaxAge)
        {
            RequirePositive(oldestRecordMaxAge, nameof(EncryptedSpoolOptions.OldestRecordMaxAge), failures);
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void RequireNonEmpty(string value, string optionName, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be set.");
        }
    }

    /// <summary>
    /// One rule for every counted option, whatever it counts in: zero is <c>default</c> for
    /// <see cref="int"/>, <see cref="long"/> and <see cref="TimeSpan"/> alike.
    /// </summary>
    private static void RequirePositive<T>(T value, string optionName, List<string> failures)
        where T : struct, IComparable<T>
    {
        if (value.CompareTo(default) <= 0)
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be greater than zero.");
        }
    }

    private static void RequireDefined<TEnum>(TEnum value, string optionName, List<string> failures)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be one of {string.Join(", ", Enum.GetNames<TEnum>())}.");
        }
    }

    private static void RequireInRange(int value, int minimum, int maximum, string optionName, List<string> failures)
    {
        if (value < minimum || value > maximum)
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be between {minimum} and {maximum}.");
        }
    }

    /// <summary>
    /// <see cref="EncryptedSpoolOptions.DeliveryTimeout"/> is not a plain "greater than zero" option:
    /// <see cref="HttpClient.Timeout"/> also accepts <see cref="Timeout.InfiniteTimeSpan"/> (&lt;=
    /// zero itself, "never time out") as its one legal non-positive value. A generic
    /// <see cref="RequirePositive{T}"/> would reject that legitimate value along with zero and every
    /// other negative one, so this option gets its own rule instead.
    /// </summary>
    private static void RequireValidHttpClientTimeout(TimeSpan value, List<string> failures)
    {
        if (value <= TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
        {
            failures.Add(
                $"{nameof(EncryptedSpoolOptions)}.{nameof(EncryptedSpoolOptions.DeliveryTimeout)} must be greater than zero, " +
                $"or {nameof(Timeout)}.{nameof(Timeout.InfiniteTimeSpan)}.");
        }
    }

    /// <summary>
    /// Non-empty, an absolute http or https URI (the drain worker composes <c>{EndpointBaseUrl}/audit</c>
    /// by string concatenation, so a relative value would surface as a bare <see cref="UriFormatException"/>
    /// out of DI instead of here — and on Unix a rooted path like <c>/relative/audit</c> parses as an
    /// absolute <c>file:</c> URI, which the worker cannot post to), and without a query or fragment
    /// (either would compose a nonsense URI silently).
    /// </summary>
    private static void RequireEndpointBaseUrl(string value, List<string> failures)
    {
        var optionName = nameof(EncryptedSpoolOptions.EndpointBaseUrl);

        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be set.");
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must be an absolute http or https URI.");
            return;
        }

        if (!string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
        {
            failures.Add($"{nameof(EncryptedSpoolOptions)}.{optionName} must not contain a query string or fragment.");
        }
    }
}
