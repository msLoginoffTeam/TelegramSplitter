using System.Net;
using BudgetSplitter.App.Authentication;
using BudgetSplitter.App.IntegrationTests.Infrastructure;
using BudgetSplitter.Tests.Shared;
using Microsoft.AspNetCore.Hosting;

namespace BudgetSplitter.App.IntegrationTests.Users;

public sealed class BackupTests(PostgreSqlFixture db) : IntegrationTestBase(db)
{
    private const string Url = "/api/backups";

    [Fact]
    public async Task OnlySignedOwnerCanRequestOneBackupAtATime()
    {
        using var dir = new TemporaryDirectory();
        using var factory = new IntegrationTestWebApplicationFactory(Database);
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Backup:Queue", dir.Path));
        using var client = configured.CreateClient();
        async Task<HttpStatusCode> Send(long? id)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url);
            if (id.HasValue)
                request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName,
                    TelegramInitDataBuilder.Create(id.Value, username: id == 220082990 ? "renamed" : "msloginoff"));
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await Send(null));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(220082991));
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.Equal(HttpStatusCode.Accepted, await Send(220082990));
        Assert.True(File.Exists(Path.Combine(dir.Path, "pending")));
        Assert.Equal(HttpStatusCode.Conflict, await Send(220082990));
        Assert.Single(Directory.GetFiles(dir.Path));
        File.Move(Path.Combine(dir.Path, "pending"), Path.Combine(dir.Path, "done"));
        Assert.Equal(HttpStatusCode.OK, await SendStatus(client, 220082990));
        Assert.Equal(HttpStatusCode.Forbidden, await SendStatus(client, 2));
    }

    private static async Task<HttpStatusCode> SendStatus(HttpClient client, long id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName, TelegramInitDataBuilder.Create(id));
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
