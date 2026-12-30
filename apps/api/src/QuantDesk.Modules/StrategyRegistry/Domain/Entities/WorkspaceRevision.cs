namespace QuantDesk.Modules.StrategyRegistry.Domain.Entities;

public sealed class WorkspaceRevision
{
    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public long RevisionNumber { get; private set; }

    public Guid SourceArchiveId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    private WorkspaceRevision() { }

    internal static WorkspaceRevision Create(
        Guid projectId,
        long revisionNumber,
        SourceArchive archive,
        DateTime utcNow)
    {
        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "A project identifier is required.",
                nameof(projectId));
        }

        if (revisionNumber < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(revisionNumber),
                "Revision numbers must be positive.");
        }

        ArgumentNullException.ThrowIfNull(archive);

        if (archive.ProjectId != projectId)
        {
            throw new ArgumentException(
                "The archive belongs to another project.",
                nameof(archive));
        }

        if (utcNow.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The timestamp must be UTC.",
                nameof(utcNow));
        }

        if (utcNow < archive.CreatedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(utcNow),
                "A revision cannot precede its source archive.");
        }

        if (!archive.VerifyIntegrity())
        {
            throw new InvalidDataException(
                "The source archive failed integrity verification.");
        }

        return new WorkspaceRevision
        {
            Id = Guid.NewGuid(),

            ProjectId = projectId,

            RevisionNumber = revisionNumber,

            SourceArchiveId = archive.Id,

            CreatedAtUtc = utcNow
        };
    }
}