
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

internal sealed class M03ResearchHttpTestFactory(
    string connectionString)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration(
            (_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:QuantDesk"] =
                            connectionString,

                        ["Keycloak:Authority"] =
                            "http://127.0.0.1:8180/realms/quantdesk",

                        ["Keycloak:ClientId"] =
                            "quantdesk-bff",

                        ["Keycloak:ClientSecret"] =
                            "test-only-placeholder"
                    });
            });

        builder.ConfigureTestServices(services =>
        {
            // Remove the application's original
            // DbContext and its options configuration.

            services.RemoveAll<
                DbContextOptions<QuantDeskDbContext>>();

            services.RemoveAll<
                IDbContextOptionsConfiguration<
                    QuantDeskDbContext>>();

            services.RemoveAll<QuantDeskDbContext>();

            services.AddDbContext<QuantDeskDbContext>(
                options =>
                    options.UseNpgsql(connectionString));

            // Replace authentication only.
            //
            // Authorization policies and antiforgery
            // validation remain unchanged.

            services.AddAuthentication()
                .AddScheme<
                    AuthenticationSchemeOptions,
                    M03TestAuthenticationHandler>(
                        "M03TestAuth",
                        _ => { });

            services.PostConfigure<AuthenticationOptions>(
                options =>
                {
                    options.DefaultScheme =
                        "M03TestAuth";

                    options.DefaultAuthenticateScheme =
                        "M03TestAuth";

                    options.DefaultChallengeScheme =
                        "M03TestAuth";

                    options.DefaultForbidScheme =
                        "M03TestAuth";
                });
        });
    }
}

internal sealed class M03TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(
        options,
        logger,
        encoder)
{
    protected override Task<AuthenticateResult>
        HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(
                "X-M03-Test-Role",
                out var roleHeader))
        {
            return Task.FromResult(
                AuthenticateResult.NoResult());
        }

        var roles = roleHeader.ToString().Split(
            ',',
            StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries);

        var claims = new List<Claim>();

        foreach (var role in roles)
        {
            claims.Add(
                new Claim(ClaimTypes.Role, role));
        }

        var identityValue = "m03-test-missing-user";

        if (Request.Headers.TryGetValue(
                "X-M03-Test-User",
                out var userHeader))
        {
            identityValue = userHeader.ToString();

            claims.Add(
                new Claim(
                    "quantdesk_user_id",
                    identityValue));
        }

        // A stable, distinct identity is necessary
        // for genuine antiforgery token binding.

        claims.Add(
            new Claim(
                ClaimTypes.NameIdentifier,
                identityValue));

        claims.Add(
            new Claim(
                ClaimTypes.Name,
                $"M03 HTTP Test {identityValue}"));

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                claims,
                Scheme.Name));

        var ticket = new AuthenticationTicket(
            principal,
            Scheme.Name);

        return Task.FromResult(
            AuthenticateResult.Success(ticket));
    }
}

internal sealed class M03ResearchHttpFixture
    : IAsyncDisposable
{
    public const string ProjectsPath =
        "/api/research/projects";

    private readonly M03ResearchHttpTestFactory _factory;

    private bool _seeded;

    public Guid OwnerId { get; } =
        Guid.NewGuid();

    public Guid OtherOwnerId { get; } =
        Guid.NewGuid();

    private M03ResearchHttpFixture(
        string connectionString)
    {
        _factory =
            new M03ResearchHttpTestFactory(
                connectionString);
    }

    public static async Task<M03ResearchHttpFixture>
        CreateAsync()
    {
        // Reuse the database guard established
        // during Phase 4.3.

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        var connectionString =
            database.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "Missing M03 test connection string.");

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var fixture =
            new M03ResearchHttpFixture(
                connectionString);

        try
        {
            await fixture.SeedAsync();

            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();

            throw;
        }
    }

    private static Utilisateur CreateUser(
        Guid id)
    {
        var tag = id.ToString("N");

        var user = new Utilisateur
        {
            Id = id,

            KeycloakSubject =
                $"m03-http-{tag}",

            Username =
                $"m03_http_{tag}",

            Email =
                $"m03_http_{tag}@example.invalid",

            CreatedAtUtc =
                DateTime.UtcNow
        };

        user.UpdateDisplayName(
            "M03 HTTP Test User");

        return user;
    }

    private async Task SeedAsync()
    {
        await using var scope =
            _factory.Services.CreateAsyncScope();

        var database =
            scope.ServiceProvider
                .GetRequiredService<
                    QuantDeskDbContext>();

        // Verify the actual test application's
        // database BEFORE inserting any data.

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        database.Utilisateurs.AddRange(
            CreateUser(OwnerId),
            CreateUser(OtherOwnerId));

        await database.SaveChangesAsync();

        _seeded = true;
    }

    public HttpClient CreateClient(
        string? role,
        string? userClaim)
    {
        var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress =
                    new Uri("https://localhost"),

                AllowAutoRedirect = false,

                HandleCookies = true
            });

        if (role is not null)
        {
            client.DefaultRequestHeaders.Add(
                "X-M03-Test-Role",
                role);
        }

        if (userClaim is not null)
        {
            client.DefaultRequestHeaders.Add(
                "X-M03-Test-User",
                userClaim);
        }

        return client;
    }

    public HttpClient CreateOwnerClient()
    {
        return CreateClient(
            "PLAYER",
            OwnerId.ToString("D"));
    }

    public HttpClient CreateOtherOwnerClient()
    {
        return CreateClient(
            "PLAYER",
            OtherOwnerId.ToString("D"));
    }

    public static string ProjectPath(
        Guid id)
    {
        return $"{ProjectsPath}/{id:D}";
    }

    public static async Task<string> GetCsrfTokenAsync(
        HttpClient client)
    {
        using var response = await client.GetAsync(
            "/api/auth/csrf");

        Assert.Equal(
            System.Net.HttpStatusCode.OK,
            response.StatusCode);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var token = document.RootElement
            .GetProperty("csrfToken")
            .GetString();

        Assert.False(
            string.IsNullOrWhiteSpace(token));

        return token!;
    }

    public static async Task<HttpResponseMessage>
        SendAsync(
            HttpClient client,
            HttpMethod method,
            string path,
            string? json = null,
            string? csrfToken = null)
    {
        using var request =
            new HttpRequestMessage(method, path);

        if (json is not null)
        {
            request.Content = new StringContent(
                json,
                Encoding.UTF8,
                "application/json");
        }

        if (csrfToken is not null)
        {
            request.Headers.Add(
                "X-CSRF-TOKEN",
                csrfToken);
        }

        return await client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_seeded)
            {
                return;
            }

            await using var database =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            await using var transaction =
                await database.Database
                    .BeginTransactionAsync();
            // Remove project-owned configuration and dataset
