
using System.Text;
using System.Text.Json;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchRunConfigurationHttpContractTests
{
    private static readonly Guid ProjectId =
        Guid.Parse("b0905dc2-fb94-4dd3-bfd1-2069bb5c09c8");

    private static readonly Guid ConfigurationId =
        Guid.Parse("82956697-6cc7-4549-a598-68c981ccf285");

    private static readonly Guid RevisionId =
        Guid.Parse("8cb2df89-f64a-4549-af89-990066d33c83");

    private static readonly DateTime Timestamp =
        new(
            2026,
            12,
            1,
            12,
            0,
            0,
            DateTimeKind.Utc);

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private const string ValidCreateJson =
        """
        {"name":"Research","entryPointFileId":"research-main","mode":"research","expectedRevisionId":"8cb2df89-f64a-4549-af89-990066d33c83"}
        """;

    private static string ValidUpdateJson =>
        AddProperties(
            ValidCreateJson,
            """
            "expectedVersion":3
            """);

    private static string AddProperties(
        string json,
        string properties)
    {
        return json[..^1]
            + ","
            + properties
            + "}";
    }

    private static CreateResearchRunConfigurationBody?
        DeserializeCreate(string json)
    {
        return ResearchRunConfigurationRequestMapper
            .DeserializeCreate(
                Encoding.UTF8.GetBytes(json));
    }

    private static UpdateResearchRunConfigurationBody?
        DeserializeUpdate(string json)
    {
        return ResearchRunConfigurationRequestMapper
            .DeserializeUpdate(
                Encoding.UTF8.GetBytes(json));
    }

    private static ResearchRunConfigurationSnapshot
        CreateSnapshot()
    {
        return new ResearchRunConfigurationSnapshot(
            ConfigurationId,
            ProjectId,
            "Volatility Research",
            "research-main",
            ResearchExecutionMode.Research,
            "python-default",
            "cpu-small",
            """
            {"seed":42,"weights":[0.2,0.8],"label":"Σ"}
            """,
            3,
            Timestamp,
            Timestamp);
    }

    // ---------------------------------------------------
    // Stable execution-mode wire values
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        ResearchExecutionMode.Script,
        "script")]
    [InlineData(
        ResearchExecutionMode.Research,
        "research")]
    [InlineData(
        ResearchExecutionMode.Model,
        "model")]
    [InlineData(
        ResearchExecutionMode.Backtest,
        "backtest")]
    [InlineData(
        ResearchExecutionMode.Simulation,
        "simulation")]
    public void ExecutionModesRoundTrip(
        ResearchExecutionMode mode,
        string wireValue)
    {
        Assert.Equal(
            wireValue,
            ResearchRunConfigurationWire.ModeToWire(mode));

        Assert.True(
            ResearchRunConfigurationWire.TryParseMode(
                wireValue,
                out var parsed));

        Assert.Equal(mode, parsed);

        var json =
            ValidCreateJson.Replace(
                "\"research\"",
                JsonSerializer.Serialize(wireValue),
                StringComparison.Ordinal);

        var body =
            DeserializeCreate(json);

        Assert.True(
            ResearchRunConfigurationRequestMapper.TryMap(
                body,
                out var request));

        Assert.NotNull(request);

        Assert.Equal(mode, request!.Mode);
    }

    // ---------------------------------------------------
    // Create request mapping
    // ---------------------------------------------------

    [Fact]
    public void CreateMapsStructuredExecutionParameters()
    {
        var json =
            AddProperties(
                ValidCreateJson,
                """
                "environmentProfileId":"python-default",
                "resourceProfileId":"cpu-small",
                "parameters":{"seed":42,"weights":[0.2,0.8],"enabled":true}
                """);

        var body =
            DeserializeCreate(json);

        Assert.NotNull(body);

        Assert.True(
            ResearchRunConfigurationRequestMapper.TryMap(
                body,
                out var request));

        Assert.NotNull(request);

        Assert.Equal(
            "Research",
            request!.Name);

        Assert.Equal(
            "research-main",
            request.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Research,
            request.Mode);

        Assert.Equal(
            RevisionId,
            request.ExpectedRevisionId);

        Assert.Equal(
            "python-default",
            request.EnvironmentProfileId);

        Assert.Equal(
            "cpu-small",
            request.ResourceProfileId);

        Assert.Equal(
            """
            {"seed":42,"weights":[0.2,0.8],"enabled":true}
            """,
            request.ParametersJson);

        Assert.True(request.IsValid);

        // Omitted parameters and profile identifiers
        // remain null at the application boundary.

        var defaultBody =
            DeserializeCreate(ValidCreateJson);

        Assert.True(
            ResearchRunConfigurationRequestMapper.TryMap(
                defaultBody,
                out var defaultRequest));

        Assert.NotNull(defaultRequest);

        Assert.Null(defaultRequest!.ParametersJson);
        Assert.Null(defaultRequest.EnvironmentProfileId);
        Assert.Null(defaultRequest.ResourceProfileId);

        var nullParametersBody =
            DeserializeCreate(
                AddProperties(
                    ValidCreateJson,
                    """
                    "parameters":null
                    """));

        Assert.True(
            ResearchRunConfigurationRequestMapper.TryMap(
                nullParametersBody,
                out var nullParametersRequest));

        Assert.Null(
            nullParametersRequest!.ParametersJson);
    }

    // ---------------------------------------------------
    // Update parameter preservation and replacement
    // ---------------------------------------------------

    [Theory]
    [InlineData("", null)]
    [InlineData("\"parameters\":null", null)]
    [InlineData("\"parameters\":{}", "{}")]
    [InlineData(
        "\"parameters\":{\"seed\":100}",
        "{\"seed\":100}")]
    public void UpdatePreservesParameterSemantics(
        string parameterProperty,
        string? expectedParametersJson)
    {
        var json =
            parameterProperty.Length == 0
                ? ValidUpdateJson
                : AddProperties(
                    ValidUpdateJson,
                    parameterProperty);

        var body =
            DeserializeUpdate(json);

        Assert.NotNull(body);

        Assert.True(
            ResearchRunConfigurationRequestMapper.TryMap(
                body,
                out var request));

        Assert.NotNull(request);

        Assert.Equal(
            3L,
            request!.ExpectedVersion);

        Assert.Equal(
            RevisionId,
            request.ExpectedRevisionId);

        Assert.Equal(
            ResearchExecutionMode.Research,
            request.Mode);

        Assert.Equal(
            expectedParametersJson,
            request.ParametersJson);

        Assert.Null(
            request.EnvironmentProfileId);

        Assert.Null(
            request.ResourceProfileId);

        Assert.True(request.IsValid);
    }

    // ---------------------------------------------------
    // Unsupported execution modes
    // ---------------------------------------------------

    [Theory]
    [InlineData("Research")]
    [InlineData(" research")]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData(null)]
    public void UnsupportedExecutionModeIsRejected(
        string? mode)
    {
        Assert.False(
            ResearchRunConfigurationWire.TryParseMode(
                mode,
                out var parsed));

        Assert.Equal(
            default(ResearchExecutionMode),
            parsed);

        var createBody =
            DeserializeCreate(ValidCreateJson)! with
            {
                Mode = mode
            };

        Assert.False(
            ResearchRunConfigurationRequestMapper.TryMap(
                createBody,
                out var createRequest));

        Assert.Null(createRequest);

        var updateBody =
            DeserializeUpdate(ValidUpdateJson)! with
            {
                Mode = mode
            };

        Assert.False(
            ResearchRunConfigurationRequestMapper.TryMap(
                updateBody,
                out var updateRequest));

        Assert.Null(updateRequest);
    }

    // ---------------------------------------------------
    // Strict JSON deserialization
    // ---------------------------------------------------

    [Fact]
    public void StrictDeserializerRejectsMalformedWireContracts()
    {
        var invalidCreatePayloads =
            new[]
            {
                "{",

                "[]",

                "{}",

                AddProperties(
                    ValidCreateJson,
                    """
                    "unknownProperty":true
                    """),

                AddProperties(
                    ValidCreateJson,
                    """
                    "ownerUserId":"8cb2df89-f64a-4549-af89-990066d33c83"
                    """),

                AddProperties(
                    ValidCreateJson,
                    """
                    "projectId":"b0905dc2-fb94-4dd3-bfd1-2069bb5c09c8"
                    """),

                AddProperties(
                    ValidCreateJson,
                    """
                    "name":"Duplicate Research"
                    """),

                ValidCreateJson.Replace(
                    "\"name\"",
                    "\"Name\"",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    ",\"mode\":\"research\"",
                    "",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"mode\":\"research\"",
                    "\"mode\":2",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    RevisionId.ToString("D"),
                    "not-a-guid",
                    StringComparison.Ordinal),

                AddProperties(
                    ValidCreateJson,
                    """
                    "environmentProfileId":123
                    """),

                AddProperties(
                    ValidCreateJson,
                    """
                    "version":0
                    """)
            };

        foreach (var payload in invalidCreatePayloads)
        {
            Assert.Throws<JsonException>(
                () => DeserializeCreate(payload));
        }

        var invalidUpdatePayloads =
            new[]
            {
                ValidCreateJson,

                ValidUpdateJson.Replace(
                    "\"expectedVersion\":3",
                    "\"expectedVersion\":\"3\"",
                    StringComparison.Ordinal),

                ValidUpdateJson.Replace(
                    "\"expectedVersion\":3",
                    "\"expectedVersion\":3.5",
                    StringComparison.Ordinal),

                ValidUpdateJson.Replace(
                    "\"expectedVersion\":3",
                    "\"expectedVersion\":9223372036854775808",
                    StringComparison.Ordinal),

                AddProperties(
                    ValidUpdateJson,
                    """
                    "expectedVersion":4
                    """),

                AddProperties(
                    ValidUpdateJson,
                    """
                    "createdAtUtc":"2026-12-01T12:00:00Z"
                    """),

                ValidUpdateJson.Replace(
                    "\"expectedVersion\"",
                    "\"ExpectedVersion\"",
                    StringComparison.Ordinal),

                AddProperties(
                    ValidUpdateJson,
                    """
                    "unexpected":true
                    """)
            };

        foreach (var payload in invalidUpdatePayloads)
        {
            Assert.Throws<JsonException>(
                () => DeserializeUpdate(payload));
        }
    }

    // ---------------------------------------------------
    // Request-shape validation
    // ---------------------------------------------------

    [Fact]
    public void MapperRejectsInvalidRequestShapes()
    {
        var validCreate =
            DeserializeCreate(ValidCreateJson)!;

        CreateResearchRunConfigurationBody?[]
            invalidCreateBodies =
            [
                null,

                validCreate with
                {
                    Name = null
                },

                validCreate with
                {
                    Name = " "
                },

                validCreate with
                {
                    EntryPointFileId = null
                },

                validCreate with
                {
                    EntryPointFileId = " "
                },

                validCreate with
                {
                    ExpectedRevisionId = null
                },

                validCreate with
                {
                    ExpectedRevisionId = Guid.Empty
                },

                validCreate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            new[] { 1, 2 })
                },

                validCreate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            "{}")
                },

                validCreate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            42)
                },

                validCreate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            true)
                }
            ];

        foreach (var body in invalidCreateBodies)
        {
            Assert.False(
                ResearchRunConfigurationRequestMapper.TryMap(
                    body,
                    out var request));

            Assert.Null(request);
        }

        var validUpdate =
            DeserializeUpdate(ValidUpdateJson)!;

        UpdateResearchRunConfigurationBody?[]
            invalidUpdateBodies =
            [
                null,

                validUpdate with
                {
                    ExpectedVersion = null
                },

                validUpdate with
                {
                    ExpectedVersion = -1
                },

                validUpdate with
                {
                    ExpectedRevisionId = null
                },

                validUpdate with
                {
                    ExpectedRevisionId = Guid.Empty
                },

                validUpdate with
                {
                    Name = null
                },

                validUpdate with
                {
                    EntryPointFileId = ""
                },

                validUpdate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            new[] { 1, 2 })
                },

                validUpdate with
                {
                    Parameters =
                        JsonSerializer.SerializeToElement(
                            "not-an-object")
                }
            ];

        foreach (var body in invalidUpdateBodies)
        {
            Assert.False(
                ResearchRunConfigurationRequestMapper.TryMap(
                    body,
                    out var request));

            Assert.Null(request);
        }
    }

    // ---------------------------------------------------
    // Outgoing configuration representation
    // ---------------------------------------------------

    [Fact]
    public void ResponsePreservesMetadataAndStructuredParameters()
    {
        var snapshot =
            CreateSnapshot();

        var response =
            ResearchRunConfigurationResponse
                .FromSnapshot(snapshot);

        Assert.Equal(
            snapshot.Id,
            response.Id);

        Assert.Equal(
            snapshot.ProjectId,
            response.ProjectId);

        Assert.Equal(
            snapshot.Name,
            response.Name);

        Assert.Equal(
            snapshot.EntryPointFileId,
            response.EntryPointFileId);

        Assert.Equal(
            "research",
            response.Mode);

        Assert.Equal(
            snapshot.EnvironmentProfileId,
            response.EnvironmentProfileId);

        Assert.Equal(
            snapshot.ResourceProfileId,
            response.ResourceProfileId);

        Assert.Equal(
            snapshot.Version,
            response.Version);

        Assert.Equal(
            snapshot.CreatedAtUtc,
            response.CreatedAtUtc);

        Assert.Equal(
            snapshot.UpdatedAtUtc,
            response.UpdatedAtUtc);

        Assert.Equal(
            JsonValueKind.Object,
            response.Parameters.ValueKind);

        // This also verifies that the cloned
        // JsonElement survives JsonDocument disposal.

        Assert.Equal(
            42,
            response.Parameters
                .GetProperty("seed")
                .GetInt32());

        Assert.Equal(
            new[] { 0.2, 0.8 },
            response.Parameters
                .GetProperty("weights")
                .EnumerateArray()
                .Select(element =>
                    element.GetDouble())
                .ToArray());

        Assert.Equal(
            "Σ",
            response.Parameters
                .GetProperty("label")
                .GetString());

        var json =
            JsonSerializer.SerializeToElement(
                response,
                WebJson);

        Assert.Equal(
            JsonValueKind.Object,
            json.GetProperty("parameters")
                .ValueKind);

        Assert.Equal(
            "research",
            json.GetProperty("mode")
                .GetString());

        Assert.False(
            json.TryGetProperty(
                "parametersJson",
                out _));

        Assert.False(
            json.TryGetProperty(
                "normalizedName",
                out _));

        Assert.False(
            json.TryGetProperty(
                "ownerUserId",
                out _));

        var defaults =
            ResearchRunConfigurationResponse.FromSnapshot(
                snapshot with
                {
                    EnvironmentProfileId = null,
                    ResourceProfileId = null,
                    ParametersJson = "{}"
                });

        Assert.Null(
            defaults.EnvironmentProfileId);

        Assert.Null(
            defaults.ResourceProfileId);

        Assert.Empty(
            defaults.Parameters
                .EnumerateObject()
                .ToArray());
    }

    // ---------------------------------------------------
    // Entry-point availability wire representation
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        ResearchRunConfigurationEntryPointStatus.Available,
        "available",
        "src/main.py",
        true)]
    [InlineData(
        ResearchRunConfigurationEntryPointStatus.Missing,
        "missing",
        null,
        false)]
    [InlineData(
        ResearchRunConfigurationEntryPointStatus.NotPythonFile,
        "not-python-file",
        "src/main.txt",
        false)]
    [InlineData(
        ResearchRunConfigurationEntryPointStatus.NoSavedWorkspace,
        "no-saved-workspace",
        null,
        false)]
    public void ViewMapsEntryPointAvailability(
        ResearchRunConfigurationEntryPointStatus status,
        string expectedWireStatus,
        string? path,
        bool expectedAvailable)
    {
        Guid? revisionId =
            status ==
                ResearchRunConfigurationEntryPointStatus
                    .NoSavedWorkspace
                ? null
                : RevisionId;

        var view =
            new ResearchRunConfigurationView(
                CreateSnapshot(),

                new ResearchRunConfigurationEntryPoint(
                    status,
                    path),

                revisionId);

        var response =
            ResearchRunConfigurationViewResponse
                .FromView(view);

        Assert.Equal(
            ConfigurationId,
            response.Configuration.Id);

        Assert.Equal(
            expectedWireStatus,
            response.EntryPoint.Status);

        Assert.Equal(
            path,
            response.EntryPoint.Path);

        Assert.Equal(
            expectedAvailable,
            response.EntryPoint.IsAvailable);

        Assert.Equal(
            revisionId,
            response.WorkspaceRevisionId);

        var json =
            JsonSerializer.SerializeToElement(
                response,
                WebJson);

        var entryPoint =
            json.GetProperty("entryPoint");

        Assert.Equal(
            expectedWireStatus,
            entryPoint.GetProperty("status")
                .GetString());

        Assert.Equal(
            expectedAvailable,
            entryPoint.GetProperty("isAvailable")
                .GetBoolean());
    }

    // ---------------------------------------------------
    // Configuration collection representation
    // ---------------------------------------------------

    [Fact]
    public void ListPreservesOrderingAndWorkspaceRevision()
    {
        var first =
            CreateSnapshot() with
            {
                Name = "Analysis Research"
            };

        var second =
            CreateSnapshot() with
            {
                Id = Guid.NewGuid(),
                Name = "Volatility Research"
            };

        var list =
            new ResearchRunConfigurationList(
                ProjectId,
                RevisionId,
                7,

                new[]
                {
                    new ResearchRunConfigurationView(
                        first,

                        new ResearchRunConfigurationEntryPoint(
                            ResearchRunConfigurationEntryPointStatus
                                .Available,
                            "src/main.py"),

                        RevisionId),

                    new ResearchRunConfigurationView(
                        second,

                        new ResearchRunConfigurationEntryPoint(
                            ResearchRunConfigurationEntryPointStatus
                                .Missing,
                            null),

                        RevisionId)
                });

        var response =
            ResearchRunConfigurationListResponse
                .FromList(list);

        Assert.Equal(
            ProjectId,
            response.ProjectId);

        Assert.Equal(
            RevisionId,
            response.CurrentRevisionId);

        Assert.Equal(
            7L,
            response.CurrentRevisionNumber);

        Assert.Equal(
            new[] { first.Id, second.Id },

            response.Items
                .Select(item =>
                    item.Configuration.Id)
                .ToArray());

        Assert.All(
            response.Items,
            item =>
                Assert.Equal(
                    RevisionId,
                    item.WorkspaceRevisionId));

        var empty =
            ResearchRunConfigurationListResponse.FromList(
                new ResearchRunConfigurationList(
                    ProjectId,
                    null,
                    0,
                    Array.Empty<
                        ResearchRunConfigurationView>()));

        Assert.Null(empty.CurrentRevisionId);

        Assert.Equal(
            0L,
            empty.CurrentRevisionNumber);

        Assert.Empty(empty.Items);
    }

    // ---------------------------------------------------
    // Unexpected persisted domain values
    // ---------------------------------------------------

    [Fact]
    public void ResponseRejectsUnsupportedDomainEnumValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ResearchRunConfigurationWire.ModeToWire(
                (ResearchExecutionMode)999));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => ResearchRunConfigurationWire.StatusToWire(
                (ResearchRunConfigurationEntryPointStatus)999));

        Assert.Throws<InvalidDataException>(
            () => ResearchRunConfigurationResponse.FromSnapshot(
                CreateSnapshot() with
                {
                    ParametersJson = "[]"
                }));
    }
}
