using System.Net;
using System.Net.Http.Headers;
using QuantDesk.Api.Auth;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class UserAvatarHttpTests
{
    internal static byte[] Sample => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGPgUbL4DwACCgFmeGgpMwAAAABJRU5ErkJggg==");

    [Fact]
    public void Static_png_validation_rejects_corruption_trailing_data_and_oversized_payload()
    {
        Assert.True(UserAvatarEndpoints.IsSafePng(Sample));
        Assert.False(UserAvatarEndpoints.IsSafePng("<svg/>"u8));
        var corrupt = Sample; corrupt[32] ^= 1;
        Assert.False(UserAvatarEndpoints.IsSafePng(corrupt));
        Assert.False(UserAvatarEndpoints.IsSafePng([.. Sample, 0]));
        Assert.False(UserAvatarEndpoints.IsSafePng(new byte[UserAvatarEndpoints.MaxBytes + 1]));
    }

    [Fact]
    public async Task Anonymous_photo_and_unprotected_mutations_are_rejected_before_database_access()
    {
        using var factory = new AuthorizationTestFactory();
        using var client = factory.CreateClient();
        using var get = await client.GetAsync("/api/me/avatar");
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        using var content = new ByteArrayContent(Sample);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var put = await client.PutAsync("/api/me/avatar", content);
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        using var delete = await client.DeleteAsync("/api/me/avatar");
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
    }
}