// references before deleting their parent projects.
//
// Cleanup remains restricted to this fixture's
// two randomly generated owner identifiers.

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM run_configurations
            WHERE project_id IN (
                SELECT id
                FROM research_projects
                WHERE owner_user_id IN ({OwnerId}, {OtherOwnerId})
            )
            """);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM dataset_attachments
            WHERE project_id IN (
                SELECT id
                FROM research_projects
                WHERE owner_user_id IN ({OwnerId}, {OtherOwnerId})
            )
            """);

            // Blueprint projects now contain immutable
            // source archives and workspace revisions.
            //
            // Cleanup is restricted to this fixture's
            // two randomly generated owner IDs.
            //
            // Restrictive foreign keys require cleanup
            // in the correct dependency order.

            // Step 1:
            // Clear current revision pointers.

            await database.Database
                .ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE research_projects
                    SET current_revision_id = NULL,
                        current_revision_number = 0
                    WHERE owner_user_id = {OwnerId}
                       OR owner_user_id = {OtherOwnerId}
                    """);

            // Step 2:
            // Delete workspace revisions.

            await database.Database
                .ExecuteSqlInterpolatedAsync(
                    $"""
                    DELETE FROM workspace_revisions
                    WHERE project_id IN (
                        SELECT id
                        FROM research_projects
                        WHERE owner_user_id = {OwnerId}
                           OR owner_user_id = {OtherOwnerId}
                    )
                    """);

            // Step 3:
            // Delete immutable source archives.

            await database.Database
                .ExecuteSqlInterpolatedAsync(
                    $"""
                    DELETE FROM source_archives
                    WHERE project_id IN (
                        SELECT id
                        FROM research_projects
                        WHERE owner_user_id = {OwnerId}
                           OR owner_user_id = {OtherOwnerId}
                    )
                    """);

            // Step 4:
            // Delete research projects, including
            // projects that were soft-deleted.

            await database.Database
                .ExecuteSqlInterpolatedAsync(
                    $"""
                    DELETE FROM research_projects
                    WHERE owner_user_id = {OwnerId}
                       OR owner_user_id = {OtherOwnerId}
                    """);

            // Step 5:
            // Delete the fixture's test users.

            await database.Database
                .ExecuteSqlInterpolatedAsync(
                    $"""
                    DELETE FROM utilisateurs
                    WHERE id = {OwnerId}
                       OR id = {OtherOwnerId}
                    """);

            // Step 6:
            // Commit the complete cleanup transaction.

            await transaction.CommitAsync();

            Assert.False(
                await database.ResearchProjects
                    .AnyAsync(
                        project =>
                            project.OwnerUserId == OwnerId ||
                            project.OwnerUserId == OtherOwnerId));

            Assert.False(
                await database.Utilisateurs
                    .AnyAsync(
                        user =>
                            user.Id == OwnerId ||
                            user.Id == OtherOwnerId));

            _seeded = false;
        }
        finally
        {
            await _factory.DisposeAsync();
        }
    }
}
