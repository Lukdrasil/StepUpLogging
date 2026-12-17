using Microsoft.Extensions.Configuration;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// The configuration section <c>AddStepUpLogging</c> binds the options from, resolved once per call. Under the default
/// name <see cref="DefaultName"/> it falls back to the legacy <see cref="LegacyName"/> section when <c>StepUp</c> holds
/// no key. The choice is per section, never per key, so a list option never mixes entries of both sections. An explicit
/// name is used as given, with no fallback.
/// </summary>
internal sealed record OptionsSection(IConfigurationSection Section, LegacySectionUse Legacy)
{
    /// <summary>The default section name.</summary>
    internal const string DefaultName = "StepUp";

    /// <summary>The section name before <see cref="DefaultName"/>, still read when <see cref="DefaultName"/> holds no key.</summary>
    internal const string LegacyName = "SerilogStepUp";

    /// <summary>The section to bind for <paramref name="name"/>, the <c>configSectionName</c> of <c>AddStepUpLogging</c>.</summary>
    internal static OptionsSection Resolve(IConfiguration config, string name)
    {
        var section = config.GetSection(name);
        if (!string.Equals(name, DefaultName, StringComparison.Ordinal))
        {
            return new(section, LegacySectionUse.None);
        }

        var legacy = config.GetSection(LegacyName);
        if (!HasKeys(legacy))
        {
            return new(section, LegacySectionUse.None);
        }

        return HasKeys(section) ? new(section, LegacySectionUse.Ignored) : new(legacy, LegacySectionUse.InUse);
    }

    private static bool HasKeys(IConfigurationSection section) => section.GetChildren().Any();
}

/// <summary>How the legacy <see cref="OptionsSection.LegacyName"/> section took part in resolving the options section.</summary>
internal enum LegacySectionUse
{
    /// <summary>The legacy section is not set, or the caller named the section explicitly.</summary>
    None,

    /// <summary>The options are bound from the legacy section, because <see cref="OptionsSection.DefaultName"/> holds no key.</summary>
    InUse,

    /// <summary>The legacy section is set but not read, because <see cref="OptionsSection.DefaultName"/> holds a key.</summary>
    Ignored,
}
