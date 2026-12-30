
namespace QuantDesk.Api.Research;

/// <summary>
/// HTTP request-body size policies for Research Studio.
///
/// Transport limits are separate from domain limits,
/// source archive limits and execution resource quotas.
/// </summary>
public static class ResearchRequestLimits
{
    public const int ProjectMetadataBytes =
        4 * 1024;

    public const int DatasetAttachmentBytes =
        4 * 1024;

    public const int RunConfigurationBytes =
        256 * 1024;

    public const int WorkspaceBytes =
        64 * 1024 * 1024;
}
