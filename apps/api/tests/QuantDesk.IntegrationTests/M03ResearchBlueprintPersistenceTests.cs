
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchBlueprintPersistenceTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static async Task WithDatabaseAsync(
        Func<QuantDeskDbContext, Guid, Task> test)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        try
        {
            var ownerId = Guid.NewGuid();

            var tag = ownerId.ToString("N");

            var user = new Utilisateur
            {
                Id = ownerId,
                KeycloakSubject = $"m03-blueprint-{tag}",
                Username = $"m03_blueprint_{tag}",
                Email = $"m03_blueprint_{tag}@example.invalid",
                CreatedAtUtc = Now
            };

            user.UpdateDisplayName(
                "M03 Blueprint Test");

            context.Utilisateurs.Add(user);

            await context.SaveChangesAsync();

            await test(context, ownerId);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    [Theory]
    [InlineData("blank", ResearchProjectTemplate.Blank)]
    [InlineData("exploratory", ResearchProjectTemplate.Exploratory)]
    [InlineData("modular", ResearchProjectTemplate.Modular)]
    [InlineData("experiment", ResearchProjectTemplate.Experiment)]
    [InlineData("pipeline", ResearchProjectTemplate.Pipeline)]
    public Task VersionedBlueprintRoundTripsThroughPostgreSql(
        string identifier,
        ResearchProjectTemplate expectedTemplate)
    {
        return WithDatabaseAsync(async (context, ownerId) =>
        {
            var selection =
                ResearchBlueprintSelection.Create(
                    identifier,
                    "1.0");

            var project = ResearchProject.Create(
                ownerId,
                "Versioned Blueprint",
                selection,
                Now);

            context.ResearchProjects.Add(project);

            await context.SaveChangesAsync();

            context.ChangeTracker.Clear();

            var persisted =
                await context.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == project.Id);

            Assert.Equal(
                expectedTemplate,
                persisted.Template);

            Assert.Equal(
                "1.0",
                persisted.BlueprintVersion);

            // Verify both existing metadata read paths.

            var service =
                new ResearchProjectService(
                    context,
                    TimeProvider.System);

            var snapshot =
                await service.GetOwnedAsync(
                    ownerId,
                    project.Id);

            Assert.NotNull(snapshot);

            Assert.Equal(
                "1.0",
                snapshot!.BlueprintVersion);

            var page = await service.ListOwnedAsync(
                ownerId);

            var item = Assert.Single(page.Items);

            Assert.Equal(project.Id, item.Id);

            Assert.Equal(
                expectedTemplate,
                item.Template);

            Assert.Equal(
                "1.0",
                item.BlueprintVersion);
        });
    }

    [Theory]
    [InlineData(ResearchProjectTemplate.Blank)]
    [InlineData(ResearchProjectTemplate.Momentum)]
    [InlineData(ResearchProjectTemplate.Options)]
    public Task LegacyProjectsRetainNullProvenance(
        ResearchProjectTemplate template)
    {
        return WithDatabaseAsync(async (context, ownerId) =>
        {
            var project = ResearchProject.Create(
                ownerId,
                "Legacy Blueprint",
                template,
                Now);

            context.ResearchProjects.Add(project);

            await context.SaveChangesAsync();

            context.ChangeTracker.Clear();

            var persisted =
                await context.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == project.Id);

            Assert.Equal(
                template,
                persisted.Template);

            Assert.Null(
                persisted.BlueprintVersion);
        });
    }

    [Theory]
    [InlineData("Blank", "2.0")]
    [InlineData("Momentum", "1.0")]
    [InlineData("Options", "1.0")]
    [InlineData("Exploratory", null)]
    [InlineData("Modular", "2.0")]
    [InlineData("Experiment", "")]
    [InlineData("Pipeline", null)]
    public Task DatabaseRejectsInvalidBlueprintProvenance(
        string template,
        string? blueprintVersion)
    {
        return WithDatabaseAsync(async (context, ownerId) =>
        {
            var project = ResearchProject.Create(
                ownerId,
                "Constraint Test",
                ResearchProjectTemplate.Blank,
                Now);

            context.ResearchProjects.Add(project);

            await context.SaveChangesAsync();

            // Raw SQL deliberately bypasses
            // all domain selection validation.

            var exception =
                await Assert.ThrowsAsync<PostgresException>(
                    () => context.Database
                        .ExecuteSqlInterpolatedAsync(
                            $"""
                            UPDATE research_projects
                            SET template = {template},
                                blueprint_version = {blueprintVersion}
                            WHERE id = {project.Id}
                              AND owner_user_id = {ownerId}
                            """));

            Assert.Equal(
                "23514",
                exception.SqlState);

            Assert.Equal(
                "ck_research_projects_blueprint_version",
                exception.ConstraintName);
        });
    }
}
