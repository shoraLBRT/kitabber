namespace Platform.Modules.FeatureFlags;

/// <summary>A value of a flag an operator set (ADR-0125); a flag without a row has its default from the catalog.</summary>
public sealed class FeatureFlag
{
    public required string Name { get; init; }

    public bool Enabled { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
