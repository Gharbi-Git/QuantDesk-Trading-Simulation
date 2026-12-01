
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchProjectServiceTests
{
    private static readonly DateTimeOffset InitialTime =
        new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = InitialTime;

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }

        public void AdvanceMinutes(int minutes)
        {
            _now = _now.AddMinutes(minutes);
        }
    }

    private sealed record TestEnvironment(
        QuantDeskDbContext Context,
        ResearchProjectService Service,
        TestClock Clock,
        Guid FirstOwner,
        Guid SecondOwner);

    private static Utilisateur CreateUser()
    {
        var tag = Guid.NewGuid().ToString("N");

        var user = new Utilisateur
        {
            Id = Guid.NewGuid(),
            KeycloakSubject = $"m03-test-{tag}",
            Username = $"m03_test_{tag}",
            Email = $"m03_{tag}@example.invalid",
            CreatedAtUtc = InitialTime.UtcDateTime
        };

        user.UpdateDisplayName("M03 Service Test");

        return user;
    }

    private static async Task WithDatabaseAsync(
        Func<TestEnvironment, Task> test)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var firstUser = CreateUser();

        var secondUser = CreateUser();

        context.Utilisateurs.AddRange(
            firstUser,
            secondUser);

        await context.SaveChangesAsync();

        var clock = new TestClock();

        var service = new ResearchProjectService(
            context,
            clock);

        var environment = new TestEnvironment(
            context,
            service,
            clock,
            firstUser.Id,
            secondUser.Id);

        await test(environment);

        await transaction.RollbackAsync();
    }

    private static async Task<ResearchProjectSnapshot>
        CreateProjectAsync(
            TestEnvironment environment,
            Guid owner,
            string name,
            ResearchProjectTemplate template =
                ResearchProjectTemplate.Blank)
    {
        var result =
            await environment.Service.CreateOwnedAsync(
                owner,
                new CreateResearchProjectRequest(
                    name,
                    template));

        Assert.Equal(
            ResearchProjectCommandStatus.Success,
            result.Status);

        Assert.NotNull(result.Project);

        return result.Project!;
    }

    [Fact]
    public async Task CreatePersistsProjectForTrustedOwner()
    {
        await WithDatabaseAsync(async environment =>
        {
            var snapshot = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Options Research",
                ResearchProjectTemplate.Options);

            Assert.NotEqual(Guid.Empty, snapshot.Id);

            Assert.Equal(
                "Options Research",
                snapshot.Name);

            Assert.Equal(
                ResearchProjectTemplate.Options,
                snapshot.Template);

            Assert.Null(snapshot.CurrentRevisionId);

            Assert.Equal(
                0L,
                snapshot.CurrentRevisionNumber);

            Assert.Equal(0L, snapshot.Version);

            Assert.Equal(
                InitialTime.UtcDateTime,
                snapshot.CreatedAtUtc);

            var persisted =
                await environment.Context.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        project => project.Id == snapshot.Id);

            Assert.Equal(
                environment.FirstOwner,
                persisted.OwnerUserId);

            Assert.Equal(
                "options research",
                persisted.NormalizedName);

            Assert.False(persisted.IsDeleted);
        });
    }

    [Fact]
    public async Task ListReturnsOnlyOwnedActiveProjectsWithPagination()
    {
        await WithDatabaseAsync(async environment =>
        {
            var first = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "First");

            environment.Clock.AdvanceMinutes(1);

            var second = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Second");

            environment.Clock.AdvanceMinutes(1);

            var third = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Third");

            environment.Clock.AdvanceMinutes(1);

            var deleted = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Deleted");

            var deletion =
                await environment.Service.DeleteOwnedAsync(
                    environment.FirstOwner,
                    deleted.Id,
                    new DeleteResearchProjectRequest(
                        deleted.Version));

            Assert.True(deletion.IsSuccess);

            await CreateProjectAsync(
                environment,
                environment.SecondOwner,
                "Private Foreign Project");

            var firstPage =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner,
                    offset: 0,
                    limit: 2);

            Assert.Equal(2, firstPage.Items.Count);

            Assert.Equal(0, firstPage.Offset);

            Assert.Equal(2, firstPage.Limit);

            Assert.True(firstPage.HasMore);

            Assert.Equal(
                third.Id,
                firstPage.Items[0].Id);

            Assert.Equal(
                second.Id,
                firstPage.Items[1].Id);

            var secondPage =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner,
                    offset: 2,
                    limit: 2);

            var remaining = Assert.Single(
                secondPage.Items);

            Assert.Equal(first.Id, remaining.Id);

            Assert.False(secondPage.HasMore);

            var emptyPage =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner,
                    offset: 4,
                    limit: 2);

            Assert.Empty(emptyPage.Items);

            Assert.False(emptyPage.HasMore);
        });
    }

    [Fact]
    public async Task GetCannotExposeAnotherOwnersProject()
    {
        await WithDatabaseAsync(async environment =>
        {
            var project = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Private Research");

            var owned =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    project.Id);

            Assert.NotNull(owned);

            Assert.Equal(project.Id, owned!.Id);

            var foreign =
                await environment.Service.GetOwnedAsync(
                    environment.SecondOwner,
                    project.Id);

            var missing =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    Guid.NewGuid());

            Assert.Null(foreign);

            Assert.Null(missing);
        });
    }

    [Fact]
    public async Task RenameIncrementsVersionAndUpdatesTimestamp()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Original Research");

            environment.Clock.AdvanceMinutes(5);

            var result =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Renamed Research",
                        original.Version));

            Assert.True(result.IsSuccess);

            Assert.NotNull(result.Project);

            Assert.Equal(
                "Renamed Research",
                result.Project!.Name);

            Assert.Equal(
                1L,
                result.Project.Version);

            Assert.Equal(
                InitialTime.AddMinutes(5).UtcDateTime,
                result.Project.UpdatedAtUtc);

            Assert.Equal(
                original.CreatedAtUtc,
                result.Project.CreatedAtUtc);

            Assert.Equal(
                original.CurrentRevisionId,
                result.Project.CurrentRevisionId);

            var persisted =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    original.Id);

            Assert.Equal(
                result.Project,
                persisted);
        });
    }

    [Fact]
    public async Task IdenticalRenameDoesNotIncrementVersion()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Unchanged Research");

            environment.Clock.AdvanceMinutes(1);

            var result =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        original.Name,
                        original.Version));

            Assert.True(result.IsSuccess);

            Assert.Equal(original, result.Project);
        });
    }

    [Fact]
    public async Task StaleExpectedVersionRejectsRenameAndDelete()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Original");

            environment.Clock.AdvanceMinutes(1);

            var winner =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Winner",
                        original.Version));

            Assert.True(winner.IsSuccess);

            var staleRename =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Stale Writer",
                        original.Version));

            var staleDelete =
                await environment.Service.DeleteOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new DeleteResearchProjectRequest(
                        original.Version));

            Assert.Equal(
                ResearchProjectCommandStatus.VersionConflict,
                staleRename.Status);

            Assert.Equal(
                ResearchProjectCommandStatus.VersionConflict,
                staleDelete.Status);

            Assert.Null(staleRename.Project);

            Assert.Null(staleDelete.Project);

            var persisted =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    original.Id);

            Assert.Equal(winner.Project, persisted);
        });
    }

    [Fact]
    public async Task ForeignOwnerCannotRenameOrDeleteProject()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Protected Research");

            var rename =
                await environment.Service.RenameOwnedAsync(
                    environment.SecondOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Unauthorized Rename",
                        original.Version));

            var deletion =
                await environment.Service.DeleteOwnedAsync(
                    environment.SecondOwner,
                    original.Id,
                    new DeleteResearchProjectRequest(
                        original.Version));

            Assert.Equal(
                ResearchProjectCommandStatus.NotFound,
                rename.Status);

            Assert.Equal(
                ResearchProjectCommandStatus.NotFound,
                deletion.Status);

            Assert.Null(rename.Project);

            Assert.Null(deletion.Project);

            var persisted =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    original.Id);

            Assert.Equal(original, persisted);
        });
    }

    [Fact]
    public async Task DuplicateNameIsScopedToOwner()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Momentum Research");

            var duplicate =
                await environment.Service.CreateOwnedAsync(
                    environment.FirstOwner,
                    new CreateResearchProjectRequest(
                        "MOMENTUM RESEARCH",
                        ResearchProjectTemplate.Momentum));

            Assert.Equal(
                ResearchProjectCommandStatus.NameConflict,
                duplicate.Status);

            Assert.Null(duplicate.Project);

            // The failed tracked insert must not
            // interfere with the following operation.

            var other = await CreateProjectAsync(
                environment,
                environment.SecondOwner,
                "Momentum Research");

            Assert.NotEqual(original.Id, other.Id);

            var firstProjects =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner);

            var secondProjects =
                await environment.Service.ListOwnedAsync(
                    environment.SecondOwner);

            Assert.Single(firstProjects.Items);

            Assert.Single(secondProjects.Items);
        });
    }

    [Fact]
    public async Task DuplicateRenamePreservesOriginalProjectState()
    {
        await WithDatabaseAsync(async environment =>
        {
            await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Existing Name");

            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Original Name");

            environment.Clock.AdvanceMinutes(1);

            var conflict =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "EXISTING NAME",
                        original.Version));

            Assert.Equal(
                ResearchProjectCommandStatus.NameConflict,
                conflict.Status);

            Assert.Null(conflict.Project);

            var persisted =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    original.Id);

            Assert.Equal(original, persisted);

            // Verify that the failed tracked update
            // does not poison subsequent commands.

            var retry =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Available Name",
                        original.Version));

            Assert.True(retry.IsSuccess);

            Assert.Equal(
                "Available Name",
                retry.Project!.Name);

            Assert.Equal(
                original.Version + 1,
                retry.Project.Version);
        });
    }

    [Fact]
    public async Task SoftDeleteHidesProjectAndAllowsNameReuse()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Reusable Research");

            environment.Clock.AdvanceMinutes(3);

            var deletion =
                await environment.Service.DeleteOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new DeleteResearchProjectRequest(
                        original.Version));

            Assert.True(deletion.IsSuccess);

            Assert.NotNull(deletion.Project);

            Assert.Equal(
                1L,
                deletion.Project!.Version);

            Assert.Equal(
                InitialTime.AddMinutes(3).UtcDateTime,
                deletion.Project.DeletedAtUtc);

            var hidden =
                await environment.Service.GetOwnedAsync(
                    environment.FirstOwner,
                    original.Id);

            Assert.Null(hidden);

            var page =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner);

            Assert.Empty(page.Items);

            var persisted =
                await environment.Context.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        project => project.Id == original.Id);

            Assert.True(persisted.IsDeleted);

            var repeatedDeletion =
                await environment.Service.DeleteOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new DeleteResearchProjectRequest(
                        persisted.Version));

            Assert.Equal(
                ResearchProjectCommandStatus.NotFound,
                repeatedDeletion.Status);

            var replacement = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "REUSABLE RESEARCH");

            Assert.NotEqual(
                original.Id,
                replacement.Id);

            var activeProjects =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner);

            var active = Assert.Single(
                activeProjects.Items);

            Assert.Equal(
                replacement.Id,
                active.Id);
        });
    }

    [Fact]
    public async Task InvalidCommandsDoNotPersistChanges()
    {
        await WithDatabaseAsync(async environment =>
        {
            var invalidName =
                await environment.Service.CreateOwnedAsync(
                    environment.FirstOwner,
                    new CreateResearchProjectRequest(
                        "Invalid/Name",
                        ResearchProjectTemplate.Blank));

            var invalidTemplate =
                await environment.Service.CreateOwnedAsync(
                    environment.FirstOwner,
                    new CreateResearchProjectRequest(
                        "Valid Name",
                        (ResearchProjectTemplate)999));

            Assert.Equal(
                ResearchProjectCommandStatus.InvalidInput,
                invalidName.Status);

            Assert.Equal(
                ResearchProjectCommandStatus.InvalidInput,
                invalidTemplate.Status);

            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Valid Research");

            var invalidRename =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        " ",
                        original.Version));

            var invalidDelete =
                await environment.Service.DeleteOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new DeleteResearchProjectRequest(-1));

            Assert.Equal(
                ResearchProjectCommandStatus.InvalidInput,
                invalidRename.Status);

            Assert.Equal(
                ResearchProjectCommandStatus.InvalidInput,
                invalidDelete.Status);

            var projects =
                await environment.Service.ListOwnedAsync(
                    environment.FirstOwner);

            var persisted = Assert.Single(projects.Items);

            Assert.Equal(original, persisted);
        });
    }

    [Fact]
    public async Task InvalidPaginationAndOwnerAreRejected()
    {
        await WithDatabaseAsync(async environment =>
        {
            await Assert.ThrowsAsync<
                ArgumentOutOfRangeException>(
                () => environment.Service.ListOwnedAsync(
                    environment.FirstOwner,
                    offset: -1));

            await Assert.ThrowsAsync<
                ArgumentOutOfRangeException>(
                () => environment.Service.ListOwnedAsync(
                    environment.FirstOwner,
                    limit: 101));

            await Assert.ThrowsAsync<ArgumentException>(
                () => environment.Service.ListOwnedAsync(
                    Guid.Empty));

            await Assert.ThrowsAsync<ArgumentException>(
                () => environment.Service.GetOwnedAsync(
                    Guid.Empty,
                    Guid.NewGuid()));
        });
    }

    [Fact]
    public async Task BackwardClockAdjustmentPreservesValidTimeline()
    {
        await WithDatabaseAsync(async environment =>
        {
            var original = await CreateProjectAsync(
                environment,
                environment.FirstOwner,
                "Clock Research");

            environment.Clock.AdvanceMinutes(10);

            var first =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "First Rename",
                        original.Version));

            Assert.True(first.IsSuccess);

            environment.Clock.AdvanceMinutes(-20);

            var second =
                await environment.Service.RenameOwnedAsync(
                    environment.FirstOwner,
                    original.Id,
                    new RenameResearchProjectRequest(
                        "Second Rename",
                        first.Project!.Version));

            Assert.True(second.IsSuccess);

            Assert.Equal(
                first.Project.UpdatedAtUtc,
                second.Project!.UpdatedAtUtc);

            Assert.Equal(
                2L,
                second.Project.Version);
        });
    }
}
