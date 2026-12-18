using Dapper;
using VehicleVision.PleasanterTools.AtomFeed.Admin;
using VehicleVision.PleasanterTools.AtomFeed.Data;
using VehicleVision.PleasanterTools.AtomFeed.Feeds;
using VehicleVision.PleasanterTools.AtomFeed.Security;
using SecretProtector = VehicleVision.PleasanterTools.Core.Security.SecretProtector;

namespace VehicleVision.PleasanterTools.AtomFeed.Core.Tests;

/// <summary>フィードの最後の取得結果の保管（4 種の RDBMS）。監査ログは Core.Data のストアになり、Core のテストが見る。</summary>
[Collection(TestDatabases.CollectionName)]
public sealed class AuditLogAndFeedFetchStoreTests : IDisposable
{
    private static readonly string TestKey = SecretProtector.GenerateKey();
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 9, 0, 0, TimeSpan.Zero);
    private readonly string _sqlitePath = Path.Combine(Path.GetTempPath(), $"atomfeed-auditfetch-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_sqlitePath);
    }

    private async Task<FeedStore> SetUpAsync(DatabaseProvider provider)
    {
        var connectionString = provider is DatabaseProvider.Sqlite ? $"Data Source={_sqlitePath};Pooling=False" : TestDatabases.ConnectionString(provider)!;
        var factory = new DbConnectionFactory(provider, connectionString);
        TestDatabases.Migrate(provider, connectionString);
        await using (var connection = factory.Create())
        {
            foreach (var table in new[] { "Feeds" })
            {
                await connection.ExecuteAsync(SqlDialect.Format(provider, $"DELETE FROM [{table}]"));
            }
        }

        return new FeedStore(factory, new SecretProtectorAdapter(TestKey));
    }

    [Theory]
    [EnabledDatabases]
    public async Task フィードの最後の取得結果を上書きで残し_一覧が返す(DatabaseProvider provider)
    {
        var feeds = await SetUpAsync(provider);
        var (feed, _) = await feeds.CreateAsync("お知らせ", 123, new FeedMapping(), new Dictionary<string, string>());
        Assert.Null((await feeds.ListAsync()).Single().LastFetch);

        await feeds.RecordFetchAsync(feed.Id, new FeedFetchResult(Now, FeedFetchStatus.Success, null, 42));
        var success = (await feeds.ListAsync()).Single().LastFetch!;
        Assert.Equal(FeedFetchStatus.Success, success.Status);
        Assert.Equal(42, success.EntryCount);
        Assert.Equal(Now, success.At);

        await feeds.RecordFetchAsync(feed.Id, new FeedFetchResult(Now.AddMinutes(5), FeedFetchStatus.Unauthorized, "Pleasanter が HTTP 401 を返しました。\n" + new string('x', 900)));
        var failed = (await feeds.ListAsync()).Single().LastFetch!;
        Assert.Equal(FeedFetchStatus.Unauthorized, failed.Status);
        Assert.Null(failed.EntryCount);
        Assert.DoesNotContain('\n', failed.Message!);
        Assert.Equal(500, failed.Message!.Length);
    }
}
