
using System.Text;
using System.Text.Json;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchDatasetAttachmentHttpContractTests
{
    private const string DatasetId =
        "equities-aapl";

    private const string DatasetVersion =
        "v2026-12-01";

    private const string Alias =
        "aapl_prices";

    private static readonly Guid ProjectId =
        Guid.Parse(
            "b0905dc2-fb94-4dd3-bfd1-2069bb5c09c8");

    private static readonly Guid AttachmentId =
        Guid.Parse(
            "82956697-6cc7-4549-a598-68c981ccf285");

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
        {"datasetId":"equities-aapl","datasetVersion":"v2026-12-01","alias":"aapl_prices","format":"csv"}
        """;

    private static CreateResearchDatasetAttachmentBody?
        Deserialize(string json)
    {
        return ResearchDatasetAttachmentRequestMapper
            .DeserializeCreate(
                Encoding.UTF8.GetBytes(json));
    }

    private static string AddProperty(
        string json,
        string property)
    {
        return json[..^1]
            + ","
            + property
            + "}";
    }

    private static ResearchDatasetAttachmentSnapshot
        CreateSnapshot(
            DatasetFormat format = DatasetFormat.Csv)
    {
        var logicalFileName =
            format == DatasetFormat.Parquet

                ? "aapl_prices.parquet"

                : "aapl_prices.csv";

        return new ResearchDatasetAttachmentSnapshot(
            AttachmentId,
            ProjectId,
            DatasetId,
            DatasetVersion,
            Alias,
            format,
            logicalFileName,
            Timestamp);
    }

    // ---------------------------------------------------
    // Stable dataset format wire representations
    // ---------------------------------------------------

    [Theory]
    [InlineData(DatasetFormat.Csv, "csv")]
    [InlineData(DatasetFormat.Parquet, "parquet")]
    public void SupportedFormatsRoundTrip(
        DatasetFormat format,
        string wireValue)
    {
        Assert.Equal(
            wireValue,

            ResearchDatasetAttachmentWire
                .FormatToWire(format));

        Assert.True(
            ResearchDatasetAttachmentWire
                .TryParseFormat(
                    wireValue,
                    out var parsed));

        Assert.Equal(
            format,
            parsed);

        var json =
            ValidCreateJson.Replace(
                "\"csv\"",
                JsonSerializer.Serialize(wireValue),
                StringComparison.Ordinal);

        var body =
            Deserialize(json);

        Assert.NotNull(body);

        Assert.True(
            ResearchDatasetAttachmentRequestMapper
                .TryMap(
                    body,
                    out var request));

        Assert.NotNull(request);

        Assert.Equal(
            format,
            request!.Format);
    }

    // ---------------------------------------------------
    // Unsupported dataset formats
    // ---------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("CSV")]
    [InlineData("Parquet")]
    [InlineData(" csv")]
    [InlineData("json")]
    [InlineData("1")]
    public void UnsupportedFormatsAreRejected(
        string? wireValue)
    {
        Assert.False(
            ResearchDatasetAttachmentWire
                .TryParseFormat(
                    wireValue,
                    out var format));

        Assert.Equal(
            default(DatasetFormat),
            format);

        var body =
            Deserialize(ValidCreateJson)! with
            {
                Format = wireValue
            };

        Assert.False(
            ResearchDatasetAttachmentRequestMapper
                .TryMap(
                    body,
                    out var request));

        Assert.Null(request);
    }

    // ---------------------------------------------------
    // Exact application request mapping
    // ---------------------------------------------------

    [Fact]
    public void CreateRequestPreservesExactDatasetReference()
    {
        var body =
            Deserialize(ValidCreateJson);

        Assert.NotNull(body);

        Assert.True(
            ResearchDatasetAttachmentRequestMapper
                .TryMap(
                    body,
                    out var request));

        Assert.NotNull(request);

        Assert.Equal(
            DatasetId,
            request!.DatasetId);

        Assert.Equal(
            DatasetVersion,
            request.DatasetVersion);

        Assert.Equal(
            Alias,
            request.Alias);

        Assert.Equal(
            DatasetFormat.Csv,
            request.Format);

        Assert.True(request.IsValid);

        // The HTTP mapper must not silently normalize
        // or substitute a dataset identifier or version.

        var exactBody =
            body! with
            {
                DatasetId = "Equities-AAPL",
                DatasetVersion = "Version-2026-12-01"
            };

        Assert.True(
            ResearchDatasetAttachmentRequestMapper
                .TryMap(
                    exactBody,
                    out var exactRequest));

        Assert.NotNull(exactRequest);

        Assert.Equal(
            exactBody.DatasetId,
            exactRequest!.DatasetId);

        Assert.Equal(
            exactBody.DatasetVersion,
            exactRequest.DatasetVersion);
    }

    // ---------------------------------------------------
    // Strict request deserialization
    // ---------------------------------------------------

    [Fact]
    public void StrictDeserializerRejectsMalformedContracts()
    {
        var invalidPayloads =
            new[]
            {
                "",

                "{",

                "[]",

                "{}",

                // Missing required properties.

                ValidCreateJson.Replace(
                    "\"datasetId\":\"equities-aapl\",",
                    "",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"datasetVersion\":\"v2026-12-01\",",
                    "",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"alias\":\"aapl_prices\",",
                    "",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    ",\"format\":\"csv\"",
                    "",
                    StringComparison.Ordinal),

                // Incorrect property casing.

                ValidCreateJson.Replace(
                    "\"datasetId\"",
                    "\"DatasetId\"",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"format\"",
                    "\"Format\"",
                    StringComparison.Ordinal),

                // Incorrect JSON value types.

                ValidCreateJson.Replace(
                    "\"format\":\"csv\"",
                    "\"format\":1",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"alias\":\"aapl_prices\"",
                    "\"alias\":123",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"datasetVersion\":\"v2026-12-01\"",
                    "\"datasetVersion\":true",
                    StringComparison.Ordinal),

                ValidCreateJson.Replace(
                    "\"datasetId\":\"equities-aapl\"",
                    "\"datasetId\":{}",
                    StringComparison.Ordinal),

                // Duplicate known properties.

                AddProperty(
                    ValidCreateJson,
                    "\"datasetId\":\"equities-msft\""),

                AddProperty(
                    ValidCreateJson,
                    "\"datasetVersion\":\"v2026-12-02\""),

                AddProperty(
                    ValidCreateJson,
                    "\"alias\":\"different_alias\""),

                AddProperty(
                    ValidCreateJson,
                    "\"format\":\"parquet\""),

                // Client-supplied server-owned metadata.

                AddProperty(
                    ValidCreateJson,
                    "\"id\":\""
                    + AttachmentId.ToString("D")
                    + "\""),

                AddProperty(
                    ValidCreateJson,
                    "\"projectId\":\""
                    + ProjectId.ToString("D")
                    + "\""),

                AddProperty(
                    ValidCreateJson,
                    "\"ownerUserId\":\"foreign-owner\""),

                AddProperty(
                    ValidCreateJson,
                    "\"createdAtUtc\":\"2026-12-01T12:00:00Z\""),

                AddProperty(
                    ValidCreateJson,
                    "\"logicalFileName\":\"other.csv\""),

                // Untrusted storage and access metadata.

                AddProperty(
                    ValidCreateJson,
                    "\"storagePath\":\"/private/data.csv\""),

                AddProperty(
                    ValidCreateJson,
                    "\"downloadUrl\":\"https://example.com/data.csv\""),

                AddProperty(
                    ValidCreateJson,
                    "\"isAuthorized\":true"),

                AddProperty(
                    ValidCreateJson,
                    "\"isAvailable\":true"),

                AddProperty(
                    ValidCreateJson,
                    "\"accessToken\":\"untrusted-token\""),

                AddProperty(
                    ValidCreateJson,
                    "\"expectedRevisionId\":null"),

                AddProperty(
                    ValidCreateJson,
                    "\"expectedVersion\":0"),

                AddProperty(
                    ValidCreateJson,
                    "\"unexpected\":true"),

                // Invalid JSON formatting.

                ValidCreateJson[..^1] + ",}",

                ValidCreateJson + "{}",

                "/* comment */" + ValidCreateJson
            };

        foreach (var payload in invalidPayloads)
        {
            Assert.Throws<JsonException>(
                () => Deserialize(payload));
        }
    }

    // ---------------------------------------------------
    // Preliminary application request validation
    // ---------------------------------------------------

    [Fact]
    public void MapperRejectsMissingAndBlankFields()
    {
        var valid =
            Deserialize(ValidCreateJson)!;

        CreateResearchDatasetAttachmentBody?[]
            invalidBodies =
            [
                null,

                Deserialize("null"),

                valid with
                {
                    DatasetId = null
                },

                valid with
                {
                    DatasetId = ""
                },

                valid with
                {
                    DatasetId = " "
                },

                valid with
                {
                    DatasetVersion = null
                },

                valid with
                {
                    DatasetVersion = ""
                },

                valid with
                {
                    DatasetVersion = " "
                },

                valid with
                {
                    Alias = null
                },

                valid with
                {
                    Alias = ""
                },

                valid with
                {
                    Alias = " "
                },

                valid with
                {
                    Format = null
                }
            ];

        foreach (var body in invalidBodies)
        {
            Assert.False(
                ResearchDatasetAttachmentRequestMapper
                    .TryMap(
                        body,
                        out var request));

            Assert.Null(request);
        }
    }

    // ---------------------------------------------------
    // Public response mapping
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        DatasetFormat.Csv,
        "csv",
        "aapl_prices.csv")]

    [InlineData(
        DatasetFormat.Parquet,
        "parquet",
        "aapl_prices.parquet")]

    public void ResponsePreservesAttachmentMetadata(
        DatasetFormat format,
        string expectedWireFormat,
        string expectedFileName)
    {
        var snapshot =
            CreateSnapshot(format);

        var response =
            ResearchDatasetAttachmentResponse
                .FromSnapshot(snapshot);

        Assert.Equal(
            snapshot.Id,
            response.Id);

        Assert.Equal(
            snapshot.ProjectId,
            response.ProjectId);

        Assert.Equal(
            DatasetId,
            response.DatasetId);

        Assert.Equal(
            DatasetVersion,
            response.DatasetVersion);

        Assert.Equal(
            Alias,
            response.Alias);

        Assert.Equal(
            expectedWireFormat,
            response.Format);

        Assert.Equal(
            expectedFileName,
            response.LogicalFileName);

        Assert.Equal(
            Timestamp,
            response.CreatedAtUtc);

        Assert.Equal(
            DateTimeKind.Utc,
            response.CreatedAtUtc.Kind);

        var json =
            JsonSerializer.SerializeToElement(
                response,
                WebJson);

        Assert.Equal(
            JsonValueKind.String,
            json.GetProperty("format").ValueKind);

        Assert.Equal(
            expectedWireFormat,
            json.GetProperty("format").GetString());

        Assert.Equal(
            expectedFileName,
            json.GetProperty("logicalFileName").GetString());

        Assert.Equal(
            DatasetVersion,
            json.GetProperty("datasetVersion").GetString());

        Assert.Equal(
            Timestamp,
            json.GetProperty("createdAtUtc").GetDateTime());

        // Verify the complete public response shape.
        //
        // No storage paths, credentials, authorization
        // flags or internal ownership information.

        var expectedProperties =
            new[]
            {
                "id",
                "projectId",
                "datasetId",
                "datasetVersion",
                "alias",
                "format",
                "logicalFileName",
                "createdAtUtc"
            };

        var actualProperties =
            json.EnumerateObject()
                .Select(property => property.Name)
                .ToArray();

        Assert.Equal(
            expectedProperties
                .OrderBy(
                    name => name,
                    StringComparer.Ordinal)
                .ToArray(),

            actualProperties
                .OrderBy(
                    name => name,
                    StringComparer.Ordinal)
                .ToArray());
    }

    // ---------------------------------------------------
    // Attachment collection response
    // ---------------------------------------------------

    [Fact]
    public void CollectionMappingPreservesOrderAndEmptyLists()
    {
        var first =
            CreateSnapshot();

        var second =
            CreateSnapshot(
                DatasetFormat.Parquet) with
            {
                Id = Guid.NewGuid(),

                DatasetId = "options-spx",

                Alias = "options_chain",

                LogicalFileName =
                    "options_chain.parquet"
            };

        var input =
            new List<ResearchDatasetAttachmentSnapshot>
            {
                first,
                second
            };

        var list =
            new ResearchDatasetAttachmentList(
                ProjectId,
                input);

        var response =
            ResearchDatasetAttachmentListResponse
                .FromList(list);

        Assert.Equal(
            ProjectId,
            response.ProjectId);

        Assert.Equal(
            2,
            response.Items.Count);

        Assert.Equal(
            new[] { first.Id, second.Id },

            response.Items
                .Select(item => item.Id)
                .ToArray());

        Assert.Equal(
            "csv",
            response.Items[0].Format);

        Assert.Equal(
            "parquet",
            response.Items[1].Format);

        Assert.Equal(
            "options_chain.parquet",
            response.Items[1].LogicalFileName);

        Assert.All(
            response.Items,
            item =>
                Assert.Equal(
                    ProjectId,
                    item.ProjectId));

        // Changes to the source collection must not
        // modify the mapped public response.

        input.Clear();

        Assert.Equal(
            2,
            response.Items.Count);

        var readOnlyItems =
            Assert.IsAssignableFrom<
                IList<ResearchDatasetAttachmentResponse>>(
                    response.Items);

        Assert.True(readOnlyItems.IsReadOnly);

        Assert.Throws<NotSupportedException>(
            () => readOnlyItems.Clear());

        var json =
            JsonSerializer.SerializeToElement(
                response,
                WebJson);

        Assert.Equal(
            2,
            json.GetProperty("items")
                .GetArrayLength());

        Assert.Equal(
            ProjectId,
            json.GetProperty("projectId")
                .GetGuid());

        Assert.Equal(
            2,
            json.EnumerateObject().Count());

        var empty =
            ResearchDatasetAttachmentListResponse
                .FromList(
                    new ResearchDatasetAttachmentList(
                        ProjectId,
                        Array.Empty<
                            ResearchDatasetAttachmentSnapshot>()));

        Assert.Equal(
            ProjectId,
            empty.ProjectId);

        Assert.Empty(empty.Items);

        var emptyJson =
            JsonSerializer.SerializeToElement(
                empty,
                WebJson);

        Assert.Equal(
            JsonValueKind.Array,
            emptyJson.GetProperty("items")
                .ValueKind);

        Assert.Equal(
            0,
            emptyJson.GetProperty("items")
                .GetArrayLength());
    }

    // ---------------------------------------------------
    // Invalid response mapping
    // ---------------------------------------------------

    [Fact]
    public void ResponseMappersRejectInvalidDomainValues()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchDatasetAttachmentResponse
                    .FromSnapshot(null!));

        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchDatasetAttachmentListResponse
                    .FromList(null!));

        Assert.Throws<ArgumentOutOfRangeException>(
            () =>
                ResearchDatasetAttachmentWire
                    .FormatToWire(
                        (DatasetFormat)999));

        var invalid =
            CreateSnapshot() with
            {
                Format = (DatasetFormat)999
            };

        Assert.Throws<ArgumentOutOfRangeException>(
            () =>
                ResearchDatasetAttachmentResponse
                    .FromSnapshot(invalid));
    }
}
