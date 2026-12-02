using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchConfigurationPersistenceMappingTests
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

            modelBuilder.ApplyConfiguration(
                new RunConfigurationConfiguration());

            modelBuilder.ApplyConfiguration(
                new DatasetAttachmentConfiguration());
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

    private static IEntityType GetEntity(
        MappingTestDbContext context,
        Type entityType)
    {
        return context
                   .GetService<IDesignTimeModel>()
                   .Model
                   .FindEntityType(entityType)
               ?? throw new InvalidOperationException(
                   $"Entity {entityType.Name} is not mapped.");
    }

    private static IProperty GetProperty(
        IEntityType entity,
        string propertyName)
    {
        return entity.FindProperty(propertyName)
            ?? throw new InvalidOperationException(
                $"Property {propertyName} is not mapped.");
    }

    private static string[] GetPropertyNames(
        IEnumerable<IProperty> properties)
    {
        return properties
            .Select(property => property.Name)
            .ToArray();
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
    public void AllResearchEntitiesAreMapped(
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

    [Theory]
    [InlineData(typeof(RunConfiguration))]
    [InlineData(typeof(DatasetAttachment))]
    public void IdentifiersAreAssignedByDomain(
        Type entityType)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            entityType);

        var primaryKey = entity.FindPrimaryKey();

        Assert.NotNull(primaryKey);

        var property = Assert.Single(
            primaryKey!.Properties);

        Assert.Equal(
            "Id",
            property.Name);

        Assert.Equal(
            ValueGenerated.Never,
            property.ValueGenerated);
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("ProjectId", "project_id")]
    [InlineData("Name", "name")]
    [InlineData("NormalizedName", "normalized_name")]
    [InlineData("EntryPointFileId", "entry_point_file_id")]
    [InlineData("Mode", "mode")]
    [InlineData("EnvironmentProfileId", "environment_profile_id")]
    [InlineData("ResourceProfileId", "resource_profile_id")]
    [InlineData("ParametersJson", "parameters_json")]
    [InlineData("Version", "version")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    [InlineData("UpdatedAtUtc", "updated_at_utc")]
    public void ConfigurationColumnsAreMappedCorrectly(
        string propertyName,
        string columnName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        var property = GetProperty(
            entity,
            propertyName);

        var table = StoreObjectIdentifier.Table(
            "run_configurations",
            entity.GetSchema());

        Assert.Equal(
            columnName,
            property.GetColumnName(table));
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("ProjectId", "project_id")]
    [InlineData("DatasetId", "dataset_id")]
    [InlineData("DatasetVersion", "dataset_version")]
    [InlineData("Alias", "alias")]
    [InlineData("Format", "format")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    public void DatasetColumnsAreMappedCorrectly(
        string propertyName,
        string columnName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        var property = GetProperty(
            entity,
            propertyName);

        var table = StoreObjectIdentifier.Table(
            "dataset_attachments",
            entity.GetSchema());

        Assert.Equal(
            columnName,
            property.GetColumnName(table));
    }

    [Theory]
    [InlineData(
        typeof(RunConfiguration),
        "Name",
        80)]
    [InlineData(
        typeof(RunConfiguration),
        "EntryPointFileId",
        128)]
    [InlineData(
        typeof(RunConfiguration),
        "Mode",
        16)]
    [InlineData(
        typeof(RunConfiguration),
        "EnvironmentProfileId",
        128)]
    [InlineData(
        typeof(RunConfiguration),
        "ResourceProfileId",
        128)]
    [InlineData(
        typeof(DatasetAttachment),
        "DatasetId",
        128)]
    [InlineData(
        typeof(DatasetAttachment),
        "DatasetVersion",
        128)]
    [InlineData(
        typeof(DatasetAttachment),
        "Alias",
        64)]
    [InlineData(
        typeof(DatasetAttachment),
        "Format",
        16)]
    public void StringLengthsAreConfigured(
        Type entityType,
        string propertyName,
        int maximumLength)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(context, entityType),
            propertyName);

        Assert.Equal(
            maximumLength,
            property.GetMaxLength());
    }

    [Theory]
    [InlineData("EnvironmentProfileId", true)]
    [InlineData("ResourceProfileId", true)]
    [InlineData("EntryPointFileId", false)]
    [InlineData("ParametersJson", false)]
    [InlineData("NormalizedName", false)]
    public void ConfigurationNullabilityIsCorrect(
        string propertyName,
        bool nullable)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(
                context,
                typeof(RunConfiguration)),
            propertyName);

        Assert.Equal(
            nullable,
            property.IsNullable);
    }

    [Fact]
    public void DatasetPropertiesAreRequired()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        Assert.All(
            entity.GetProperties(),
            property => Assert.False(
                property.IsNullable));
    }

    [Theory]
    [InlineData(
        typeof(RunConfiguration),
        "NormalizedName")]
    [InlineData(
        typeof(RunConfiguration),
        "EntryPointFileId")]
    [InlineData(
        typeof(RunConfiguration),
        "EnvironmentProfileId")]
    [InlineData(
        typeof(RunConfiguration),
        "ResourceProfileId")]
    [InlineData(
        typeof(DatasetAttachment),
        "DatasetId")]
    [InlineData(
        typeof(DatasetAttachment),
        "DatasetVersion")]
    [InlineData(
        typeof(DatasetAttachment),
        "Alias")]
    public void OpaqueIdentifiersUseDeterministicCollation(
        Type entityType,
        string propertyName)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(context, entityType),
            propertyName);

        Assert.Equal(
            "C",
            property.GetCollation());
    }

    [Fact]
    public void ParametersAreStoredAsPostgreSqlText()
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(
                context,
                typeof(RunConfiguration)),
            nameof(RunConfiguration.ParametersJson));

        Assert.Equal(
            typeof(string),
            property.ClrType);

        Assert.Equal(
            "text",
            property.GetColumnType());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void ConfigurationVersionIsConcurrencyToken()
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(
                context,
                typeof(RunConfiguration)),
            nameof(RunConfiguration.Version));

        Assert.Equal(
            typeof(long),
            property.ClrType);

        Assert.True(
            property.IsConcurrencyToken);
    }

    [Fact]
    public void DatasetAttachmentHasNoConcurrencyToken()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        Assert.DoesNotContain(
            entity.GetProperties(),
            property => property.IsConcurrencyToken);
    }

    [Theory]
    [InlineData(ResearchExecutionMode.Script, "Script")]
    [InlineData(ResearchExecutionMode.Research, "Research")]
    [InlineData(ResearchExecutionMode.Model, "Model")]
    [InlineData(ResearchExecutionMode.Backtest, "Backtest")]
    [InlineData(ResearchExecutionMode.Simulation, "Simulation")]
    public void ExecutionModesArePersistedAsStrings(
        ResearchExecutionMode mode,
        string expected)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(
                context,
                typeof(RunConfiguration)),
            nameof(RunConfiguration.Mode));

        var converter =
            property.GetTypeMapping().Converter;

        Assert.NotNull(converter);

        Assert.Equal(
            typeof(string),
            converter!.ProviderClrType);

        Assert.Equal(
            expected,
            converter.ConvertToProvider(mode));
    }

    [Theory]
    [InlineData(DatasetFormat.Csv, "Csv")]
    [InlineData(DatasetFormat.Parquet, "Parquet")]
    public void DatasetFormatsArePersistedAsStrings(
        DatasetFormat format,
        string expected)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(
                context,
                typeof(DatasetAttachment)),
            nameof(DatasetAttachment.Format));

        var converter =
            property.GetTypeMapping().Converter;

        Assert.NotNull(converter);

        Assert.Equal(
            typeof(string),
            converter!.ProviderClrType);

        Assert.Equal(
            expected,
            converter.ConvertToProvider(format));
    }

    [Theory]
    [InlineData(typeof(RunConfiguration))]
    [InlineData(typeof(DatasetAttachment))]
    public void EntitiesBelongToResearchProject(
        Type entityType)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            entityType);

        var foreignKey = Assert.Single(
            entity.GetForeignKeys());

        Assert.Equal(
            typeof(ResearchProject),
            foreignKey.PrincipalEntityType.ClrType);

        Assert.Equal(
            new[] { "ProjectId" },
            GetPropertyNames(
                foreignKey.Properties));

        Assert.True(
            foreignKey.IsRequired);

        Assert.Equal(
            DeleteBehavior.Restrict,
            foreignKey.DeleteBehavior);
    }

    [Fact]
    public void ConfigurationNameIsUniqueWithinProject()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ux_run_configurations_project_name");

        Assert.True(index.IsUnique);

        Assert.Null(index.GetFilter());

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "NormalizedName"
            },
            GetPropertyNames(index.Properties));
    }

    [Fact]
    public void MultipleConfigurationsMayUseSameEntryPoint()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ix_run_configurations_project_entry_point");

        Assert.False(index.IsUnique);

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "EntryPointFileId"
            },
            GetPropertyNames(index.Properties));
    }

    [Fact]
    public void DatasetAliasIsUniqueWithinProject()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ux_dataset_attachments_project_alias");

        Assert.True(index.IsUnique);

        Assert.Null(index.GetFilter());

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "Alias"
            },
            GetPropertyNames(index.Properties));
    }

    [Fact]
    public void DatasetVersionsMayHaveMultipleAliases()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        var index = Assert.Single(
            entity.GetIndexes(),
            index =>
                index.GetDatabaseName() ==
                "ix_dataset_attachments_project_dataset_version");

        Assert.False(index.IsUnique);

        Assert.Equal(
            new[]
            {
                "ProjectId",
                "DatasetId",
                "DatasetVersion"
            },
            GetPropertyNames(index.Properties));
    }

    [Theory]
    [InlineData("ck_run_configurations_id")]
    [InlineData("ck_run_configurations_project")]
    [InlineData("ck_run_configurations_name")]
    [InlineData("ck_run_configurations_normalized_name")]
    [InlineData("ck_run_configurations_entry_point")]
    [InlineData("ck_run_configurations_mode")]
    [InlineData("ck_run_configurations_environment_profile")]
    [InlineData("ck_run_configurations_resource_profile")]
    [InlineData("ck_run_configurations_parameters_size")]
    [InlineData("ck_run_configurations_version")]
    [InlineData("ck_run_configurations_timestamps")]
    public void ConfigurationCheckConstraintsExist(
        string constraintName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        Assert.Contains(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name == constraintName);
    }

    [Theory]
    [InlineData("ck_dataset_attachments_id")]
    [InlineData("ck_dataset_attachments_project")]
    [InlineData("ck_dataset_attachments_dataset_id")]
    [InlineData("ck_dataset_attachments_version")]
    [InlineData("ck_dataset_attachments_alias")]
    [InlineData("ck_dataset_attachments_format")]
    public void DatasetCheckConstraintsExist(
        string constraintName)
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(DatasetAttachment));

        Assert.Contains(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name == constraintName);
    }

    [Fact]
    public void ParameterSizeConstraintMatchesDomainLimit()
    {
        using var context = CreateContext();

        var entity = GetEntity(
            context,
            typeof(RunConfiguration));

        var constraint = Assert.Single(
            entity.GetCheckConstraints(),
            constraint =>
                constraint.Name ==
                "ck_run_configurations_parameters_size");

        Assert.Equal(
            $"octet_length(parameters_json) BETWEEN 2 AND {ExecutionParameterRules.MaxDocumentBytes}",
            constraint.Sql);
    }

    [Theory]
    [InlineData(
        typeof(RunConfiguration),
        "CreatedAtUtc")]
    [InlineData(
        typeof(RunConfiguration),
        "UpdatedAtUtc")]
    [InlineData(
        typeof(DatasetAttachment),
        "CreatedAtUtc")]
    public void TimestampsUsePostgreSqlUtcType(
        Type entityType,
        string propertyName)
    {
        using var context = CreateContext();

        var property = GetProperty(
            GetEntity(context, entityType),
            propertyName);

        Assert.Equal(
            "timestamp with time zone",
            property.GetColumnType());

        Assert.False(property.IsNullable);
    }

    [Fact]
    public void AllResearchRelationshipsRestrictDeletion()
    {
        using var context = CreateContext();

        var entities = new[]
        {
            typeof(ResearchProject),
            typeof(SourceArchive),
            typeof(WorkspaceRevision),
            typeof(RunConfiguration),
            typeof(DatasetAttachment)
        };

        var foreignKeys = entities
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
    public void NoUnintendedShadowPropertiesAreIntroduced()
    {
        using var context = CreateContext();

        var entities = new[]
        {
            typeof(ResearchProject),
            typeof(SourceArchive),
            typeof(WorkspaceRevision),
            typeof(RunConfiguration),
            typeof(DatasetAttachment)
        };

        foreach (var type in entities)
        {
            var entity = GetEntity(
                context,
                type);

            Assert.DoesNotContain(
                entity.GetProperties(),
                property => property.IsShadowProperty());
        }
    }

    [Fact]
    public void CompleteResearchSchemaCanBeGenerated()
    {
        using var context = CreateContext();

        var script =
            context.Database.GenerateCreateScript();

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
            "parameters_json text NOT NULL",
            script);

        Assert.Contains(
            "content bytea NOT NULL",
            script);

        Assert.Contains(
            "ux_run_configurations_project_name",
            script);

        Assert.Contains(
            "ux_dataset_attachments_project_alias",
            script);

        Assert.Contains(
            "FOREIGN KEY (project_id, source_archive_id)",
            script);

        Assert.Contains(
            "FOREIGN KEY (id, current_revision_id, current_revision_number)",
            script);
    }
}