
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchProjectService
    : IResearchProjectService
{
    private const string ActiveNameConstraint =
        "ux_research_projects_owner_active_name";

    private readonly QuantDeskDbContext _context;

    private readonly TimeProvider _timeProvider;

    public ResearchProjectService(
        QuantDeskDbContext context,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task<ResearchProjectPage> ListOwnedAsync(
        Guid ownerUserId,
        int offset = 0,
        int limit = ResearchProjectPagination.DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset));
        }

        if (!ResearchProjectPagination.IsValid(
                offset,
                limit))
        {
            throw new ArgumentOutOfRangeException(
                nameof(limit));
        }

        // Read one additional record to determine
        // whether another page exists.

        var projects = await OwnedActiveProjects(ownerUserId)
            .AsNoTracking()
            .OrderByDescending(project => project.UpdatedAtUtc)
            .ThenBy(project => project.Id)
            .Skip(offset)
            .Take(limit + 1)
            .Select(project => new ResearchProjectSnapshot(
                project.Id,
                project.Name,
                project.Template,
                project.CurrentRevisionId,
                project.CurrentRevisionNumber,
                project.Version,
                project.CreatedAtUtc,
                project.UpdatedAtUtc,
                project.DeletedAtUtc,
                project.BlueprintVersion))
            .ToListAsync(cancellationToken);

        var hasMore = projects.Count > limit;

        if (hasMore)
        {
            projects.RemoveAt(projects.Count - 1);
        }

        return new ResearchProjectPage(
            projects.AsReadOnly(),
            offset,
            limit,
            hasMore);
    }

    public async Task<ResearchProjectSnapshot?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        if (projectId == Guid.Empty)
        {
            return null;
        }

        var project = await OwnedActiveProjects(ownerUserId)
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == projectId,
                cancellationToken);

        return project is null
            ? null
            : ResearchProjectSnapshot.FromProject(project);
    }

    public async Task<ResearchProjectCommandResult>
    CreateOwnedAsync(
        Guid ownerUserId,
        CreateResearchProjectRequest request,
        CancellationToken cancellationToken = default)
{
    ValidateOwner(ownerUserId);

    cancellationToken.ThrowIfCancellationRequested();

    if (request is null ||
        string.IsNullOrWhiteSpace(request.Name) ||
        !Enum.IsDefined(request.Template))
    {
        return ResearchProjectCommandResult.InvalidInput();
    }

    EnsureIndependentMutation();

    ResearchProject project;

    try
    {
        project = ResearchProject.Create(
            ownerUserId,
            request.Name,
            request.Template,
            GetUtcNow());
    }
    catch (ArgumentException)
    {
        return ResearchProjectCommandResult.InvalidInput();
    }

    try
    {
        _context.ResearchProjects.Add(project);

        return await PersistAsync(
            project,
            cancellationToken);
    }
    finally
    {
        _context.Entry(project).State =
            EntityState.Detached;
    }
}

    
public async Task<ResearchProjectCommandResult>
    RenameOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        RenameResearchProjectRequest request,
        CancellationToken cancellationToken = default)
{
    ValidateOwner(ownerUserId);

    cancellationToken.ThrowIfCancellationRequested();

    if (request is null ||
        projectId == Guid.Empty ||
        request.ExpectedVersion < 0 ||
        string.IsNullOrWhiteSpace(request.Name))
    {
        return ResearchProjectCommandResult.InvalidInput();
    }

    EnsureIndependentMutation();

    var project = await FindFreshOwnedProjectAsync(
        ownerUserId,
        projectId,
        cancellationToken);

    if (project is null)
    {
        return ResearchProjectCommandResult.NotFound();
    }

    try
    {
        if (project.Version != request.ExpectedVersion)
        {
            return ResearchProjectCommandResult.VersionConflict();
        }

        try
        {
            project.Rename(
                request.Name,
                GetMutationTimestamp(project));
        }
        catch (ArgumentException)
        {
            return ResearchProjectCommandResult.InvalidInput();
        }

        return await PersistAsync(
            project,
            cancellationToken);
    }
    finally
    {
        _context.Entry(project).State =
            EntityState.Detached;
    }
}


    public async Task<ResearchProjectCommandResult>
    DeleteOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        DeleteResearchProjectRequest request,
        CancellationToken cancellationToken = default)
{
    ValidateOwner(ownerUserId);

    cancellationToken.ThrowIfCancellationRequested();

    if (request is null ||
        projectId == Guid.Empty ||
        request.ExpectedVersion < 0)
    {
        return ResearchProjectCommandResult.InvalidInput();
    }

    EnsureIndependentMutation();

    var project = await FindFreshOwnedProjectAsync(
        ownerUserId,
        projectId,
        cancellationToken);

    if (project is null)
    {
        return ResearchProjectCommandResult.NotFound();
    }

    try
    {
        if (project.Version != request.ExpectedVersion)
        {
            return ResearchProjectCommandResult.VersionConflict();
        }

        project.MarkDeleted(
            GetMutationTimestamp(project));

        return await PersistAsync(
            project,
            cancellationToken);
    }
    finally
    {
        _context.Entry(project).State =
            EntityState.Detached;
    }
}

    private IQueryable<ResearchProject> OwnedActiveProjects(
        Guid ownerUserId)
    {
        return _context.ResearchProjects.Where(
            project =>
                project.OwnerUserId == ownerUserId &&
                project.DeletedAtUtc == null);
    }

