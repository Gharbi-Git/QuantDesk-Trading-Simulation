
using System.Text.Json;
using System.Text.Json.Serialization;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

public sealed record SaveResearchWorkspaceBody(
    Guid? ExpectedRevisionId,
    ResearchWorkspaceContentBody? Workspace);

public sealed record ResearchWorkspaceContentBody(
    IReadOnlyList<ResearchWorkspaceNodeBody?>? Nodes);

public sealed record ResearchWorkspaceNodeBody(
    string? Id,
    string? ParentId,
    string? Name,
    string? Kind,
    string? Content);

public sealed record ResearchWorkspaceSaveResponse(
    ResearchProjectResponse Project,
    ResearchWorkspaceRevisionResponse Revision,
    bool CreatedNewRevision)
{
    public static ResearchWorkspaceSaveResponse FromReceipt(
        ResearchWorkspaceSaveReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        return new ResearchWorkspaceSaveResponse(
            ResearchProjectResponse.FromSnapshot(
                receipt.Project),

            ResearchWorkspaceRevisionResponse.FromSnapshot(
                receipt.Revision),

            receipt.CreatedNewRevision);
    }
}

internal static class ResearchWorkspaceSaveRequestMapper
{
    private static readonly JsonSerializerOptions RequestOptions =
        new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,

            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,

            RespectRequiredConstructorParameters = true,

            AllowDuplicateProperties = false,

            MaxDepth = 16
        };

    public static SaveResearchWorkspaceBody? Deserialize(
        ReadOnlySpan<byte> utf8Json)
    {
        return JsonSerializer
            .Deserialize<SaveResearchWorkspaceBody>(
                utf8Json,
                RequestOptions);
    }

    public static bool TryMap(
        SaveResearchWorkspaceBody? body,
        out SaveResearchWorkspaceRequest? request)
    {
        request = null;

        if (body is null ||
            body.ExpectedRevisionId == Guid.Empty ||
            body.Workspace?.Nodes is not { } nodes ||
            nodes.Count > WorkspaceLimits.MaxNodes)
        {
            return false;
        }

        try
        {
            var workspaceNodes =
                new List<WorkspaceNode>(nodes.Count);

            foreach (var node in nodes)
            {
                if (node is null ||
                    node.Id is null ||
                    node.Name is null)
                {
                    return false;
                }

                WorkspaceNode mappedNode;

                switch (node.Kind)
                {
                    case "file" when node.Content is not null:

                        mappedNode =
                            WorkspaceNode.CreateFile(
                                node.Id,
                                node.ParentId,
                                node.Name,
                                node.Content);

                        break;

                    case "binary" when node.Content is not null:
                        mappedNode = WorkspaceNode.CreateEncodedBinaryFile(node.Id, node.ParentId, node.Name, node.Content);
                        break;

                    case "folder" when node.Content is null:

                        mappedNode =
                            WorkspaceNode.CreateFolder(
                                node.Id,
                                node.ParentId,
                                node.Name);

                        break;

                    default:

                        return false;
                }

                workspaceNodes.Add(mappedNode);
            }

            // Delegate all structural validation to
            // the existing workspace domain model.

            var workspace =
                WorkspaceSnapshot.Create(workspaceNodes);

            var candidate =
                new SaveResearchWorkspaceRequest(
                    body.ExpectedRevisionId,
                    workspace);

            if (!candidate.IsValid)
            {
                return false;
            }

            request = candidate;

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
