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
    public string? BlueprintVersion { get; private set; }

    public Guid? CurrentRevisionId { get; private set; }

    public long CurrentRevisionNumber { get; private set; }

    public long Version { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public DateTime? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc.HasValue;

    public bool HasRevision => CurrentRevisionId.HasValue;

    private ResearchProject() { }

    private static ResearchProject CreateCore(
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

            CurrentRevisionNumber = 0,

            Version = 0,

            CreatedAtUtc = utcNow,

            UpdatedAtUtc = utcNow
        };
    }
    public static ResearchProject Create(
    Guid ownerUserId,
    string name,
    ResearchProjectTemplate template,
    DateTime utcNow)
{
    // Transitional factory retained for existing
    // metadata-only project creation and fixtures.
    //
    // New methodology-oriented blueprints require
    // an explicit validated selection.

    if (template is
        ResearchProjectTemplate.Exploratory or
        ResearchProjectTemplate.Modular or
        ResearchProjectTemplate.Experiment or
        ResearchProjectTemplate.Pipeline)
    {
        throw new ArgumentException(
            "A versioned research blueprint selection is required.",
            nameof(template));
    }

    return CreateCore(
        ownerUserId,
        name,
        template,
        utcNow);
}

public static ResearchProject Create(
    Guid ownerUserId,
    string name,
    ResearchBlueprintSelection selection,
    DateTime utcNow)
{
    ArgumentNullException.ThrowIfNull(selection);

    var project = CreateCore(
        ownerUserId,
        name,
        selection.Template,
        utcNow);

    project.BlueprintVersion = selection.Version;

    return project;
}

    public void Rename(
        string name,
        DateTime utcNow)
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

    public WorkspaceRevision CreateNextRevision(
        Guid? expectedRevisionId,
        SourceArchive archive,
        DateTime utcNow)
    {
        EnsureActive();

        EnsureValidMutationTime(utcNow);

        EnsureRevisionStateIsConsistent();

        ArgumentNullException.ThrowIfNull(archive);

        if (expectedRevisionId == Guid.Empty)
        {
            throw new ArgumentException(
                "The expected revision identifier is invalid.",
                nameof(expectedRevisionId));
        }

        if (expectedRevisionId != CurrentRevisionId)
        {
            throw new WorkspaceRevisionConflictException(
                expectedRevisionId,
                CurrentRevisionId);
        }

        if (archive.ProjectId != Id)
        {
            throw new ArgumentException(
                "The source archive belongs to another project.",
                nameof(archive));
        }

        if (archive.CreatedAtUtc < CreatedAtUtc)
        {
            throw new ArgumentException(
                "The source archive cannot precede the project.",
                nameof(archive));
        }

        var nextRevisionNumber = checked(
            CurrentRevisionNumber + 1);

        var nextVersion = checked(
            Version + 1);

        // Complete validation and revision construction
        // before modifying the project aggregate.

        var revision = WorkspaceRevision.Create(
            Id,
            nextRevisionNumber,
            archive,
            utcNow);

        CurrentRevisionId = revision.Id;

        CurrentRevisionNumber = revision.RevisionNumber;

        UpdatedAtUtc = utcNow;

        Version = nextVersion;

        return revision;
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

    private void EnsureRevisionStateIsConsistent()
    {
        if (CurrentRevisionNumber < 0 ||
            CurrentRevisionId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "The project revision state is invalid.");
        }

        if (CurrentRevisionNumber == 0 &&
            CurrentRevisionId.HasValue)
        {
            throw new InvalidOperationException(
                "A project without revisions cannot have a current revision.");
        }

        if (CurrentRevisionNumber > 0 &&
            !CurrentRevisionId.HasValue)
        {
            throw new InvalidOperationException(
                "A project with revisions must have a current revision.");
        }
    }

    private void EnsureActive()
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException(
                "A deleted research project cannot be modified.");
        }
    }

    private void EnsureValidMutationTime(
        DateTime utcNow)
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