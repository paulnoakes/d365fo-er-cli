namespace D365FO.Er.Cli.Configurations;

/// <summary>A reference to a specific version of an ER object: "{GUID},N" in the XML.</summary>
public sealed record VersionRef(string Id, int? Version)
{
    /// <summary>
    /// Parses "{GUID},N" or "{GUID}". GUIDs are returned in upper case, because the
    /// exports mix upper and lower case for the same GUID.
    /// </summary>
    public static VersionRef? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split(',', 2);
        int? version = parts.Length == 2 && int.TryParse(parts[1], out var n) ? n : null;
        return new VersionRef(parts[0].Trim().ToUpperInvariant(), version);
    }
}

/// <summary>Summary of one exported ER configuration version (one file).</summary>
public sealed record ConfigurationInfo(
    string File,
    ConfigurationSummary Configuration,
    IReadOnlyList<ComponentSummary> Components);

/// <summary>The configuration (ERSolution) and its version (ERSolutionVersion).</summary>
public sealed record ConfigurationSummary(
    string Id,
    string Name,
    string? Description,
    string Kind,
    int? Version,
    string? PublicVersion,
    string? Status,
    string? Vendor,
    IReadOnlyList<string> CountryRegionCodes,
    VersionRef? Parent);

/// <summary>
/// One component of the configuration: a data model, model mapping, format or
/// format mapping. Only the properties that apply to the kind are set.
/// </summary>
public sealed record ComponentSummary(
    string Kind,
    string Id,
    int? Version,
    string? Name,
    VersionRef? DerivedFrom,
    bool HasDelta)
{
    /// <summary>Data model: names of the root record types.</summary>
    public IReadOnlyList<string>? Roots { get; init; }

    /// <summary>Model mapping: the data model it maps.</summary>
    public ModelLink? Model { get; init; }

    /// <summary>Model mapping: "ToModel" or "ToDestination" (import).</summary>
    public string? Direction { get; init; }

    /// <summary>Format mapping: the format it binds.</summary>
    public VersionRef? Format { get; init; }

    /// <summary>Format: the kinds of file it makes, or reads for an import (XML, Text, Excel, Word, JSON, PDF).</summary>
    public IReadOnlyList<string>? FileTypes { get; init; }

    /// <summary>Format: true when the format reads (imports) files.</summary>
    public bool? Import { get; init; }
}

/// <summary>The data model that a model mapping uses.</summary>
public sealed record ModelLink(string Id, int? Version, string? Name, string? Root);
