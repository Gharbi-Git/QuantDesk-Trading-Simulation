
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed partial class ResearchRunConfigurationWriter
{
    private readonly QuantDeskDbContext _context;

    private readonly IResearchWorkspaceService _workspaceService;

    private readonly TimeProvider _timeProvider;

    public ResearchRunConfigurationWriter(
        QuantDeskDbContext context,
        IResearchWorkspaceService workspaceService,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(workspaceService);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _workspaceService = workspaceService;
        _timeProvider = timeProvider;
    }

    public async Task<ResearchRunConfigurationCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CreateResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            request is null ||
            !request.IsValid)
        {
            return ResearchRunConfigurationCommandResult
                .InvalidInput();
        }

        EnsureMutationContext();

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        RunConfiguration? configuration = null;

        try
        {
            // Lock the parent project before inspecting
            // its current revision or configuration set.

            var project =
                await LockOwnedProjectAsync(
                    ownerUserId,
                    projectId,
                    cancellationToken);

            if (project is null)
            {
                return ResearchRunConfigurationCommandResult
                    .ProjectNotFound();
            }

            if (project.CurrentRevisionId !=
                request.ExpectedRevisionId)
            {
                return ResearchRunConfigurationCommandResult
                    .WorkspaceRevisionConflict();
            }

            // The injected workspace service must share
            // the writer's scoped database context.

            var workspace =
                await LoadLockedWorkspaceAsync(
                    ownerUserId,
                    project,
                    cancellationToken);

            var entryPoint =
                ResearchRunConfigurationEntryPoint.Resolve(
                    request.EntryPointFileId!,
                    workspace.Workspace);

            if (!entryPoint.IsAvailable)
            {
                return ResearchRunConfigurationCommandResult
                    .EntryPointUnavailable();
            }

            // Delegate detailed validation and
            // normalization to the existing domain entity.

            try
            {
                configuration =
                    RunConfiguration.Create(
                        project,
                        workspace.Workspace,
                        request.Name!,
                        request.EntryPointFileId!,
                        GetUtcTimestamp(project.UpdatedAtUtc),
                        request.Mode,
                        request.EnvironmentProfileId,
                        request.ResourceProfileId,
                        request.ParametersJson,
                        request.WorkingDirectory);
            }
            catch (ArgumentException)
            {
                return ResearchRunConfigurationCommandResult
                    .InvalidInput();
            }

            // The domain entity owns name normalization.
            // Do not implement a second normalization policy.

            var nameExists =
                await _context.RunConfigurations
                    .AsNoTracking()
                    .AnyAsync(
                        candidate =>
                            candidate.ProjectId == projectId &&
                            candidate.NormalizedName ==
                                configuration.NormalizedName,
                        cancellationToken);

            if (nameExists)
            {
                return ResearchRunConfigurationCommandResult
                    .NameConflict();
            }

            var existingCount =
                await _context.RunConfigurations
                    .CountAsync(
                        candidate =>
                            candidate.ProjectId == projectId,
                        cancellationToken);

            if (existingCount >=
                RunConfigurationRules.MaxConfigurationsPerProject)
            {
                return ResearchRunConfigurationCommandResult
                    .LimitExceeded();
            }

            _context.RunConfigurations.Add(
                configuration);

            await _context.SaveChangesAsync(
                cancellationToken);

            var snapshot =
                ResearchRunConfigurationSnapshot
                    .FromConfiguration(configuration);

            await transaction.CommitAsync(
                cancellationToken);

            return ResearchRunConfigurationCommandResult
                .Success(snapshot);
        }
        finally
        {
            // Never leave a candidate configuration
            // tracked after a successful or failed command.
            //
            // Uncommitted transactions are rolled back
            // by asynchronous transaction disposal.

            if (configuration is not null)
            {
                _context.Entry(configuration).State =
                    EntityState.Detached;
            }
        }
    }

    private async Task<ResearchProject?> LockOwnedProjectAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        // Interpolated SQL values are parameterized by EF Core.
        //
        // Materialize directly rather than composing an
        // additional SQL query around the locking statement.

        var projects =
            await _context.ResearchProjects
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM research_projects
                    WHERE id = {projectId}
                      AND owner_user_id = {ownerUserId}
                      AND deleted_at_utc IS NULL
                    FOR NO KEY UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        return projects.SingleOrDefault();
    }

    private async Task<ResearchWorkspaceSnapshot>
        LoadLockedWorkspaceAsync(
            Guid ownerUserId,
            ResearchProject project,
            CancellationToken cancellationToken)
    {
        var loaded =
            await _workspaceService.LoadOwnedAsync(
                ownerUserId,
                project.Id,
                cancellationToken);

        if (loaded is null ||
            loaded.Revision is null ||
            loaded.Project.Id != project.Id ||
            loaded.Revision.Id != project.CurrentRevisionId ||
            loaded.Revision.RevisionNumber !=
                project.CurrentRevisionNumber ||
            loaded.Project.Version != project.Version)
        {
            throw new InvalidDataException(
                "The locked project workspace could not be resolved consistently.");
        }

        return loaded;
    }

    private void EnsureMutationContext()
    {
        if (_context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException(
                "Configuration mutations require their own transaction.");
        }

        if (_context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "Configuration mutations require a context without pending changes.");
        }
    }

    private static void ValidateOwner(Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty owner identifier is required.",
                nameof(ownerUserId));
        }
    }

    private DateTime GetUtcTimestamp(DateTime minimum)
    {
        var now =
            _timeProvider.GetUtcNow().UtcDateTime;

        // PostgreSQL timestamps have microsecond precision.
        // Align the domain value before persisting it.

        var timestamp =
            new DateTime(
                now.Ticks - now.Ticks % 10,
                DateTimeKind.Utc);

        return timestamp < minimum
            ? minimum
            : timestamp;
    }
}
