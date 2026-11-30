using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchDbContextRegistrationTests
{
    private static readonly Type[] ResearchEntityTypes =
    {
        typeof(ResearchProject),
        typeof(SourceArchive),
        typeof(WorkspaceRevision),
        typeof(RunConfiguration),
        typeof(DatasetAttachment)
    };

    private static QuantDeskDbContext CreateContext()
    {
        // Model inspection only.
        // No database connection is opened.

        var options =
            new DbContextOptionsBuilder<QuantDeskDbContext>()
                .UseNpgsql(
                    "Host=localhost;" +
                    "Database=quantdesk_mapping_test;" +
                    "Username=unused;" +
                    "Password=unused")
                .Options;

        return new QuantDeskDbContext(options);
    }

    private static IModel GetModel(
        QuantDeskDbContext context)
    {
        return context
            .GetService<IDesignTimeModel>()
            .Model;
    }

    private static IEntityType GetEntity(
        QuantDeskDbContext context,
        Type entityType)
    {
        return GetModel(context)
                   .FindEntityType(entityType)
               ?? throw new InvalidOperationException(
                   $"Entity {entityType.Name} is not registered.");
    }

    [Theory]
    [InlineData(
        typeof(ResearchProject),
        "research_projects")]
    [InlineData(
        typeof(SourceArchive),
        "source_archives")]
    [InlineData(
        typeof(WorkspaceRevision),
        "workspace_revisions")]
    [InlineData(
        typeof(RunConfiguration),
        "run_configurations")]
    [InlineData(
        typeof(DatasetAttachment),
        "dataset_attachments")]
    public void ResearchEntitiesAreRegistered(
        Type entityType,
        string tableName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            entityType);

        Assert.Equal(
            tableName,
            entity.GetTableName());
    }

    [Fact]
    public void ResearchDbSetsAreAccessible()
    {
        using var context = CreateContext();

        Assert.NotNull(context.ResearchProjects);

        Assert.NotNull(context.SourceArchives);

        Assert.NotNull(context.WorkspaceRevisions);

        Assert.NotNull(context.RunConfigurations);

        Assert.NotNull(context.DatasetAttachments);
    }

    [Theory]
    [InlineData(typeof(Utilisateur))]
    [InlineData(typeof(ProfilJoueur))]
    [InlineData(typeof(CompteTrading))]
    [InlineData(typeof(Portefeuille))]
    [InlineData(typeof(CashJournalEntry))]
    [InlineData(typeof(PositionAction))]
    [InlineData(typeof(EquityTradeSettlement))]
    [InlineData(typeof(EquityOrderReservation))]
    public void ExistingEntitiesRemainRegistered(
        Type entityType)
    {
        using var context = CreateContext();

        Assert.NotNull(
            GetModel(context)
                .FindEntityType(entityType));
    }

    [Fact]
    public void ResearchOwnerUsesExistingIdentityEntity()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(ResearchProject));

        var ownerForeignKey = Assert.Single(
            entity.GetForeignKeys().Where(
                foreignKey =>
                    foreignKey.PrincipalEntityType.ClrType ==
                    typeof(Utilisateur)));

        Assert.Equal(
            "OwnerUserId",
            Assert.Single(
                ownerForeignKey.Properties).Name);

        Assert.Equal(
            "utilisateurs",
            ownerForeignKey.PrincipalEntityType
                .GetTableName());

        Assert.Equal(
            DeleteBehavior.Restrict,
            ownerForeignKey.DeleteBehavior);
    }

    [Fact]
    public void CurrentRevisionRelationshipIsPreserved()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(ResearchProject));

        var foreignKey = Assert.Single(
            entity.GetForeignKeys().Where(
                foreignKey =>
                    foreignKey.PrincipalEntityType.ClrType ==
                    typeof(WorkspaceRevision)));

        Assert.Equal(
            new[]
            {
                "Id",
                "CurrentRevisionId",
                "CurrentRevisionNumber"
            },
            foreignKey.Properties
                .Select(property => property.Name)
                .ToArray());

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "Id",
                "RevisionNumber"
            },
            foreignKey.PrincipalKey.Properties
                .Select(property => property.Name)
                .ToArray());

        Assert.False(foreignKey.IsRequired);
    }

    [Fact]
    public void ArchiveRelationshipRemainsProjectScoped()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(WorkspaceRevision));

        var foreignKey = Assert.Single(
            entity.GetForeignKeys().Where(
                foreignKey =>
                    foreignKey.PrincipalEntityType.ClrType ==
                    typeof(SourceArchive)));

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "SourceArchiveId"
            },
            foreignKey.Properties
                .Select(property => property.Name)
                .ToArray());

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "Id"
            },
            foreignKey.PrincipalKey.Properties
                .Select(property => property.Name)
                .ToArray());
    }

    [Fact]
    public void ArchiveContentRemainsFieldOnlyBytea()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(SourceArchive));

        var property =
            entity.FindProperty("_content");

        Assert.NotNull(property);

        Assert.Equal(
            typeof(byte[]),
            property!.ClrType);

        Assert.Equal(
            "bytea",
            property.GetColumnType());

        Assert.Equal(
            "_content",
            property.GetFieldName());

        Assert.Null(property.PropertyInfo);

        Assert.False(property.IsShadowProperty());
    }

    [Theory]
    [InlineData(typeof(ResearchProject))]
    [InlineData(typeof(RunConfiguration))]
    public void ResearchVersionsAreConcurrencyTokens(
        Type entityType)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            entityType);

        var version =
            entity.FindProperty("Version");

        Assert.NotNull(version);

        Assert.True(
            version!.IsConcurrencyToken);
    }

    [Fact]
    public void ConfigurationParametersRemainText()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        var parameters = entity.FindProperty(
            nameof(RunConfiguration.ParametersJson));

        Assert.NotNull(parameters);

        Assert.Equal(
            "text",
            parameters!.GetColumnType());
    }

    [Fact]
    public void ExistingTradingAccountConcurrencyIsPreserved()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(CompteTrading));

        var version = entity.FindProperty(
            nameof(CompteTrading.Version));

        Assert.NotNull(version);

        Assert.True(
            version!.IsConcurrencyToken);
    }

    [Fact]
    public void ExistingUserConcurrencyIsPreserved()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(Utilisateur));

        var authVersion = entity.FindProperty(
            nameof(Utilisateur.AuthVersion));

        Assert.NotNull(authVersion);

        Assert.True(
            authVersion!.IsConcurrencyToken);
    }

    [Fact]
    public void ResearchForeignKeysRestrictDeletion()
    {
        using var context = CreateContext();

        var foreignKeys = ResearchEntityTypes
            .Select(type => GetEntity(context, type))
            .SelectMany(entity => entity.GetForeignKeys())
            .ToArray();

        Assert.Equal(
            7,
            foreignKeys.Length);

        Assert.All(
            foreignKeys,
            foreignKey => Assert.Equal(
                DeleteBehavior.Restrict,
                foreignKey.DeleteBehavior));
    }

    [Fact]
    public void ResearchMappingsHaveNoUnintendedShadowProperties()
    {
        using var context = CreateContext();

        foreach (var type in ResearchEntityTypes)
        {
            var entity = GetEntity(
                context,
                type);

            Assert.DoesNotContain(
                entity.GetProperties(),
                property =>
                    property.IsShadowProperty());
        }
    }

    [Theory]
    [InlineData(
        typeof(ResearchProject),
        "ux_research_projects_owner_active_name")]
    [InlineData(
        typeof(WorkspaceRevision),
        "ux_workspace_revisions_project_number")]
    [InlineData(
        typeof(RunConfiguration),
        "ux_run_configurations_project_name")]
    [InlineData(
        typeof(DatasetAttachment),
        "ux_dataset_attachments_project_alias")]
    public void ResearchUniqueIndexesArePreserved(
        Type entityType,
        string indexName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            entityType);

        var index = Assert.Single(
            entity.GetIndexes().Where(
                index =>
                    index.GetDatabaseName() ==
                    indexName));

        Assert.True(index.IsUnique);
    }

    [Fact]
    public void CompleteApplicationSchemaCanBeGenerated()
    {
        using var context = CreateContext();

        var script =
            context.Database.GenerateCreateScript();

        // Existing identity and portfolio infrastructure.

        Assert.Contains(
            "CREATE TABLE utilisateurs",
            script);

        Assert.Contains(
            "CREATE TABLE profils_joueurs",
            script);

        Assert.Contains(
            "CREATE TABLE comptes_trading",
            script);

        Assert.Contains(
            "CREATE TABLE portefeuilles",
            script);

        // New Research Studio infrastructure.

        Assert.Contains(
            "CREATE TABLE research_projects",
            script);

        Assert.Contains(
            "CREATE TABLE source_archives",
            script);

        Assert.Contains(
            "CREATE TABLE workspace_revisions",
            script);

        Assert.Contains(
            "CREATE TABLE run_configurations",
            script);

        Assert.Contains(
            "CREATE TABLE dataset_attachments",
            script);

        Assert.Contains(
            "content bytea NOT NULL",
            script);

        Assert.Contains(
            "parameters_json text NOT NULL",
            script);

        Assert.Contains(
            "FOREIGN KEY (project_id, source_archive_id)",
            script);

        Assert.Contains(
            "FOREIGN KEY (id, current_revision_id, current_revision_number)",
            script);
    }
}