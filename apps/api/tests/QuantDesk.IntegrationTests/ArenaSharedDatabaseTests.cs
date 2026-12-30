using Npgsql;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class ArenaSharedDatabaseTests
{
    [Theory]
    [InlineData("127.0.0.1", "quantdesk", true)]
    [InlineData("postgres", "quantdesk", true)]
    [InlineData("127.0.0.1", "quantdesk_test", false)]
    [InlineData("remote.example", "quantdesk", false)]
    public void Shared_target_is_explicitly_bounded(string host, string database, bool expected)
    {
        var settings = new NpgsqlConnectionStringBuilder { Host=host, Database=database, Username="test" };
        Assert.Equal(expected, ArenaSharedSchema.IsSharedDatabase(settings));
        if (expected)
        {
            Assert.Throws<InvalidOperationException>(() => new ArenaMatchRepository(settings.ConnectionString));
            Assert.NotNull(new ArenaMatchRepository(settings.ConnectionString, allowSharedLobby:true));
        }
    }
}
