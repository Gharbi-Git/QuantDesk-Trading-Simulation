
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchJsonRequestReaderTests
{
    private const int Limit = 64;

    private sealed record Payload(string Value);

    private sealed class SizeFeature
        : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; init; }

        public long? MaxRequestBodySize { get; set; }
    }

    private sealed class CountingStream(byte[] content)
        : MemoryStream(content)
    {
        public int ReadCalls { get; private set; }

        public int TotalBytesRead { get; private set; }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;

            var read =
                await base.ReadAsync(
                    buffer,
                    cancellationToken);

            TotalBytesRead += read;

            return read;
        }
    }

    private sealed class FaultStream(Exception exception)
        : MemoryStream
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromException<int>(
                exception);
        }
    }

    private static DefaultHttpContext CreateContext(
        Stream body,
        long? contentLength = null,
        IHttpMaxRequestBodySizeFeature? feature = null)
    {
        var context = new DefaultHttpContext();

        context.Request.Body = body;

        context.Request.ContentType =
            "application/json";

        context.Request.ContentLength =
            contentLength;

        if (feature is not null)
        {
            context.Features
                .Set<IHttpMaxRequestBodySizeFeature>(
                    feature);
        }

        return context;
    }

    private static byte[] CreateJson(int byteCount)
    {
        const string json = """
            {"Value":"ok"}
            """;

        var padding =
            byteCount -
            Encoding.UTF8.GetByteCount(json);

        return Encoding.UTF8.GetBytes(
            json + new string(' ', padding));
    }

    private static Task<(Payload? Body, IResult? Error)>
        ReadAsync(
            HttpContext context,
            CancellationToken cancellationToken = default)
    {
        return ResearchJsonRequestReader.ReadAsync<Payload>(
            context,
            Limit,
            bytes =>
                JsonSerializer.Deserialize<Payload>(bytes),
            () => Results.BadRequest(),
            () => Results.StatusCode(
                StatusCodes.Status413PayloadTooLarge),
            cancellationToken);
    }

    private static void AssertError(
        IResult? error,
        int expectedStatus)
    {
        Assert.NotNull(error);

        var status =
            Assert.IsAssignableFrom<
                IStatusCodeHttpResult>(error);

        Assert.Equal(
            expectedStatus,
            status.StatusCode);
    }

    // ---------------------------------------------------
    // Exact byte boundary: known and unknown lengths
    // ---------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BodyLimitAppliesToActualReceivedBytes(
        bool knownLength,
        bool oversized)
    {
        var bytes =
            CreateJson(
                oversized
                    ? Limit + 1
                    : Limit);

        using var stream =
            new CountingStream(bytes);

        var feature = new SizeFeature();

        var context =
            CreateContext(
                stream,
                knownLength
                    ? bytes.Length
                    : null,
                feature);

        var result = await ReadAsync(context);

        if (oversized)
        {
            Assert.Null(result.Body);

            AssertError(
                result.Error,
                StatusCodes.Status413PayloadTooLarge);

            if (knownLength)
            {
                Assert.Equal(0, stream.ReadCalls);
            }
            else
            {
                Assert.Equal(
                    Limit + 1,
                    stream.TotalBytesRead);
            }
        }
        else
        {
            Assert.Null(result.Error);

            Assert.Equal(
                new Payload("ok"),
                result.Body);

            Assert.Equal(
                Limit,
                stream.TotalBytesRead);
        }

        if (!oversized || !knownLength)
        {
            Assert.Equal(
                (long)Limit,
                feature.MaxRequestBodySize);
        }
    }

    // ---------------------------------------------------
    // Malformed JSON
    // ---------------------------------------------------

    [Fact]
    public async Task MalformedJsonReturnsInvalidInput()
    {
        using var stream =
            new MemoryStream(
                Encoding.UTF8.GetBytes("{"));

        var context =
            CreateContext(stream);

        var result =
            await ReadAsync(context);

        Assert.Null(result.Body);

        AssertError(
            result.Error,
            StatusCodes.Status400BadRequest);
    }

    // ---------------------------------------------------
    // JSON null remains the mapper's responsibility
    // ---------------------------------------------------

    [Fact]
    public async Task JsonNullIsReturnedWithoutTransportError()
    {
        using var stream =
            new MemoryStream(
                Encoding.UTF8.GetBytes("null"));

        var result =
            await ReadAsync(
                CreateContext(stream));

        Assert.Null(result.Body);

        Assert.Null(result.Error);
    }

    // ---------------------------------------------------
    // Stricter server limits
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StricterServerLimitIsNeverIncreased(
        bool readOnly)
    {
        const int serverLimit = 32;

        var feature =
            new SizeFeature
            {
                IsReadOnly = readOnly,

                MaxRequestBodySize = serverLimit
            };

        using var stream =
            new CountingStream(
                CreateJson(serverLimit + 1));

        var context =
            CreateContext(
                stream,
                feature: feature);

        var result =
            await ReadAsync(context);

        Assert.Null(result.Body);

        AssertError(
            result.Error,
            StatusCodes.Status413PayloadTooLarge);

        Assert.Equal(
            (long)serverLimit,
            feature.MaxRequestBodySize);

        Assert.Equal(
            serverLimit + 1,
            stream.TotalBytesRead);
    }

    // ---------------------------------------------------
    // Declared oversized body rejected before reading
    // ---------------------------------------------------

    [Fact]
    public async Task OversizedContentLengthDoesNotReadBody()
    {
        using var stream =
            new CountingStream(
                CreateJson(32));

        var context =
            CreateContext(
                stream,
                contentLength: Limit + 1);

        var result =
            await ReadAsync(context);

        Assert.Null(result.Body);

        AssertError(
            result.Error,
            StatusCodes.Status413PayloadTooLarge);

        Assert.Equal(0, stream.ReadCalls);
    }

    // ---------------------------------------------------
    // Cancellation
    // ---------------------------------------------------

    [Fact]
    public async Task PreCancelledRequestDoesNotReadBody()
    {
        using var stream =
            new CountingStream(
                CreateJson(32));

        using var cancellation =
            new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => ReadAsync(
                    CreateContext(stream),
                    cancellation.Token));

        Assert.Equal(0, stream.ReadCalls);
    }

    // ---------------------------------------------------
    // Server-generated HTTP 413
    // ---------------------------------------------------

    [Fact]
    public async Task ServerBodyLimitErrorUsesEndpointError()
    {
        using var stream =
            new FaultStream(
                new BadHttpRequestException(
                    "Request body limit exceeded.",
                    StatusCodes.Status413PayloadTooLarge));

        var result =
            await ReadAsync(
                CreateContext(stream));

        Assert.Null(result.Body);

        AssertError(
            result.Error,
            StatusCodes.Status413PayloadTooLarge);
    }

    // ---------------------------------------------------
    // Unexpected infrastructure failures
    // ---------------------------------------------------

    [Fact]
    public async Task UnexpectedReadFailureIsNotInvalidJson()
    {
        var failure =
            new IOException(
                "Unexpected transport failure.");

        using var stream =
            new FaultStream(failure);

        var exception =
            await Assert.ThrowsAsync<IOException>(
                () => ReadAsync(
                    CreateContext(stream)));

        Assert.Same(failure, exception);
    }
}
