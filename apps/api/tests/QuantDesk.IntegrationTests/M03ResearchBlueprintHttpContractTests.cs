
using System.Text.Json;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchBlueprintHttpContractTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("blank", ResearchProjectTemplate.Blank)]
    [InlineData("exploratory", ResearchProjectTemplate.Exploratory)]
    [InlineData("modular", ResearchProjectTemplate.Modular)]
    [InlineData("experiment", ResearchProjectTemplate.Experiment)]
    [InlineData("pipeline", ResearchProjectTemplate.Pipeline)]
    public void ActiveBlueprintIdentifiersRoundTrip(
        string identifier,
        ResearchProjectTemplate expected)
    {
        Assert.True(
            ResearchProjectTemplateWire.TryParse(
                identifier,
                out var template));

        Assert.Equal(expected, template);

        Assert.Equal(
            identifier,
            ResearchProjectTemplateWire.ToWire(template));
    }

    [Theory]
    [InlineData("momentum", ResearchProjectTemplate.Momentum)]
    [InlineData("options", ResearchProjectTemplate.Options)]
    public void LegacyTemplatesAreReadableButNotSelectable(
        string identifier,
        ResearchProjectTemplate template)
    {
        Assert.False(
            ResearchProjectTemplateWire.TryParse(
                identifier,
                out _));

        Assert.Equal(
            identifier,
            ResearchProjectTemplateWire.ToWire(template));
    }

    [Fact]
    public void CreationBodyReadsBlueprintVersion()
    {
        const string json =
            """
            {
              "name": "Research",
              "template": "modular",
              "blueprintVersion": "1.0"
            }
            """;

        var body =
            JsonSerializer.Deserialize<
                CreateResearchProjectBody>(
                    json,
                    JsonOptions);

        Assert.NotNull(body);

        Assert.Equal("Research", body!.Name);

        Assert.Equal("modular", body.Template);

        Assert.Equal("1.0", body.BlueprintVersion);
    }

    [Fact]
    public void MissingVersionRemainsNullForApplicationValidation()
    {
        const string json =
            """
            {
              "name": "Research",
              "template": "blank"
            }
            """;

        var body =
            JsonSerializer.Deserialize<
                CreateResearchProjectBody>(
                    json,
                    JsonOptions);

        Assert.NotNull(body);

        Assert.Null(body!.BlueprintVersion);
    }

    [Fact]
    public void CreationBodyRejectsUnknownProperties()
    {
        const string json =
            """
            {
              "name": "Research",
              "template": "blank",
              "blueprintVersion": "1.0",
              "ownerUserId": "untrusted-owner"
            }
            """;

        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<
                CreateResearchProjectBody>(
                    json,
                    JsonOptions));
    }

    [Fact]
    public void ProjectResponsePreservesBlueprintAndRevisionMetadata()
    {
        var selection =
            ResearchBlueprintSelection.Create(
                "modular",
                "1.0");

        var project =
            ResearchProject.Create(
                Guid.NewGuid(),
                "Research",
                selection,
                Now);

        var workspace =
            WorkspaceSnapshot.Create(
                Array.Empty<WorkspaceNode>());

        var archive =
            new ZipSourceArchiveWriter().Create(
                project.Id,
                workspace,
                Now);

        var revision =
            project.CreateNextRevision(
                null,
                archive,
                Now);

        var response =
            ResearchProjectResponse.FromSnapshot(
                ResearchProjectSnapshot.FromProject(project));

        var json =
            JsonSerializer.Serialize(
                response,
                JsonOptions);

        using var document =
            JsonDocument.Parse(json);

        var root = document.RootElement;

        Assert.Equal(
            project.Id,
            root.GetProperty("id").GetGuid());

        Assert.Equal(
            "modular",
            root.GetProperty("template").GetString());

        Assert.Equal(
            "1.0",
            root.GetProperty("blueprintVersion").GetString());

        Assert.Equal(
            revision.Id,
            root.GetProperty("currentRevisionId").GetGuid());

        Assert.Equal(
            1L,
            root.GetProperty("currentRevisionNumber").GetInt64());

        Assert.Equal(
            1L,
            root.GetProperty("version").GetInt64());

        Assert.False(
            root.TryGetProperty("ownerUserId", out _));
    }

    [Theory]
    [InlineData(ResearchProjectTemplate.Blank, "blank")]
    [InlineData(ResearchProjectTemplate.Momentum, "momentum")]
    [InlineData(ResearchProjectTemplate.Options, "options")]
    public void LegacyProjectResponsePreservesUnknownProvenance(
        ResearchProjectTemplate template,
        string identifier)
    {
        var project =
            ResearchProject.Create(
                Guid.NewGuid(),
                "Legacy Research",
                template,
                Now);

        var response =
            ResearchProjectResponse.FromSnapshot(
                ResearchProjectSnapshot.FromProject(project));

        Assert.Equal(identifier, response.Template);

        Assert.Null(response.BlueprintVersion);

        Assert.Null(response.CurrentRevisionId);

        Assert.Equal(0L, response.Version);
    }
}
