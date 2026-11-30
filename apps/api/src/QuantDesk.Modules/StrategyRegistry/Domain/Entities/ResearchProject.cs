using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Entities;

public sealed class ResearchProject
{
    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string NormalizedName { get; private set; } =
        string.Empty;

    public ResearchProjectTemplate Template { get; private set; }

    public Guid? CurrentRevisionId { get; private set; }

    public long Version { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public DateTime? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc.HasValue;

    private ResearchProject() { }

    public static ResearchProject Create(
        Guid ownerUserId,
        string name,
        ResearchProjectTemplate template,
        DateTime utcNow)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "Project owner is required.",
                nameof(ownerUserId));
        }

        if (!Enum.IsDefined(template))
        {
            throw new ArgumentOutOfRangeException(
                nameof(template),
                "Unsupported project template.");
        }

        EnsureUtc(utcNow);

        var validatedName =
            ResearchProjectNameRules.Validate(name);

        return new ResearchProject
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Name = validatedName,
            NormalizedName =
                ResearchProjectNameRules.Normalize(validatedName),
            Template = template,
            CurrentRevisionId = null,
            Version = 0,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void Rename(string name, DateTime utcNow)
    {
        EnsureActive();
        EnsureValidMutationTime(utcNow);

        var validatedName =
            ResearchProjectNameRules.Validate(name);

        if (string.Equals(
                Name,
                validatedName,
                StringComparison.Ordinal))
        {
            return;
        }

        var normalizedName =
            ResearchProjectNameRules.Normalize(validatedName);

        var nextVersion = checked(Version + 1);

        Name = validatedName;
        NormalizedName = normalizedName;
        UpdatedAtUtc = utcNow;
        Version = nextVersion;
    }

    public void MarkDeleted(DateTime utcNow)
    {
        EnsureUtc(utcNow);

        if (IsDeleted)
        {
            return;
        }

        EnsureValidMutationTime(utcNow);

        var nextVersion = checked(Version + 1);

        DeletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        Version = nextVersion;
    }

    private void EnsureActive()
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException(
                "A deleted research project cannot be modified.");
        }
    }

    private void EnsureValidMutationTime(DateTime utcNow)
    {
        EnsureUtc(utcNow);

        if (utcNow < UpdatedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(utcNow),
                "Mutation time cannot precede the last update.");
        }
    }

    private static void EnsureUtc(DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The timestamp must be UTC.",
                nameof(value));
        }
    }
}