using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using Xunit;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketExecutionPhase6Tests
{
    private static readonly string Version = new('a',64);
    private static MarketResolvedDataset Binding(string alias="sap",int bytes=123) =>
        new("md-xetr-de0007164600",Version,alias,"csv","md-xetr-de0007164600","sha256:"+new string('b',64),
            bytes,"quantdesk-market-csv-v1",Version);

    [Fact]
    public void ExactCsvBindingAccepted() => Assert.True(MarketExecutionDatasetRules.Valid(new[]{Binding()}));

    [Theory]
    [InlineData("../sap")]
    [InlineData("SAP")]
    [InlineData("a/b")]
    [InlineData("")]
    public void UnsafeAliasesRejected(string alias) => Assert.False(MarketExecutionDatasetRules.Valid(new[]{Binding(alias)}));

    [Fact]
    public void DuplicateAliasesRejected() => Assert.False(MarketExecutionDatasetRules.Valid(new[]{Binding(),Binding()}));

    [Fact]
    public void AggregateBoundEnforced() => Assert.False(MarketExecutionDatasetRules.Valid(new[]{
        Binding("sap",MarketExecutionDatasetRules.MaxBytes),Binding("option",1)}));

    [Fact]
    public void ClaimDigestAndVersionMustBePinned()
    {
        Assert.False(MarketExecutionDatasetRules.Valid(new[]{Binding() with {ContentDigest="sha256:invalid"}}));
        Assert.False(MarketExecutionDatasetRules.Valid(new[]{Binding() with {ProvenanceRef="latest"}}));
        Assert.False(MarketExecutionDatasetRules.Valid(new[]{Binding() with {Format="parquet"}}));
    }
}