private void EnsureIndependentMutation()
{
    if (_context.Database.CurrentTransaction is not null ||
        System.Transactions.Transaction.Current is not null ||
        _context.ChangeTracker.HasChanges())
    {
        throw new InvalidOperationException(
            "Research project mutations require " +
            "an independent unit of work.");
    }
}

private async Task<ResearchProject?>
    FindFreshOwnedProjectAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken)
{
    var trackedEntries = _context.ChangeTracker
        .Entries<ResearchProject>()
        .Where(entry =>
            entry.Entity.Id == projectId)
        .ToArray();

    foreach (var entry in trackedEntries)
    {
        entry.State = EntityState.Detached;
    }

    return await OwnedActiveProjects(ownerUserId)
        .SingleOrDefaultAsync(
            project => project.Id == projectId,
            cancellationToken);
}
    private async Task<ResearchProjectCommandResult>
    PersistAsync(
        ResearchProject project,
        CancellationToken cancellationToken)
{
    try
    {
        await _context.SaveChangesAsync(
            cancellationToken);

        return ResearchProjectCommandResult.Success(
            ResearchProjectSnapshot.FromProject(project));
    }
    catch (DbUpdateConcurrencyException)
    {
        return ResearchProjectCommandResult.VersionConflict();
    }
    catch (DbUpdateException exception)
        when (IsActiveNameConflict(exception))
    {
        return ResearchProjectCommandResult.NameConflict();
    }
}

    private static bool IsActiveNameConflict(
        DbUpdateException exception)
    {
        return exception.InnerException is PostgresException postgres
            && postgres.SqlState ==
                PostgresErrorCodes.UniqueViolation
            && string.Equals(
                postgres.ConstraintName,
                ActiveNameConstraint,
                StringComparison.Ordinal);
    }

    private static void ValidateOwner(
        Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid internal owner identifier is required.",
                nameof(ownerUserId));
        }
    }

    private DateTime GetUtcNow()
    {
        var now =
            _timeProvider.GetUtcNow().UtcDateTime;

        // PostgreSQL timestamps use microsecond precision.
        // Align the returned application timestamp with
        // the precision supported by the database.

        var ticks = now.Ticks - now.Ticks % 10;

        return new DateTime(
            ticks,
            DateTimeKind.Utc);
    }

    private DateTime GetMutationTimestamp(
        ResearchProject project)
    {
        var now = GetUtcNow();

        // A backward adjustment to the system clock
        // must not produce an invalid project timeline.

        return now < project.UpdatedAtUtc
            ? project.UpdatedAtUtc
            : now;
    }
}
