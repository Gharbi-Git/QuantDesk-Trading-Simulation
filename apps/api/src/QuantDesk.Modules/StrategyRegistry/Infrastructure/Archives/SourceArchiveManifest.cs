using System.Text.Json.Serialization;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SourceArchiveManifest(
    [property: JsonPropertyName("formatVersion")]
    string FormatVersion,

    [property: JsonPropertyName("nodes")]
    IReadOnlyList<SourceArchiveManifestNode> Nodes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SourceArchiveManifestNode(
    [property: JsonPropertyName("id")]
    string Id,

    [property: JsonPropertyName("parentId")]
    string? ParentId,

    [property: JsonPropertyName("name")]
    string Name,

    [property: JsonPropertyName("kind")]
    string Kind);