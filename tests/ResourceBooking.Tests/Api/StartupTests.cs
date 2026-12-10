using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using ResourceBooking.Data;
using ResourceBooking.Tests.Infrastructure;

namespace ResourceBooking.Tests.Api;

public class StartupTests(DbFixture fixture)
{
    [Fact]
    public async Task Starting_the_app_on_a_new_database_migrates_and_seeds_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateUnmigratedDatabaseAsync();
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(host => host.UseSetting("ConnectionStrings:Db", connectionString));

        var response = await factory.CreateClient().GetAsync("/healthz", ct);

        response.EnsureSuccessStatusCode();
        await using var db = DbFixture.CreateDb(connectionString);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
        Assert.Equal(3, await db.Users.CountAsync(ct));
        Assert.True(await db.Users.AnyAsync(u => u.Id == Seed.SamId, ct));
    }

    // The deploy job compares "build" with the commit it built; a docker build without --build-arg sets BUILD_SHA to "".
    [Theory]
    [InlineData("abc123", "abc123")]
    [InlineData("", null)]
    public async Task Healthz_reports_the_build_without_sign_in(string buildSha, string? expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await ApiFactory.CreateAsync(fixture, settings: new Dictionary<string, string> { ["BUILD_SHA"] = buildSha });

        var body = await GetHealthAsync(api, ct);

        Assert.Equal("ok", body.GetProperty("status").GetString());
        var build = body.GetProperty("build");
        Assert.Equal(expected is null ? JsonValueKind.Null : JsonValueKind.String, build.ValueKind);
        Assert.Equal(expected, build.GetString());
    }

    [Fact]
    public async Task Healthz_reports_a_null_build_when_none_is_set()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await ApiFactory.CreateAsync(fixture);

        var body = await GetHealthAsync(api, ct);

        Assert.Equal("ok", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("build").ValueKind);
    }

    private static async Task<JsonElement> GetHealthAsync(ApiFactory api, CancellationToken ct)
    {
        // A fresh client with no cookies: the deploy job's curl is not signed in.
        var response = await api.Client().GetAsync("/healthz", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
