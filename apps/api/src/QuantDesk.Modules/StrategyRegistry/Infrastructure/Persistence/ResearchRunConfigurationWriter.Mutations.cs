
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed partial class ResearchRunConfigurationWriter
{
    public async Task<ResearchRunConfigurationCommandResult>
        UpdateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid configurationId,
            UpdateResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            configurationId == Guid.Empty ||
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

            configuration =
                await LoadConfigurationForMutationAsync(
                    projectId,
                    configurationId,
                    cancellationToken);

            if (configuration is null)
            {
                return ResearchRunConfigurationCommandResult
                    .ConfigurationNotFound();
            }

            if (configuration.Version !=
                request.ExpectedVersion)
            {
                return ResearchRunConfigurationCommandResult
                    .VersionConflict();
            }

            if (project.CurrentRevisionId !=
                request.ExpectedRevisionId)
            {
                return ResearchRunConfigurationCommandResult
                    .WorkspaceRevisionConflict();
            }

            var workspace =
                await LoadLockedWorkspaceAsync(
                    ownerUserId,
                    project,
                    cancellationToken);

            // An existing broken entry-point reference
            // may be retained while editing other settings.
            //
            // Selecting a different entry point requires
            // an existing Python file.

            if (!string.Equals(
                    configuration.EntryPointFileId,
                    request.EntryPointFileId,
                    StringComparison.Ordinal))
            {
                ResearchRunConfigurationEntryPoint entryPoint;

                try
                {
                    entryPoint =
                        ResearchRunConfigurationEntryPoint
                            .Resolve(
                                request.EntryPointFileId!,
                                workspace.Workspace);
                }
                catch (ArgumentException)
                {
                    return ResearchRunConfigurationCommandResult
                        .InvalidInput();
                }

                if (!entryPoint.IsAvailable)
                {
                    return ResearchRunConfigurationCommandResult
                        .EntryPointUnavailable();
                }
            }

            var originalVersion =
                configuration.Version;

            var minimumTimestamp =
                configuration.UpdatedAtUtc >
                    project.UpdatedAtUtc
                    ? configuration.UpdatedAtUtc
                    : project.UpdatedAtUtc;

            // Delegate detailed validation, normalization,
            // parameter handling and no-op detection to
            // the existing RunConfiguration domain entity.

            try
            {
                configuration.Update(
                    project,
                    workspace.Workspace,
                    request.Name!,
                    request.EntryPointFileId!,
                    request.Mode,
                    request.EnvironmentProfileId,
                    request.ResourceProfileId,
                    GetUtcTimestamp(minimumTimestamp),
                    request.ParametersJson,
                        request.WorkingDirectory);
            }
            catch (ArgumentException)
            {
                return ResearchRunConfigurationCommandResult
                    .InvalidInput();
            }

            // The normalized name must remain unique
            // within this project, excluding this record.

            var nameExists =
                await _context.RunConfigurations
                    .AsNoTracking()
                    .AnyAsync(
                        candidate =>
                            candidate.ProjectId == projectId &&
                            candidate.Id != configurationId &&
                            candidate.NormalizedName ==
                                configuration.NormalizedName,
                        cancellationToken);

            if (nameExists)
            {
                return ResearchRunConfigurationCommandResult
                    .NameConflict();
            }

            if (configuration.Version != originalVersion)
            {
                await _context.SaveChangesAsync(
                    cancellationToken);
            }

            var snapshot =
                ResearchRunConfigurationSnapshot
                    .FromConfiguration(configuration);

            await transaction.CommitAsync(
                cancellationToken);

            return ResearchRunConfigurationCommandResult
                .Success(snapshot);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ResearchRunConfigurationCommandResult
                .VersionConflict();
        }
        finally
        {
            if (configuration is not null)
            {
                _context.Entry(configuration).State =
                    EntityState.Detached;
            }
        }
    }

    public async Task<ResearchRunConfigurationCommandResult>
        DeleteOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid configurationId,
            DeleteResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            configurationId == Guid.Empty ||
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

            configuration =
                await LoadConfigurationForMutationAsync(
                    projectId,
                    configurationId,
                    cancellationToken);

            if (configuration is null)
            {
                return ResearchRunConfigurationCommandResult
                    .ConfigurationNotFound();
            }

            if (configuration.Version !=
                request.ExpectedVersion)
            {
                return ResearchRunConfigurationCommandResult
                    .VersionConflict();
            }

            // Deletion deliberately does not require
            // workspace loading or a valid entry point.
            //
            // Broken configurations must remain removable.

            var snapshot =
                ResearchRunConfigurationSnapshot
                    .FromConfiguration(configuration);

            _context.RunConfigurations.Remove(
                configuration);

            await _context.SaveChangesAsync(
                cancellationToken);

            await transaction.CommitAsync(
                cancellationToken);

            return ResearchRunConfigurationCommandResult
                .Success(snapshot);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ResearchRunConfigurationCommandResult
                .VersionConflict();
        }
        finally
        {
            if (configuration is not null)
            {
                _context.Entry(configuration).State =
                    EntityState.Detached;
            }
        }
    }

    private async Task<RunConfiguration?>
        LoadConfigurationForMutationAsync(
            Guid projectId,
            Guid configurationId,
            CancellationToken cancellationToken)
    {
        // Always retrieve the committed configuration
        // after acquiring the parent project lock.
        //
        // Never rely on potentially stale tracked state.

        var configuration =
            await _context.RunConfigurations
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate =>
                        candidate.ProjectId == projectId &&
                        candidate.Id == configurationId,
                    cancellationToken);

        if (configuration is null)
        {
            return null;
        }

        // EnsureMutationContext has already rejected
        // pending changes. Any previously tracked copy
        // of this record can therefore be detached safely.

        var trackedCopies =
            _context.ChangeTracker
                .Entries<RunConfiguration>()
                .Where(entry =>
                    entry.Entity.Id == configurationId)
                .ToArray();

        foreach (var entry in trackedCopies)
        {
            entry.State = EntityState.Detached;
        }

        // Attach the fresh entity before updating it,
        // preserving its original concurrency version.

        _context.RunConfigurations.Attach(
            configuration);

        return configuration;
    }
}
