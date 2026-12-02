
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace QuantDesk.Api.Research;

/// <summary>
/// Shared bounded UTF-8 JSON request reader for
/// Research Studio mutation endpoints.
/// </summary>
public static class ResearchJsonRequestReader
{
    private const int BufferSize = 8192;

    public delegate T? JsonDeserializer<T>(
        ReadOnlySpan<byte> json)
        where T : class;

    public static async Task<(T? Body, IResult? Error)>
        ReadAsync<T>(
            HttpContext context,
            int maximumRequestBodyBytes,
            JsonDeserializer<T> deserialize,
            Func<IResult> invalidInput,
            Func<IResult> requestTooLarge,
            CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(deserialize);
        ArgumentNullException.ThrowIfNull(invalidInput);
        ArgumentNullException.ThrowIfNull(requestTooLarge);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            maximumRequestBodyBytes);

        cancellationToken.ThrowIfCancellationRequested();

        var request = context.Request;

        var sizeFeature =
            context.Features
                .Get<IHttpMaxRequestBodySizeFeature>();

        // Never increase an existing server limit.

        long effectiveLimit = maximumRequestBodyBytes;

        if (sizeFeature?.MaxRequestBodySize
            is long serverLimit)
        {
            effectiveLimit =
                Math.Min(effectiveLimit, serverLimit);
        }

        // Reject a known oversized body before reading.

        if (request.ContentLength > effectiveLimit)
        {
            return (null, requestTooLarge());
        }

        // Apply the endpoint limit to the server
        // feature whenever it remains writable.

        if (sizeFeature is not null &&
            !sizeFeature.IsReadOnly &&
            (
                sizeFeature.MaxRequestBodySize is null ||
                sizeFeature.MaxRequestBodySize > effectiveLimit
            ))
        {
            sizeFeature.MaxRequestBodySize =
                effectiveLimit;
        }

        try
        {
            using var stream = new MemoryStream();

            var buffer = new byte[BufferSize];

            while (true)
            {
                cancellationToken
                    .ThrowIfCancellationRequested();

                var remaining =
                    effectiveLimit - stream.Length;

                // Read at most the remaining capacity
                // plus one byte to detect overflow.

                var bytesToRead =
                    (int)Math.Min(
                        buffer.Length,
                        remaining + 1);

                var bytesRead =
                    await request.Body.ReadAsync(
                        buffer.AsMemory(0, bytesToRead),
                        cancellationToken);

                if (bytesRead == 0)
                {
                    break;
                }

                if (bytesRead > remaining)
                {
                    return (null, requestTooLarge());
                }

                stream.Write(
                    buffer,
                    0,
                    bytesRead);
            }

            cancellationToken
                .ThrowIfCancellationRequested();

            // Deserialize directly from the occupied
            // portion of the memory stream buffer.
            //
            // Avoid allocating another complete
            // request body using ToArray().

            var body =
                deserialize(
                    stream.GetBuffer().AsSpan(
                        0,
                        checked((int)stream.Length)));

            return (body, null);
        }
        catch (JsonException)
        {
            return (null, invalidInput());
        }
        catch (BadHttpRequestException exception)
            when (
                exception.StatusCode ==
                    StatusCodes.Status413PayloadTooLarge)
        {
            return (null, requestTooLarge());
        }
    }
}
