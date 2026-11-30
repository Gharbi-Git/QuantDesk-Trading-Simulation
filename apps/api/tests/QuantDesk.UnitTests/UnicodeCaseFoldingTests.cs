using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class UnicodeCaseFoldingTests
{
    [Fact]
    public void UnicodeVersionIsPinned()
    {
        Assert.Equal(
            "16.0.0",
            UnicodeCaseFolding.UnicodeVersion);
    }

    [Theory]
    [InlineData("MAIN.PY", "main.py")]
    [InlineData("Stra\u00DFe", "strasse")]
    [InlineData("STRA\u1E9EE", "strasse")]
    [InlineData("\u03A3", "\u03C3")]
    [InlineData("\u03C2", "\u03C3")]
    [InlineData("\uFB01le.py", "file.py")]
    [InlineData("\u0130", "i\u0307")]
    [InlineData("\u0131", "\u0131")]
    [InlineData("\u212A", "k")]
    [InlineData("\u017F", "s")]
    [InlineData("\U00010400", "\U00010428")]
    [InlineData("\u1C89", "\u1C8A")]
    [InlineData("123_-.", "123_-.")]
    [InlineData("", "")]
    public void FullCaseFoldingProducesExpectedValue(
        string input,
        string expected)
    {
        Assert.Equal(
            expected,
            UnicodeCaseFolding.Fold(input));
    }

    [Fact]
    public void InvalidUnicodeIsRejected()
    {
        var invalid = new string('\uD800', 1);

        Assert.Throws<ArgumentException>(() =>
            UnicodeCaseFolding.Fold(invalid));
    }

    [Fact]
    public void FoldingIsIdempotent()
    {
        const string input =
            "Stra\u00DFe_\u03A3_\uFB01";

        var folded =
            UnicodeCaseFolding.Fold(input);

        Assert.Equal(
            folded,
            UnicodeCaseFolding.Fold(folded));
    }

    [Fact]
    public void FoldingDoesNotRemoveAccents()
    {
        Assert.NotEqual(
            UnicodeCaseFolding.Fold("Cafe"),
            UnicodeCaseFolding.Fold("Caf\u00E9"));
    }

    [Fact]
    public void DefaultFoldingDoesNotUseTurkicMapping()
    {
        Assert.Equal(
            "i",
            UnicodeCaseFolding.Fold("I"));

        Assert.NotEqual(
            UnicodeCaseFolding.Fold("I"),
            UnicodeCaseFolding.Fold("\u0131"));
    }
}