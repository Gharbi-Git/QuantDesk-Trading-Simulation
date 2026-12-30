
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchRunConfigurationAcceptanceTests
{
    private const string ModelsFolderId =
        "acceptance-models-folder";

    private const string ExperimentFileId =
        "acceptance-experiment-file";

    private const string RenamedSource =
        "# Volatility research — Σ\r\n"
        + "confidence = 0.99\r\n";

    private const string ExperimentSource =
        "# Portfolio experiment\r\n"
        + "simulations = 10000\r\n";

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
        where T : class
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        var result =
            await response.Content.ReadFromJsonAsync<T>();

        Assert.NotNull(result);

        return result!;
    }

    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/workspace";
    }

    private static string ConfigurationPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/run-configurations";
    }

    private static string HistoryPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/revisions";
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string csrf,
            string blueprint)
    {
        var body =
            JsonSerializer.Serialize(
                new
                {
                    name = $"Acceptance {blueprint}",
                    template = blueprint,
                    blueprintVersion = "1.0"
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                "/api/research/projects",
                body,
                csrf);

        return await ReadAsync<ResearchProjectResponse>(
            response,
            HttpStatusCode.Created);
    }

    private static async Task<ResearchWorkspaceResponse>
        LoadWorkspaceAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                WorkspacePath(projectId));

        return await ReadAsync<
            ResearchWorkspaceResponse>(
                response);
    }

    private static async Task<
        HistoricalResearchWorkspaceResponse>
        LoadHistoricalWorkspaceAsync(
            HttpClient client,
            Guid projectId,
            Guid revisionId)
    {
        using var response =
            await client.GetAsync(
                $"{HistoryPath(projectId)}/{revisionId:D}");

        return await ReadAsync<
            HistoricalResearchWorkspaceResponse>(
                response);
    }

    private static async Task<ResearchWorkspaceSaveResponse>
        SaveWorkspaceAsync(
            HttpClient client,
            string csrf,
            Guid projectId,
            Guid expectedRevisionId,
            ResearchWorkspaceContentResponse workspace)
    {
        var body =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId,
                    workspace
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                WorkspacePath(projectId),
                body,
                csrf);

        return await ReadAsync<
            ResearchWorkspaceSaveResponse>(
                response);
    }

    private static async Task<ResearchRunConfigurationResponse>
        CreateConfigurationAsync(
            HttpClient client,
            string csrf,
            Guid projectId,
            Guid revisionId,
            string name,
            string entryPointId,
            string mode,
            object parameters)
    {
        var body =
            JsonSerializer.Serialize(
                new
                {
                    name,

                    entryPointFileId =
                        entryPointId,

                    mode,

                    expectedRevisionId =
                        revisionId,

                    environmentProfileId =
                        "python-default",

                    resourceProfileId =
                        "cpu-small",

                    parameters
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                ConfigurationPath(projectId),
                body,
                csrf);

        return await ReadAsync<
            ResearchRunConfigurationResponse>(
                response,
                HttpStatusCode.Created);
    }

    private static async Task<
        ResearchRunConfigurationListResponse>
        LoadConfigurationsAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                ConfigurationPath(projectId));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return await ReadAsync<
            ResearchRunConfigurationListResponse>(
                response);
    }

    private static void AssertSameConfiguration(
        ResearchRunConfigurationResponse expected,
        ResearchRunConfigurationResponse actual)
    {
        Assert.True(
            JsonElement.DeepEquals(
                expected.Parameters,
                actual.Parameters));

        Assert.Equal(
            expected with
            {
                Parameters = actual.Parameters
            },
            actual);
    }

    private static ResearchRunConfigurationViewResponse
        AssertConfigurationView(
            ResearchRunConfigurationListResponse list,
            ResearchRunConfigurationResponse expected,
            Guid revisionId,
            string? expectedPath)
    {
        var item =
            Assert.Single(
                list.Items,
                candidate =>
                    candidate.Configuration.Id ==
                    expected.Id);

        AssertSameConfiguration(
            expected,
            item.Configuration);

        Assert.Equal(
            revisionId,
            item.WorkspaceRevisionId);

        Assert.Equal(
            expectedPath,
            item.EntryPoint.Path);

        Assert.Equal(
            expectedPath is not null,
            item.EntryPoint.IsAvailable);

        Assert.Equal(
            expectedPath is not null
                ? "available"
                : "missing",
            item.EntryPoint.Status);

        return item;
    }

    private static void AssertWorkspaceContents(
        ResearchWorkspaceContentResponse expected,
        ResearchWorkspaceContentResponse actual)
    {
        Assert.Equal(
            expected.Nodes
                .OrderBy(
                    node => node.Id,
                    StringComparer.Ordinal)
                .ToArray(),

            actual.Nodes
                .OrderBy(
                    node => node.Id,
                    StringComparer.Ordinal)
                .ToArray());
    }

    private static ResearchWorkspaceContentResponse
        ExtendWorkspace(
            ResearchWorkspaceContentResponse original,
            string entryPointId)
    {
        // Preserve the original Python node identity
        // while changing its name, path and source.

        var nodes =
            original.Nodes
                .Select(node =>
                    node.Id == entryPointId

                        ? node with
                        {
                            ParentId = ModelsFolderId,
                            Name = "renamed.py",
                            Content = RenamedSource
                        }

                        : node)
                .ToList();

        nodes.Add(
            new ResearchWorkspaceNodeResponse(
                ModelsFolderId,
                null,
                "acceptance-models",
                "folder",
                null));

        nodes.Add(
            new ResearchWorkspaceNodeResponse(
                ExperimentFileId,
                ModelsFolderId,
                "experiment.py",
                "file",
                ExperimentSource));

        return new ResearchWorkspaceContentResponse(
            nodes.ToArray());
    }

    [Theory]
    [InlineData("modular", "main.py")]
    [InlineData("pipeline", "pipeline.py")]
    public async Task ConfigurationsSurviveWorkspaceRevisionAndRestorationLifecycle(
        string blueprint,
        string originalEntryPointName)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        // ------------------------------------------------
        // Revision 1: original research blueprint.
        // ------------------------------------------------

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                blueprint);

        Assert.Equal(
            blueprint,
            project.Template);

        Assert.Equal(
            "1.0",
            project.BlueprintVersion);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        var initial =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.NotNull(initial.Revision);

        var revision1 =
            initial.Revision!;

        var originalEntryPoint =
            Assert.Single(
                initial.Workspace.Nodes,
                node =>
                    node.ParentId is null &&
                    node.Name == originalEntryPointName &&
                    node.Kind == "file");

        var volatility =
            await CreateConfigurationAsync(
                client,
                csrf,
                project.Id,
                revision1.Id,
                "Volatility Research",
                originalEntryPoint.Id,
                "research",
                new
                {
                    confidence = 0.99,
                    seed = 42
                });

        Assert.Equal(
            0L,
            volatility.Version);

        var firstList =
            await LoadConfigurationsAsync(
                client,
                project.Id);

        Assert.Single(firstList.Items);

        Assert.Equal(
            revision1.Id,
            firstList.CurrentRevisionId);

        AssertConfigurationView(
            firstList,
            volatility,
            revision1.Id,
            originalEntryPointName);

        // ------------------------------------------------
        // Revision 2: move the original entry point
        // and add a second Python research file.
        // ------------------------------------------------

        var extendedWorkspace =
            ExtendWorkspace(
                initial.Workspace,
                originalEntryPoint.Id);

        var second =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                revision1.Id,
                extendedWorkspace);

        Assert.True(second.CreatedNewRevision);

        Assert.Equal(
            2L,
            second.Revision.RevisionNumber);

        var revision2 =
            second.Revision;

        var experiment =
            await CreateConfigurationAsync(
                client,
                csrf,
                project.Id,
                revision2.Id,
                "Portfolio Experiment",
                ExperimentFileId,
                "simulation",
                new
                {
                    simulations = 10000,
                    weights = new[] { 0.4, 0.6 },
                    seed = 100
                });

        Assert.Equal(
            0L,
            experiment.Version);

        Assert.NotEqual(
            volatility.Id,
            experiment.Id);

        var extendedList =
            await LoadConfigurationsAsync(
                client,
                project.Id);

        Assert.Equal(
            2,
            extendedList.Items.Count);

        Assert.Equal(
            revision2.Id,
            extendedList.CurrentRevisionId);

        AssertConfigurationView(
            extendedList,
            volatility,
            revision2.Id,
            "acceptance-models/renamed.py");

        AssertConfigurationView(
            extendedList,
            experiment,
            revision2.Id,
            "acceptance-models/experiment.py");

        // ------------------------------------------------
        // Retrieve immutable historical revision 1.
        // ------------------------------------------------

        var historical1 =
            await LoadHistoricalWorkspaceAsync(
                client,
                project.Id,
                revision1.Id);

        Assert.Equal(
            revision1,
            historical1.Revision);

        AssertWorkspaceContents(
            initial.Workspace,
            historical1.Workspace);

        // ------------------------------------------------
        // Revision 3: restore the original blueprint
        // without mutating either configuration.
        // ------------------------------------------------

        var third =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                revision2.Id,
                historical1.Workspace);

        Assert.True(
            third.CreatedNewRevision);

        Assert.Equal(
            3L,
            third.Revision.RevisionNumber);

        Assert.NotEqual(
            revision1.Id,
            third.Revision.Id);

        var restoredOriginal =
            await LoadConfigurationsAsync(
                client,
                project.Id);

        Assert.Equal(
            2,
            restoredOriginal.Items.Count);

        AssertConfigurationView(
            restoredOriginal,
            volatility,
            third.Revision.Id,
            originalEntryPointName);

        // The experiment node did not exist in
        // revision 1, so its reference is now broken.

        AssertConfigurationView(
            restoredOriginal,
            experiment,
            third.Revision.Id,
            expectedPath: null);

        // ------------------------------------------------
        // Retrieve revision 2 and verify its contents.
        // ------------------------------------------------

        var historical2 =
            await LoadHistoricalWorkspaceAsync(
                client,
                project.Id,
                revision2.Id);

        Assert.Equal(
            revision2,
            historical2.Revision);

        AssertWorkspaceContents(
            extendedWorkspace,
            historical2.Workspace);

        Assert.Equal(
            RenamedSource,

            Assert.Single(
                historical2.Workspace.Nodes,
                node =>
                    node.Id ==
                    originalEntryPoint.Id)
                .Content);

        Assert.Equal(
            ExperimentSource,

            Assert.Single(
                historical2.Workspace.Nodes,
                node =>
                    node.Id ==
                    ExperimentFileId)
                .Content);

        // ------------------------------------------------
        // Revision 4: restore revision 2.
        //
        // Restoring the original experiment file ID
        // must automatically repair its availability.
        // ------------------------------------------------

        var fourth =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                third.Revision.Id,
                historical2.Workspace);

        Assert.True(
            fourth.CreatedNewRevision);

        Assert.Equal(
            4L,
            fourth.Revision.RevisionNumber);

        Assert.NotEqual(
            revision2.Id,
            fourth.Revision.Id);

        var recovered =
            await LoadConfigurationsAsync(
                client,
                project.Id);

        Assert.Equal(
            fourth.Revision.Id,
            recovered.CurrentRevisionId);

        Assert.Equal(
            4L,
            recovered.CurrentRevisionNumber);

        Assert.Equal(
            2,
            recovered.Items.Count);

        AssertConfigurationView(
            recovered,
            volatility,
            fourth.Revision.Id,
            "acceptance-models/renamed.py");

        AssertConfigurationView(
            recovered,
            experiment,
            fourth.Revision.Id,
            "acceptance-models/experiment.py");

        // Both configurations retain all original
        // metadata, versions, timestamps and parameters.

        Assert.All(
            recovered.Items,
            item =>
                Assert.Equal(
                    0L,
                    item.Configuration.Version));

        // ------------------------------------------------
        // Repeating the same restoration is a no-op.
        // ------------------------------------------------

        var unchanged =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                fourth.Revision.Id,
                historical2.Workspace);

        Assert.False(
            unchanged.CreatedNewRevision);

        Assert.Equal(
            fourth.Project,
            unchanged.Project);

        Assert.Equal(
            fourth.Revision,
            unchanged.Revision);

        // ------------------------------------------------
        // Verify current source and immutable history.
        // ------------------------------------------------

        var current =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.Equal(
            fourth.Project,
            current.Project);

        Assert.Equal(
            fourth.Revision,
            current.Revision);

        AssertWorkspaceContents(
            extendedWorkspace,
            current.Workspace);

        using var historyResponse =
            await client.GetAsync(
                HistoryPath(project.Id));

        var history =
            await ReadAsync<
                ResearchWorkspaceHistoryResponse>(
                    historyResponse);

        Assert.Equal(
            new[]
            {
                fourth.Revision.Id,
                third.Revision.Id,
                revision2.Id,
                revision1.Id
            },

            history.Items
                .Select(item => item.Id)
                .ToArray());

        Assert.Equal(
            new long[] { 4, 3, 2, 1 },

            history.Items
                .Select(item =>
                    item.RevisionNumber)
                .ToArray());

        Assert.False(history.HasMore);

        Assert.Equal(
            fourth.Revision.Id,
            history.CurrentRevisionId);

        // ------------------------------------------------
        // Verify committed PostgreSQL state independently.
        // ------------------------------------------------

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var persistedProject =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == project.Id);

        Assert.Equal(
            fixture.OwnerId,
            persistedProject.OwnerUserId);

        Assert.Equal(
            project.Version + 3,
            persistedProject.Version);

        Assert.Equal(
            fourth.Revision.Id,
            persistedProject.CurrentRevisionId);

        Assert.Equal(
            4L,
            persistedProject.CurrentRevisionNumber);

        Assert.Equal(
            "1.0",
            persistedProject.BlueprintVersion);

        var configurations =
            await database.RunConfigurations
                .AsNoTracking()
                .Where(configuration =>
                    configuration.ProjectId ==
                    project.Id)
                .ToArrayAsync();

        Assert.Equal(
            2,
            configurations.Length);

        Assert.Equal(
            volatility.EntryPointFileId,

            Assert.Single(
                configurations,
                configuration =>
                    configuration.Id ==
                    volatility.Id)
                .EntryPointFileId);

        Assert.Equal(
            experiment.EntryPointFileId,

            Assert.Single(
                configurations,
                configuration =>
                    configuration.Id ==
                    experiment.Id)
                .EntryPointFileId);

        Assert.All(
            configurations,
            configuration =>
                Assert.Equal(
                    0L,
                    configuration.Version));

        var revisions =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId ==
                    project.Id)
                .OrderBy(revision =>
                    revision.RevisionNumber)
                .ToArrayAsync();

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId ==
                    project.Id)
                .ToArrayAsync();

        Assert.Equal(4, revisions.Length);
        Assert.Equal(4, archives.Length);

        Assert.Equal(
            fourth.Revision.Id,
            revisions[^1].Id);

        var archiveIds =
            archives.Select(archive =>
                archive.Id)
                .ToHashSet();

        var referencedArchiveIds =
            revisions.Select(revision =>
                revision.SourceArchiveId)
                .ToHashSet();

        Assert.Equal(
            4,
            referencedArchiveIds.Count);

        Assert.True(
            archiveIds.SetEquals(
                referencedArchiveIds));

        var archiveReader =
            new ZipSourceArchiveReader();

        foreach (var archive in archives)
        {
            Assert.True(
                archive.VerifyIntegrity());

            Assert.NotNull(
                archiveReader.Read(archive));
        }

        Assert.Equal(
            0,

            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId ==
                    project.Id));

        // Intentionally retain both configurations.
        //
        // The updated shared HTTP fixture must remove
        // them before deleting its research projects.
    }
}
