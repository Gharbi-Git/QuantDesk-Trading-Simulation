using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchProjectMappingTests
{
    private sealed class MappingTestDbContext : DbContext
    {
        public MappingTestDbContext(
            DbContextOptions<MappingTestDbContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(
            ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Utilisateur>(entity =>
            {
                entity.ToTable("utilisateurs");

                entity.HasKey(user => user.Id);

                entity.Property(user => user.Id)
                    .HasColumnName("id");
            });

            modelBuilder.ApplyConfiguration(
                new ResearchProjectConfiguration());
        }
    }

    private static MappingTestDbContext CreateContext()
    {
        // The connection string is intentionally unused.
        // These tests inspect the EF model and generated SQL.
        // They do not connect to a database.

        var options =
            new DbContextOptionsBuilder<MappingTestDbContext>()
                .UseNpgsql(
                    "Host=localhost;" +
                    "Database=quantdesk_mapping_test;" +
                    "Username=unused;" +
                    "Password=unused")
                .Options;

        return new MappingTestDbContext(options);
    }

    private static IEntityType GetEntity(
        MappingTestDbContext context)
    {
        var model = context
            .GetService<IDesignTimeModel>()
            .Model;

        return model.FindEntityType(
                   typeof(ResearchProject))
               ?? throw new InvalidOperationException(
                   "ResearchProject is not mapped.");
    }

    [Fact]
    public void ProjectMapsToExpectedTable()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        Assert.Equal(
            "research_projects",
            entity.GetTableName());
    }

    [Fact]
    public void ProjectUsesServerAssignedGuidPrimaryKey()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var key = entity.FindPrimaryKey();

        Assert.NotNull(key);

        var property = Assert.Single(
            key!.Properties);

        Assert.Equal(
            nameof(ResearchProject.Id),
            property.Name);

        Assert.Equal(
            ValueGenerated.Never,
            property.ValueGenerated);
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("OwnerUserId", "owner_user_id")]
    [InlineData("Name", "name")]
    [InlineData("NormalizedName", "normalized_name")]
    [InlineData("Template", "template")]
    [InlineData("CurrentRevisionId", "current_revision_id")]
    [InlineData("CurrentRevisionNumber", "current_revision_number")]
    [InlineData("Version", "version")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    [InlineData("UpdatedAtUtc", "updated_at_utc")]
    [InlineData("DeletedAtUtc", "deleted_at_utc")]
    public void PropertiesUseExpectedColumnNames(
        string propertyName,
        string columnName)
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property =
            entity.FindProperty(propertyName);

        Assert.NotNull(property);

        var table = StoreObjectIdentifier.Table(
            "research_projects",
            entity.GetSchema());

        Assert.Equal(
            columnName,
            property!.GetColumnName(table));
    }

    [Fact]
    public void ProjectNameHasExpectedMaximumLength()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property = entity.FindProperty(
            nameof(ResearchProject.Name));

        Assert.NotNull(property);

        Assert.Equal(
            80,
            property!.GetMaxLength());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void NormalizedNameUsesDeterministicCollation()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property = entity.FindProperty(
            nameof(ResearchProject.NormalizedName));

        Assert.NotNull(property);

        Assert.Equal(
            "text",
            property!.GetColumnType());

        Assert.Equal(
            "C",
            property.GetCollation());
    }

    [Fact]
    public void VersionIsAnOptimisticConcurrencyToken()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property = entity.FindProperty(
            nameof(ResearchProject.Version));

        Assert.NotNull(property);

        Assert.True(
            property!.IsConcurrencyToken);

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void OwnerReferencesExistingUtilisateurEntity()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys()
                .Where(key =>
                    key.PrincipalEntityType.ClrType ==
                    typeof(Utilisateur)));

        var property = Assert.Single(
            foreignKey.Properties);

        Assert.Equal(
            nameof(ResearchProject.OwnerUserId),
            property.Name);

        Assert.True(foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void ActiveNamesAreUniquePerOwner()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var index = Assert.Single(
            entity.GetIndexes()
                .Where(index =>
                    index.GetDatabaseName() ==
                    "ux_research_projects_owner_active_name"));

        Assert.True(index.IsUnique);

        Assert.Equal(
            "deleted_at_utc IS NULL",
            index.GetFilter());

        Assert.Equal(
            new[]
            {
                nameof(ResearchProject.OwnerUserId),
                nameof(ResearchProject.NormalizedName)
            },
            index.Properties
                .Select(property => property.Name)
                .ToArray());
    }

    [Fact]
    public void OwnerActivityIndexIsConfigured()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var index = Assert.Single(
            entity.GetIndexes()
                .Where(index =>
                    index.GetDatabaseName() ==
                    "ix_research_projects_owner_updated"));

        Assert.False(index.IsUnique);

        Assert.Equal(
            new[]
            {
                nameof(ResearchProject.OwnerUserId),
                nameof(ResearchProject.UpdatedAtUtc),
                nameof(ResearchProject.Id)
            },
            index.Properties
                .Select(property => property.Name)
                .ToArray());

        Assert.Equal(
            "deleted_at_utc IS NULL",
            index.GetFilter());
    }

    [Fact]
    public void CalculatedPropertiesAreNotPersisted()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        Assert.Null(
            entity.FindProperty(
                nameof(ResearchProject.IsDeleted)));

        Assert.Null(
            entity.FindProperty(
                nameof(ResearchProject.HasRevision)));
    }

    [Theory]
    [InlineData("CreatedAtUtc", false)]
    [InlineData("UpdatedAtUtc", false)]
    [InlineData("DeletedAtUtc", true)]
    public void TimestampsUsePostgreSqlTimestampWithTimeZone(
        string propertyName,
        bool nullable)
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property =
            entity.FindProperty(propertyName);

        Assert.NotNull(property);

        Assert.Equal(
            "timestamp with time zone",
            property!.GetColumnType());

        Assert.Equal(
            nullable,
            property.IsNullable);
    }

    [Fact]
    public void CurrentRevisionIdentifierIsNullable()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property = entity.FindProperty(
            nameof(ResearchProject.CurrentRevisionId));

        Assert.NotNull(property);

        Assert.True(property!.IsNullable);
    }

    [Fact]
    public void TemplateIsPersistedAsString()
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        var property = entity.FindProperty(
            nameof(ResearchProject.Template));

        Assert.NotNull(property);

        var converter =
            property!.GetTypeMapping().Converter;

        Assert.NotNull(converter);

        Assert.Equal(
            typeof(string),
            converter!.ProviderClrType);
    }

    [Theory]
    [InlineData("ck_research_projects_id")]
    [InlineData("ck_research_projects_owner")]
    [InlineData("ck_research_projects_name")]
    [InlineData("ck_research_projects_normalized_name")]
    [InlineData("ck_research_projects_template")]
    [InlineData("ck_research_projects_version")]
    [InlineData("ck_research_projects_revision_number")]
    [InlineData("ck_research_projects_revision_state")]
    [InlineData("ck_research_projects_version_revision")]
    [InlineData("ck_research_projects_timestamps")]
    [InlineData("ck_research_projects_deleted_at")]
    public void ExpectedCheckConstraintsExist(
        string constraintName)
    {
        using var context = CreateContext();

        var entity = GetEntity(context);

        Assert.Contains(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name == constraintName);
    }

    [Fact]
    public void PostgreSqlCreateScriptCanBeGenerated()
    {
        using var context = CreateContext();

        var script =
            context.Database.GenerateCreateScript();

        Assert.Contains(
            "CREATE TABLE research_projects",
            script);

        Assert.Contains(
            "ux_research_projects_owner_active_name",
            script);

        Assert.Contains(
            "ix_research_projects_owner_updated",
            script);

        Assert.Contains(
            "ck_research_projects_revision_state",
            script);

        Assert.Contains(
            "deleted_at_utc IS NULL",
            script);
    }
}