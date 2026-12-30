
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

// -------------------------------------------------------
// Incoming HTTP request contract
// -------------------------------------------------------

public sealed record CreateResearchDatasetAttachmentBody(
    string? DatasetId,
    string? DatasetVersion,
    string? Alias,
    string? Format);

// -------------------------------------------------------
// Outgoing HTTP response contracts
// -------------------------------------------------------

public sealed record ResearchDatasetAttachmentResponse(
    Guid Id,
    Guid ProjectId,
    string DatasetId,
    string DatasetVersion,
    string Alias,
    string Format,
    string LogicalFileName,
    DateTime CreatedAtUtc)
{
    public static ResearchDatasetAttachmentResponse
        FromSnapshot(
            ResearchDatasetAttachmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new ResearchDatasetAttachmentResponse(
            snapshot.Id,
            snapshot.ProjectId,
            snapshot.DatasetId,
            snapshot.DatasetVersion,
            snapshot.Alias,

            ResearchDatasetAttachmentWire.FormatToWire(
                snapshot.Format),

            snapshot.LogicalFileName,
            snapshot.CreatedAtUtc);
    }
}

public sealed record ResearchDatasetAttachmentListResponse(
    Guid ProjectId,
    IReadOnlyList<ResearchDatasetAttachmentResponse> Items)
{
    public static ResearchDatasetAttachmentListResponse
        FromList(
            ResearchDatasetAttachmentList list)
    {
        ArgumentNullException.ThrowIfNull(list);

        var items =
            list.Items
                .Select(
                    ResearchDatasetAttachmentResponse
                        .FromSnapshot)
                .ToArray();

        return new ResearchDatasetAttachmentListResponse(
            list.ProjectId,
            Array.AsReadOnly(items));
    }
}

// -------------------------------------------------------
// Explicit stable dataset format wire representations
// -------------------------------------------------------

public static class ResearchDatasetAttachmentWire
{
    public static string FormatToWire(
        DatasetFormat format)
    {
        return format switch
        {
            DatasetFormat.Csv =>
                "csv",

            DatasetFormat.Parquet =>
                "parquet",

            _ => throw new ArgumentOutOfRangeException(
                nameof(format),
                format,
                "Unsupported dataset format.")
        };
    }

    public static bool TryParseFormat(
        string? value,
        out DatasetFormat format)
    {
        format = value switch
        {
            "csv" =>
                DatasetFormat.Csv,

            "parquet" =>
                DatasetFormat.Parquet,

            _ => default
        };

        return Enum.IsDefined(format);
    }
}

// -------------------------------------------------------
// Strict JSON deserialization and application mapping
// -------------------------------------------------------

public static class ResearchDatasetAttachmentRequestMapper
{
    private static readonly JsonSerializerOptions StrictJson =
        new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,

            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,

            NumberHandling =
                JsonNumberHandling.Strict,

            RespectRequiredConstructorParameters = true,

            AllowDuplicateProperties = false,

            MaxDepth = 8
        };

    public static CreateResearchDatasetAttachmentBody?
        DeserializeCreate(ReadOnlySpan<byte> json)
    {
        return JsonSerializer.Deserialize<
            CreateResearchDatasetAttachmentBody>(
                json,
                StrictJson);
    }

    public static bool TryMap(
        CreateResearchDatasetAttachmentBody? body,

        [NotNullWhen(true)]
        out CreateResearchDatasetAttachmentRequest? request)
    {
        request = null;

        if (body is null ||
            !ResearchDatasetAttachmentWire.TryParseFormat(
                body.Format,
                out var format))
        {
            return false;
        }

        var candidate =
            new CreateResearchDatasetAttachmentRequest(
                body.DatasetId,
                body.DatasetVersion,
                body.Alias,
                format);

        if (!candidate.IsValid)
        {
            return false;
        }

        // Preserve the exact dataset identifier and
        // version supplied by the client.
        //
        // Detailed identifier, version and alias
        // validation remains the domain's responsibility.
        //
        // Authorization remains the responsibility
        // of the trusted dataset access resolver.

        request = candidate;

        return true;
    }
}
