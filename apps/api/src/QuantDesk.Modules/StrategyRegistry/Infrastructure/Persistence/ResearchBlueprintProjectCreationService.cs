
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchBlueprintProjectCreationService
    : IResearchBlueprintProjectCreationService
{
    private readonly QuantDeskDbContext _context;

    private readonly IResearchWorkspaceScaffoldGenerator _generator;

    private readonly ISourceArchiveWriter _archiveWriter;

    private readonly TimeProvider _timeProvider;

    public ResearchBlueprintProjectCreationService(
        QuantDeskDbContext context,
        IResearchWorkspaceScaffoldGenerator generator,
        ISourceArchiveWriter archiveWriter,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(archiveWriter);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _generator = generator;
        _archiveWriter = archiveWriter;
        _timeProvider = timeProvider;
    }

    public async Task<ResearchProjectCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            CreateResearchBlueprintProjectRequest? request,
            CancellationToken cancellationToken = default)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid internal owner identifier is required.",
                nameof(ownerUserId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (request is null ||
            string.IsNullOrWhiteSpace(request.Name))
        {
            return ResearchProjectCommandResult.InvalidInput();
        }

        if (!ResearchBlueprintRules
                .TryParseSelectableIdentifier(
                    request.BlueprintId,
                    out var template))
        {
            return ResearchProjectCommandResult.InvalidInput();
        }

        if (!ResearchBlueprintRules.IsSupportedVersion(
                template,
                request.BlueprintVersion))
        {
            return ResearchProjectCommandResult.InvalidInput();
        }

        var selection =
            ResearchBlueprintSelection.Create(
                template,
                request.BlueprintVersion!);

        // The creation operation owns its transaction.
        //
        // Reject contexts containing unrelated pending
        // mutations to avoid committing someone else's
        // database changes.

        if (_context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null ||
            _context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "Blueprint creation requires an independent transaction " +
                "and a clean persistence context.");
        }

        var timestamp = GetUtcNow();

        ResearchProject project;

        try
        {
            project = ResearchProject.Create(
                ownerUserId,
                request.Name,
                selection,
                timestamp);
        }
        catch (ArgumentException)
        {
            return ResearchProjectCommandResult.InvalidInput();
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Prepare and validate the source archive
        // before opening the database transaction.

        var workspace =
            _generator.Generate(selection);

        var archive =
            _archiveWriter.Create(
                project.Id,
                workspace,
                timestamp);

        cancellationToken.ThrowIfCancellationRequested();

        WorkspaceRevision? revision = null;

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                cancellationToken);

        try
        {
            // Step 1:
            // Insert the project without a revision pointer.
            //
            // This establishes the principal row required
            // by the archive and revision foreign keys.

            _context.ResearchProjects.Add(project);

            await _context.SaveChangesAsync(
                cancellationToken);

            // Step 2:
            // Insert the immutable initial source archive.

            _context.SourceArchives.Add(archive);

            await _context.SaveChangesAsync(
                cancellationToken);

            // Step 3:
            // Create revision 1 through the domain aggregate.
            //
            // CreateNextRevision also updates the project's
            // current revision pointer and concurrency version.

            revision = project.CreateNextRevision(
                expectedRevisionId: null,
                archive,
                timestamp);

            _context.WorkspaceRevisions.Add(revision);

            await _context.SaveChangesAsync(
                cancellationToken);

            // Prepare the result before committing.
            // The successful result describes revision 1.

            var snapshot =
                ResearchProjectSnapshot.FromProject(project);

            var result =
                ResearchProjectCommandResult.Success(snapshot);

            await transaction.CommitAsync(
                cancellationToken);

            return result;
        }
        catch (DbUpdateException exception)
            when (
                exception.InnerException is PostgresException
                {
                    SqlState: "23505",
                    ConstraintName:
                        "ux_research_projects_owner_active_name"
                })
        {
            // Duplicate active project name.
            //
            // The unique database index remains the
            // authoritative protection against concurrent
            // creation of the same owner-scoped name.

            await transaction.RollbackAsync(
                CancellationToken.None);

            return ResearchProjectCommandResult.NameConflict();
        }
        finally
        {
            // Prevent failed or rolled-back candidates
            // from remaining in the change tracker.
            //
            // Unexpected exceptions propagate.
            // Disposal rolls back an uncommitted transaction.

            if (revision is not null)
            {
                _context.Entry(revision).State =
                    EntityState.Detached;
            }

            _context.Entry(archive).State =
                EntityState.Detached;

            _context.Entry(project).State =
                EntityState.Detached;
        }
    }

    private DateTime GetUtcNow()
    {
        var utcNow =
            _timeProvider.GetUtcNow().UtcDateTime;

        // PostgreSQL timestamps have microsecond precision.

        return new DateTime(
            utcNow.Ticks - utcNow.Ticks % 10,
            DateTimeKind.Utc);
    }
}
