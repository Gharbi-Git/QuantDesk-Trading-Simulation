using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class WorkspacePersistenceMappingTests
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

            modelBuilder.ApplyConfiguration(
                new SourceArchiveConfiguration());

            modelBuilder.ApplyConfiguration(
                new WorkspaceRevisionConfiguration());
        }
    }

    private static MappingTestDbContext CreateContext()
    {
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

    private static IEntityType GetEntity<TEntity>(
        MappingTestDbContext context)
        where TEntity : class
    {
        return context
                   .GetService<IDesignTimeModel>()
                   .Model
                   .FindEntityType(typeof(TEntity))
               ?? throw new InvalidOperationException(
                   $"Entity {typeof(TEntity).Name} is not mapped.");
    }

    private static string[] GetPropertyNames(
        IEnumerable<IProperty> properties)
    {
        return properties
            .Select(property => property.Name)
            .ToArray();
    }

    [Fact]
    public void AllThreeEntitiesAreMapped()
    {
        using var context = CreateContext();

        Assert.Equal(
            "research_projects",
            GetEntity<ResearchProject>(context)
                .GetTableName());

        Assert.Equal(
            "source_archives",
            GetEntity<SourceArchive>(context)
                .GetTableName());

        Assert.Equal(
            "workspace_revisions",
            GetEntity<WorkspaceRevision>(context)
                .GetTableName());
    }

    [Theory]
    [InlineData(typeof(SourceArchive))]
    [InlineData(typeof(WorkspaceRevision))]
    public void IdentifiersAreAssignedByDomain(
        Type entityType)
    {
        using var context = CreateContext();

        var entity = context
            .GetService<IDesignTimeModel>()
            .Model
            .FindEntityType(entityType);

        Assert.NotNull(entity);

        var key = entity!.FindPrimaryKey();

        Assert.NotNull(key);

        var property = Assert.Single(key!.Properties);

        Assert.Equal("Id", property.Name);

        Assert.Equal(
            ValueGenerated.Never,
            property.ValueGenerated);
    }

    [Fact]
    public void ArchiveContentUsesPrivateBackingField()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var property = entity.FindProperty("_content");

        Assert.NotNull(property);

        Assert.Equal(
            typeof(byte[]),
            property!.ClrType);

        Assert.Equal(
            "_content",
            property.GetFieldName());

        Assert.False(
            property.IsShadowProperty());

        Assert.Null(
            property.PropertyInfo);

        Assert.Equal(
            PropertyAccessMode.Field,
            property.GetPropertyAccessMode());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void ArchiveContentMapsToPostgreSqlBytea()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var property = entity.FindProperty("_content");

        Assert.NotNull(property);

        var table = StoreObjectIdentifier.Table(
            "source_archives",
            entity.GetSchema());

        Assert.Equal(
            "content",
            property!.GetColumnName(table));

        Assert.Equal(
            "bytea",
            property.GetColumnType());
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("ProjectId", "project_id")]
    [InlineData("FormatVersion", "format_version")]
    [InlineData("Digest", "digest")]
    [InlineData("CompressedSizeBytes", "compressed_size_bytes")]
    [InlineData("UncompressedSizeBytes", "uncompressed_size_bytes")]
    [InlineData("EntryCount", "entry_count")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    public void ArchiveColumnsAreMappedCorrectly(
        string propertyName,
        string columnName)
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var property = entity.FindProperty(propertyName);

        Assert.NotNull(property);

        var table = StoreObjectIdentifier.Table(
            "source_archives",
            entity.GetSchema());

        Assert.Equal(
            columnName,
            property!.GetColumnName(table));
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("ProjectId", "project_id")]
    [InlineData("RevisionNumber", "revision_number")]
    [InlineData("SourceArchiveId", "source_archive_id")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    public void RevisionColumnsAreMappedCorrectly(
        string propertyName,
        string columnName)
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        var property = entity.FindProperty(propertyName);

        Assert.NotNull(property);

        var table = StoreObjectIdentifier.Table(
            "workspace_revisions",
            entity.GetSchema());

        Assert.Equal(
            columnName,
            property!.GetColumnName(table));
    }

    [Fact]
    public void ArchiveDigestHasExpectedStorageRules()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var property = entity.FindProperty(
            nameof(SourceArchive.Digest));

        Assert.NotNull(property);

        Assert.Equal(
            71,
            property!.GetMaxLength());

        Assert.Equal(
            "C",
            property.GetCollation());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void ArchiveBelongsToResearchProject()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys());

        Assert.Equal(
            typeof(ResearchProject),
            foreignKey.PrincipalEntityType.ClrType);

        Assert.Equal(
            new[] { "ProjectId" },
            GetPropertyNames(foreignKey.Properties));

        Assert.True(foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void ArchiveHasCompositePrincipalKey()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        Assert.Contains(
            entity.GetKeys(),
            key =>
                !key.IsPrimaryKey() &&
                GetPropertyNames(key.Properties)
                    .SequenceEqual(
                        new[] { "ProjectId", "Id" }));
    }

    [Fact]
    public void ArchiveDigestIndexIsProjectScoped()
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ix_source_archives_project_digest");

        Assert.Equal(
            new[] { "ProjectId", "Digest" },
            GetPropertyNames(index.Properties));

        Assert.False(index.IsUnique);
    }

    [Fact]
    public void RevisionBelongsToResearchProject()
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys(),
            key =>
                key.PrincipalEntityType.ClrType ==
                typeof(ResearchProject));

        Assert.Equal(
            new[] { "ProjectId" },
            GetPropertyNames(foreignKey.Properties));

        Assert.True(foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void RevisionArchiveReferenceIsProjectScoped()
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys(),
            key =>
                key.PrincipalEntityType.ClrType ==
                typeof(SourceArchive));

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "SourceArchiveId"
            },
            GetPropertyNames(foreignKey.Properties));

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "Id"
            },
            GetPropertyNames(
                foreignKey.PrincipalKey.Properties));

        Assert.True(foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void RevisionNumbersAreUniqueWithinProject()
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ux_workspace_revisions_project_number");

        Assert.True(index.IsUnique);

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "RevisionNumber"
            },
            GetPropertyNames(index.Properties));
    }

    [Fact]
    public void CurrentRevisionUsesCompositeForeignKey()
    {
        using var context = CreateContext();

        var entity = GetEntity<ResearchProject>(context);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys(),
            key =>
                key.PrincipalEntityType.ClrType ==
                typeof(WorkspaceRevision));

        Assert.Equal(
            new[]
            {
                "Id",
                "CurrentRevisionId",
                "CurrentRevisionNumber"
            },
            GetPropertyNames(foreignKey.Properties));

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "Id",
                "RevisionNumber"
            },
            GetPropertyNames(
                foreignKey.PrincipalKey.Properties));

        Assert.False(foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void RevisionPointerRetainsCorrectNullability()
    {
        using var context = CreateContext();

        var entity = GetEntity<ResearchProject>(context);

        var projectId =
            entity.FindProperty("Id");

        var revisionId =
            entity.FindProperty("CurrentRevisionId");

        var revisionNumber =
            entity.FindProperty("CurrentRevisionNumber");

        Assert.NotNull(projectId);
        Assert.NotNull(revisionId);
        Assert.NotNull(revisionNumber);

        Assert.False(projectId!.IsNullable);

        Assert.True(revisionId!.IsNullable);

        Assert.False(revisionNumber!.IsNullable);
    }

    [Fact]
    public void RevisionHasCompositePrincipalKey()
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        Assert.Contains(
            entity.GetKeys(),
            key =>
                !key.IsPrimaryKey() &&
                GetPropertyNames(key.Properties)
                    .SequenceEqual(
                        new[]
                        {
                            "ProjectId",
                            "Id",
                            "RevisionNumber"
                        }));
    }

    [Theory]
    [InlineData("ck_source_archives_id")]
    [InlineData("ck_source_archives_project")]
    [InlineData("ck_source_archives_format_version")]
    [InlineData("ck_source_archives_digest")]
    [InlineData("ck_source_archives_compressed_size")]
    [InlineData("ck_source_archives_expanded_size")]
    [InlineData("ck_source_archives_entry_count")]
    [InlineData("ck_source_archives_compression_ratio")]
    [InlineData("ck_source_archives_content_length")]
    public void ArchiveCheckConstraintsExist(
        string constraintName)
    {
        using var context = CreateContext();

        var entity = GetEntity<SourceArchive>(context);

        Assert.Contains(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name == constraintName);
    }

    [Theory]
    [InlineData("ck_workspace_revisions_id")]
    [InlineData("ck_workspace_revisions_project")]
    [InlineData("ck_workspace_revisions_archive")]
    [InlineData("ck_workspace_revisions_number")]
    public void RevisionCheckConstraintsExist(
        string constraintName)
    {
        using var context = CreateContext();

        var entity = GetEntity<WorkspaceRevision>(context);

        Assert.Contains(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name == constraintName);
    }

    [Fact]
    public void WorkspaceRelationshipsDoNotCascadeDelete()
    {
        using var context = CreateContext();

        var entities = new[]
        {
            GetEntity<ResearchProject>(context),
            GetEntity<SourceArchive>(context),
            GetEntity<WorkspaceRevision>(context)
        };

        var foreignKeys = entities
            .SelectMany(entity => entity.GetForeignKeys())
            .ToArray();

        Assert.Equal(5, foreignKeys.Length);

        Assert.All(
            foreignKeys,
            foreignKey => Assert.Equal(
                DeleteBehavior.Restrict,
                foreignKey.DeleteBehavior));
    }

    [Fact]
    public void WorkspaceMappingsDoNotIntroduceShadowProperties()
    {
        using var context = CreateContext();

        var entities = new[]
        {
            GetEntity<ResearchProject>(context),
            GetEntity<SourceArchive>(context),
            GetEntity<WorkspaceRevision>(context)
        };

        Assert.All(
            entities,
            entity => Assert.DoesNotContain(
                entity.GetProperties(),
                property => property.IsShadowProperty()));
    }

    [Theory]
    [InlineData(typeof(SourceArchive))]
    [InlineData(typeof(WorkspaceRevision))]
    public void CreationTimestampsUsePostgreSqlUtcType(
        Type entityType)
    {
        using var context = CreateContext();

        var entity = context
            .GetService<IDesignTimeModel>()
            .Model
            .FindEntityType(entityType);

        Assert.NotNull(entity);

        var property =
            entity!.FindProperty("CreatedAtUtc");

        Assert.NotNull(property);

        Assert.Equal(
            "timestamp with time zone",
            property!.GetColumnType());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void CombinedPostgreSqlCreateScriptCanBeGenerated()
    {
        using var context = CreateContext();

        var script = context.Database.GenerateCreateScript();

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
            "content bytea NOT NULL",
            script);

        Assert.Contains(
            "FOREIGN KEY (project_id, source_archive_id)",
            script);

        Assert.Contains(
            "FOREIGN KEY (id, current_revision_id, current_revision_number)",
            script);

        Assert.Contains(
            "ux_workspace_revisions_project_number",
            script);

        Assert.Contains(
            "ck_source_archives_content_length",
            script);
    }
}