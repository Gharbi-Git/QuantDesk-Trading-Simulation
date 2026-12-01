
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchRequestLimitsTests
{
    [Fact]
    public void ProjectMetadataLimitIsFourKiB()
    {
        Assert.Equal(
            4_096,
            ResearchRequestLimits.ProjectMetadataBytes);
    }

    [Fact]
    public void DatasetAttachmentLimitIsFourKiB()
    {
        Assert.Equal(
            4_096,
            ResearchRequestLimits.DatasetAttachmentBytes);
    }

    [Fact]
    public void RunConfigurationLimitIs256KiB()
    {
        Assert.Equal(
            262_144,
            ResearchRequestLimits.RunConfigurationBytes);
    }

    [Fact]
    public void WorkspaceLimitIs64MiB()
    {
        Assert.Equal(
            67_108_864,
            ResearchRequestLimits.WorkspaceBytes);
    }

    [Fact]
    public void TransportLimitsReflectResourceRequirements()
    {
        Assert.True(
            ResearchRequestLimits.ProjectMetadataBytes
            < ResearchRequestLimits.RunConfigurationBytes);

        Assert.True(
            ResearchRequestLimits.DatasetAttachmentBytes
            < ResearchRequestLimits.RunConfigurationBytes);

        Assert.True(
            ResearchRequestLimits.RunConfigurationBytes
            < ResearchRequestLimits.WorkspaceBytes);
    }
}
