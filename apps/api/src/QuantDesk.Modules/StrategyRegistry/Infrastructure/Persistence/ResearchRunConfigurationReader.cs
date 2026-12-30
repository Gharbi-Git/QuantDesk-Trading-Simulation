
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchRunConfigurationReader
{
    private readonly QuantDeskDbContext _context;

    private readonly IResearchWorkspaceService _workspaceService;

    public ResearchRunConfigurationReader(
        QuantDeskDbContext context,
        IResearchWorkspaceService workspaceService)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(workspaceService);

        _context = context;
        _workspaceService = workspaceService;
    }

    public Task<ResearchRunConfigurationList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        return ReadOwnedAsync(
            ownerUserId,
            projectId,
            configurationId: null,
            cancellationToken);
    }

    public async Task<ResearchRunConfigurationView?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid configurationId,
        CancellationToken cancellationToken = default)
    {
        var result =
            await ReadOwnedAsync(
                ownerUserId,
                projectId,
                configurationId,
                cancellationToken);

        return result?.Items.SingleOrDefault();
    }

    private async Task<ResearchRunConfigurationList?> ReadOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid? configurationId,
        CancellationToken cancellationToken)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty owner identifier is required.",
                nameof(ownerUserId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            configurationId == Guid.Empty)
        {
            return null;
        }

        // The reader owns its transaction.
        //
        // The workspace service must share this
        // same scoped database context.

        if (_context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException(
                "The configuration reader requires its own transaction.");
        }

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken);

        // Ownership must be established before
        // reading configuration or workspace contents.

        var project =
            await _context.ResearchProjects
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate =>
                        candidate.Id == projectId &&
                        candidate.OwnerUserId == ownerUserId &&
                        candidate.DeletedAtUtc == null,
                    cancellationToken);

        if (project is null)
        {
            await transaction.CommitAsync(
                cancellationToken);

            return null;
        }

        if (project.CurrentRevisionId.HasValue !=
            (project.CurrentRevisionNumber > 0))
        {
            throw new InvalidDataException(
                "The project has an inconsistent revision pointer.");
        }

        var query =
            _context.RunConfigurations
                .AsNoTracking()
                .Where(configuration =>
                    configuration.ProjectId == projectId);

        // Detail requests retrieve only the requested
        // configuration, not the entire collection.

        if (configurationId.HasValue)
        {
            var requestedId =
                configurationId.Value;

            query =
                query.Where(configuration =>
                    configuration.Id == requestedId);
        }

        var configurations =
            await query
                .OrderBy(configuration =>
                    configuration.NormalizedName)
                .ThenBy(configuration =>
                    configuration.Id)
                .ToArrayAsync(cancellationToken);

        WorkspaceSnapshot? workspace = null;

        // Do not decompress an archive when there
        // are no configurations requiring resolution.
        //
        // Legacy projects without saved revisions
        // deliberately retain a null workspace.

        if (configurations.Length > 0 &&
            project.CurrentRevisionId.HasValue)
        {
            var loaded =
                await _workspaceService.LoadOwnedAsync(
                    ownerUserId,
                    projectId,
                    cancellationToken);

            if (loaded is null ||
                loaded.Revision is null ||
                loaded.Project.Id != project.Id ||
                loaded.Revision.Id != project.CurrentRevisionId ||
                loaded.Revision.RevisionNumber !=
                    project.CurrentRevisionNumber)
            {
                throw new InvalidDataException(
                    "The configuration workspace revision could not be resolved consistently.");
            }

            workspace = loaded.Workspace;
        }

        var items =
            configurations
                .Select(configuration =>
                    new ResearchRunConfigurationView(
                        ResearchRunConfigurationSnapshot
                            .FromConfiguration(configuration),

                        ResearchRunConfigurationEntryPoint
                            .Resolve(
                                configuration.EntryPointFileId,
                                workspace),

                        project.CurrentRevisionId))
                .ToArray();

        var result =
            new ResearchRunConfigurationList(
                project.Id,
                project.CurrentRevisionId,
                project.CurrentRevisionNumber,
                Array.AsReadOnly(items));

        await transaction.CommitAsync(
            cancellationToken);

        return result;
    }
}
