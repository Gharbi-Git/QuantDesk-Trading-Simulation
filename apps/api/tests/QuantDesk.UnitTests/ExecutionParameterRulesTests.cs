using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ExecutionParameterRulesTests
{
    [Fact]
    public void OmittedParametersDefaultToEmptyObject()
    {
        Assert.Equal(
            "{}",
            ExecutionParameterRules.Validate(null));
    }

    [Fact]
    public void EmptyObjectIsAccepted()
    {
        Assert.Equal(
            "{}",
            ExecutionParameterRules.Validate("{}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("\"text\"")]
    [InlineData("{")]
    [InlineData("{\"x\":}")]
    [InlineData("{\"x\":1,}")]
    [InlineData("{\"x\":[1,]}")]
    [InlineData("{\"x\":01}")]
    [InlineData("{}{}")]
    [InlineData("{/*comment*/}")]
    public void InvalidParameterDocumentsAreRejected(
        string json)
    {
        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void StructuredParametersArePreserved()
    {
        const string json = """
            {
              "symbol": "AAPL",
              "volatility": 0.25,
              "iterations": 100000,
              "enabled": true,
              "optional": null,
              "levels": [0.95, 0.99],
              "model": {
                "type": "MonteCarlo"
              }
            }
            """;

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("-0.0")]
    [InlineData("0.1")]
    [InlineData("0.10")]
    [InlineData("100.00")]
    [InlineData("1e2")]
    [InlineData("1.25e-6")]
    [InlineData("5e-324")]
    [InlineData("9007199254740991")]
    [InlineData("-9007199254740991")]
    public void ValidQecNumbersAreAccepted(
        string token)
    {
        var json = "{\"value\":" + token + "}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData("9007199254740992")]
    [InlineData("-9007199254740993")]
    [InlineData("9.007199254740993e15")]
    [InlineData("9007199254740991.1")]
    [InlineData("0.10000000000000001")]
    [InlineData("1e-400")]
    [InlineData("1e400")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void InvalidQecNumbersAreRejected(
        string token)
    {
        var json = "{\"value\":" + token + "}";

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void ExcessiveNumericTokenLengthIsRejected()
    {
        var token =
            "0." + new string('0', 127) + "1";

        var json = "{\"value\":" + token + "}";

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void ExactDecimalStringsArePreserved()
    {
        const string json =
            "{\"value\":\"9007199254740993.00001\"}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData("{\"x\":1,\"x\":2}")]
    [InlineData("{\"x\":1,\"\\u0078\":2}")]
    [InlineData("{\"outer\":{\"x\":1,\"x\":2}}")]
    [InlineData("{\"a\":[{\"x\":1,\"x\":2}]}")]
    public void DuplicateKeysAreRejected(
        string json)
    {
        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void DifferentObjectsMayUseSamePropertyName()
    {
        const string json =
            "{\"a\":{\"x\":1},\"b\":{\"x\":2}}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void ParameterKeysAreCaseSensitive()
    {
        const string json =
            "{\"price\":10,\"PRICE\":20}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData("{\"x\":\"\\ud800\"}")]
    [InlineData("{\"x\":\"\\udfff\"}")]
    [InlineData("{\"\\udfff\":1}")]
    [InlineData("{\"x\":\"\\ud800\\u0041\"}")]
    [InlineData("{\"x\":\"\\ud800\\ud800\"}")]
    public void InvalidEscapedUnicodeIsRejected(
        string json)
    {
        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void InvalidRawUnicodeIsRejected()
    {
        var json =
            "{\"x\":\"" + '\uD800' + "\"}";

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void ValidEscapedSurrogatePairIsAccepted()
    {
        const string json =
            "{\"symbol\":\"\\ud83d\\udc0d\"}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void UnicodeStringsAreNotNormalized()
    {
        const string json =
            "{\"x\":\"e\\u0301\",\"y\":\"\u00E9\"}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void EscapedControlCharactersAreSupported()
    {
        const string json =
            "{\"x\":\"\\u0000\\n\\t\"}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void EmptyPropertyNameIsSupported()
    {
        const string json = "{\"\":1}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void MaximumPropertyNameSizeIsAccepted()
    {
        var key = new string('\u00E9', 64);

        var json = "{\"" + key + "\":1}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void OversizedPropertyNameIsRejected()
    {
        var key = new string('\u00E9', 65);

        var json = "{\"" + key + "\":1}";

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void MaximumStringSizeIsAccepted()
    {
        var value = new string('\u00E9', 4096);

        var json = "{\"x\":\"" + value + "\"}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void OversizedStringIsRejected()
    {
        var value = new string('\u00E9', 4097);

        var json = "{\"x\":\"" + value + "\"}";

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void ObjectPropertyCountIsBounded(
        int count,
        bool valid)
    {
        var properties = Enumerable.Range(0, count)
            .ToDictionary(
                index => $"key-{index}",
                _ => 1);

        var json = JsonSerializer.Serialize(
            properties);

        AssertValidity(json, valid);
    }

    [Theory]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void ArrayElementCountIsBounded(
        int count,
        bool valid)
    {
        var values = Enumerable.Repeat(1, count);

        var json =
            "{\"x\":" +
            JsonSerializer.Serialize(values) +
            "}";

        AssertValidity(json, valid);
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void ScalarDepthIsBounded(
        int arrayCount,
        bool valid)
    {
        var json =
            "{\"x\":" +
            new string('[', arrayCount) +
            "0" +
            new string(']', arrayCount) +
            "}";

        AssertValidity(json, valid);
    }

    [Fact]
    public void EmptyContainerAtMaximumDepthIsAccepted()
    {
        var json =
            "{\"x\":" +
            new string('[', 16) +
            new string(']', 16) +
            "}";

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Theory]
    [InlineData(126, true)]
    [InlineData(127, false)]
    public void TotalValueNodeCountIsBounded(
        int lastArrayLength,
        bool valid)
    {
        var parameters = Enumerable.Range(0, 16)
            .ToDictionary(
                index => $"array-{index}",
                index => Enumerable.Repeat(
                    0,
                    index == 15
                        ? lastArrayLength
                        : 127)
                    .ToArray());

        var json = JsonSerializer.Serialize(
            parameters);

        // Root: 1 node
        // Arrays: 16 nodes
        // First 15 arrays: 15 * 127 values
        // Last array: 126 or 127 values

        AssertValidity(json, valid);
    }

    [Fact]
    public void RawDocumentAtMaximumSizeIsAccepted()
    {
        var json =
            "{}" +
            new string(
                ' ',
                ExecutionParameterRules.MaxDocumentBytes - 2);

        Assert.Equal(
            json,
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void ExcessiveRawDocumentSizeIsRejected()
    {
        var json =
            "{}" +
            new string(
                ' ',
                ExecutionParameterRules.MaxDocumentBytes);

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    [Fact]
    public void CompactNumericExpansionCannotBypassSizeLimit()
    {
        var strings = Enumerable.Range(0, 8)
            .Select(index =>
                "\"" + new string(
                    'a',
                    index == 7 ? 7900 : 8192) + "\"");

        var numbers = Enumerable.Repeat(
            "1e15",
            30);

        var json =
            "{\"x\":[" +
            string.Join(",", strings.Concat(numbers)) +
            "]}";

        Assert.True(
            json.Length <
            ExecutionParameterRules.MaxDocumentBytes);

        Assert.Throws<ArgumentException>(() =>
            ExecutionParameterRules.Validate(json));
    }

    private static void AssertValidity(
        string json,
        bool valid)
    {
        if (valid)
        {
            Assert.Equal(
                json,
                ExecutionParameterRules.Validate(json));
        }
        else
        {
            Assert.Throws<ArgumentException>(() =>
                ExecutionParameterRules.Validate(json));
        }
    }
}