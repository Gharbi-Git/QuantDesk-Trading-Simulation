using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;

namespace QuantDesk.Api.Auth;

public static class UserAvatarEndpoints
{
    public const int MaxBytes = 384 * 1024;

    public static IEndpointRouteBuilder MapUserAvatarEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/me/avatar").RequireAuthorization();
        group.MapGet("", async Task<IResult> (HttpContext ctx, QuantDeskDbContext db, CancellationToken ct) =>
        {
            if (!Owner(ctx, out var id)) return Results.Unauthorized();
            ctx.Response.Headers.CacheControl = "private, no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
            var png = await db.UserAvatars.AsNoTracking().Where(a => a.UserId == id).Select(a => a.Png).SingleOrDefaultAsync(ct);
            return png is null ? Results.NoContent() : Results.File(png, "image/png");
        });
        group.MapPut("", async Task<IResult> (HttpContext ctx, IAntiforgery csrf, QuantDeskDbContext db, CancellationToken ct) =>
        {
            if (!Owner(ctx, out var id)) return Results.Unauthorized();
            if (!await csrf.IsRequestValidAsync(ctx)) return Results.BadRequest(new { error = "Invalid CSRF token" });
            if (!string.Equals(ctx.Request.ContentType, "image/png", StringComparison.OrdinalIgnoreCase))
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (ctx.Request.ContentLength > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var buffer = new byte[MaxBytes + 1];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(count), ct);
                if (read == 0) break;
                count += read;
            }
            if (count > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var png = buffer[..count];
            if (!IsSafePng(png)) return Results.BadRequest(new { error = "Choose a valid static PNG portrait up to 256 × 256 pixels." });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO user_avatars (user_id, png) VALUES ({id}, {png})
                ON CONFLICT (user_id) DO UPDATE SET png = EXCLUDED.png
                """, ct);
            return Results.NoContent();
        });
        group.MapDelete("", async Task<IResult> (HttpContext ctx, IAntiforgery csrf, QuantDeskDbContext db, CancellationToken ct) =>
        {
            if (!Owner(ctx, out var id)) return Results.Unauthorized();
            if (!await csrf.IsRequestValidAsync(ctx)) return Results.BadRequest(new { error = "Invalid CSRF token" });
            await db.UserAvatars.Where(a => a.UserId == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        return app;
    }

    private static bool Owner(HttpContext ctx, out Guid id) =>
        Guid.TryParse(ctx.User.FindFirst("quantdesk_user_id")?.Value, out id) && id != Guid.Empty;

    // Strict structural subset of static PNG (canvas output). No SVG, animated frames,
    // arbitrary metadata or trailing payload; the browser decodes the bounded raster.
    public static bool IsSafePng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 57 or > MaxBytes || !bytes[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})) return false;
        var offset = 8;
        var header = false;
        var data = false;
        var endedData = false;
        var rowSize = 0;
        var rows = 0;
        using var compressed = new MemoryStream();
        while (offset <= bytes.Length - 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (length > (uint)(bytes.Length - offset - 12)) return false;
            var type = bytes.Slice(offset + 4, 4);
            var payload = bytes.Slice(offset + 8, (int)length);
            if (Crc32(bytes.Slice(offset + 4, 4 + (int)length)) != BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8 + (int)length, 4))) return false;
            offset += 12 + (int)length;
            if (!header)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13) return false;
                var width = BinaryPrimitives.ReadUInt32BigEndian(payload);
                var height = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
                if (width is 0 or > 256 || height is 0 or > 256 || payload[8] != 8 || payload[9] is not (2 or 6) || payload[10] != 0 || payload[11] != 0 || payload[12] != 0) return false;
                rowSize = checked((int)width * (payload[9] == 2 ? 3 : 4) + 1);
                rows = (int)height;
                header = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (endedData) return false;
                data |= length > 0;
                compressed.Write(payload);
            }
            else if (type.SequenceEqual("IEND"u8)) return data && length == 0 && offset == bytes.Length && ValidRaster(compressed, rowSize, rows);
            else
            {
                if (data) endedData = true;
                if (!(type.SequenceEqual("sRGB"u8) && length == 1 || type.SequenceEqual("pHYs"u8) && length == 9 ||
                    type.SequenceEqual("gAMA"u8) && length == 4 || type.SequenceEqual("cHRM"u8) && length == 32)) return false;
            }
        }
        return false;
    }

    private static bool ValidRaster(MemoryStream compressed, int rowSize, int rows)
    {
        try
        {
            compressed.Position = 0;
            using var decoder = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var row = new byte[rowSize];
            for (var i = 0; i < rows; i++)
            {
                decoder.ReadExactly(row);
                if (row[0] > 4) return false;
            }
            return decoder.ReadByte() == -1;
        }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
        }
        return ~crc;
    }
}
