using GameNest_BackEnd.Data;
using GameNest_BackEnd.Models;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace GameNest_BackEnd.Tests;

public class PublicProfileTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<Game> SeedGameAsync(string? title = null, bool archived = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GameNestDbContext>();
        title ??= "Profile game " + TestHelpers.UniqueSuffix();
        var game = new Game { Title = title, CoverUrl = "https://img.example/c.png", GameTitle = new GameTitle { Title = title }, IsArchived = archived };
        db.Games.Add(game);
        await db.SaveChangesAsync();
        return game;
    }

    private async Task SeedAsync(params object[] entities)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GameNestDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    private async Task<User> UserAsync(bool profile = true, bool library = false)
    {
        var user = await factory.SeedUserAsync();
        var response = await factory.CreateAuthenticatedClient(user.Id)
            .PutAsJsonAsync("/api/Profile/privacy", new { isProfilePublic = profile, isLibraryPublic = library });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return user;
    }

    private static string Url(User user, string path = "") => $"/api/Profile/{user.Username}{path}";

    private async Task<JsonElement> GetAsync(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadJsonAsync();
    }

    private static async Task AssertCodeAsync(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.ReadJsonAsync()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Library_is_private_until_the_owner_opens_it()
    {
        var user = await factory.SeedUserAsync();
        await SeedAsync(new UserGame { UserId = user.Id, GameId = (await SeedGameAsync()).Id });

        Assert.Equal(JsonValueKind.Null, (await GetAsync(Url(user))).GetProperty("library").ValueKind);
        await AssertCodeAsync(HttpStatusCode.Forbidden, "library_private", await factory.CreateClient().GetAsync(Url(user, "/library")));
        // A request that leaves the field out must not open it either.
        var client = factory.CreateAuthenticatedClient(user.Id);
        await client.PutAsJsonAsync("/api/Profile/privacy", new { isProfilePublic = true });
        await AssertCodeAsync(HttpStatusCode.Forbidden, "library_private", await client.GetAsync(Url(user, "/library")));
    }

    [Fact]
    public async Task Private_profiles_look_like_unknown_users()
    {
        var hidden = await UserAsync(profile: false, library: true);
        foreach (var client in new[] { factory.CreateClient(), factory.CreateAuthenticatedClient(hidden.Id) })
            foreach (var path in new[] { "", "/reviews", "/library" })
            {
                await AssertCodeAsync(HttpStatusCode.NotFound, "profile_not_found", await client.GetAsync(Url(hidden, path)));
                await AssertCodeAsync(HttpStatusCode.NotFound, "profile_not_found", await client.GetAsync("/api/Profile/no-such-user" + path));
            }
    }

    [Fact]
    public async Task Profile_has_stats_without_archived_games_or_private_fields()
    {
        var user = await UserAsync(library: true);
        var (first, second, archived) = (await SeedGameAsync(), await SeedGameAsync(), await SeedGameAsync(archived: true));
        await SeedAsync(
            new UserGame { UserId = user.Id, GameId = first.Id, Status = "Playing" },
            new UserGame { UserId = user.Id, GameId = second.Id, Status = "Completed" },
            new UserGame { UserId = user.Id, GameId = archived.Id, Status = "Completed" },
            new Review { UserId = user.Id, GameId = first.Id, Rating = 5 },
            new Review { UserId = user.Id, GameId = second.Id, Rating = 4 },
            new Review { UserId = user.Id, GameId = archived.Id, Rating = 1 });

        var body = await GetAsync(Url(user));

        Assert.Equal(["avatarUrl", "id", "library", "reviews", "username"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(user.Username, body.GetProperty("username").GetString());
        Assert.Equal(2, body.GetProperty("reviews").GetProperty("count").GetInt32());
        Assert.Equal(4.5, body.GetProperty("reviews").GetProperty("average").GetDouble());
        var library = body.GetProperty("library");
        Assert.Equal(2, library.GetProperty("total").GetInt32());
        var byStatus = library.GetProperty("byStatus");
        Assert.Equal(1, byStatus.GetProperty("Playing").GetInt32());
        Assert.Equal(1, byStatus.GetProperty("Completed").GetInt32());
        Assert.Equal(0, byStatus.GetProperty("OnHold").GetInt32());
    }

    [Fact]
    public async Task Empty_profile_has_zero_stats()
    {
        var body = await GetAsync(Url(await UserAsync(library: true)));
        Assert.Equal(0, body.GetProperty("reviews").GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reviews").GetProperty("average").ValueKind);
        Assert.Equal(0, body.GetProperty("library").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Open_library_lists_only_this_users_active_games_by_title()
    {
        var user = await UserAsync(library: true);
        var other = await UserAsync(library: true);
        var s = TestHelpers.UniqueSuffix();
        var (b, a, archived) = (await SeedGameAsync("B " + s), await SeedGameAsync("A " + s), await SeedGameAsync(archived: true));
        await SeedAsync(
            new UserGame { UserId = user.Id, GameId = b.Id, Status = "Dropped", Purchased = true },
            new UserGame { UserId = user.Id, GameId = a.Id, Status = "Playing" },
            new UserGame { UserId = user.Id, GameId = archived.Id },
            new UserGame { UserId = other.Id, GameId = b.Id });

        var items = (await GetAsync(Url(user, "/library"))).EnumerateArray().ToList();

        Assert.Equal(["A " + s, "B " + s], items.Select(i => i.GetProperty("game").GetProperty("title").GetString()!));
        Assert.Equal(["Playing", "Dropped"], items.Select(i => i.GetProperty("status").GetString()!));
        Assert.All(items, i => Assert.False(i.TryGetProperty("purchased", out _)));
    }

    [Fact]
    public async Task Reviews_are_paged_newest_first_without_archived_games()
    {
        var user = await UserAsync();
        var now = DateTime.UtcNow;
        for (var i = 1; i <= 3; i++)
            await SeedAsync(new Review { UserId = user.Id, GameId = (await SeedGameAsync()).Id, Rating = i, Text = "r" + i, UpdatedAt = now.AddMinutes(i) });
        await SeedAsync(new Review { UserId = user.Id, GameId = (await SeedGameAsync(archived: true)).Id, Rating = 5, UpdatedAt = now.AddMinutes(9) });

        var first = await GetAsync(Url(user, "/reviews?pageSize=2"));
        var second = await GetAsync(Url(user, "/reviews?pageSize=2&page=2"));

        static string[] Texts(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("text").GetString()!).ToArray();
        Assert.Equal(["r3", "r2"], Texts(first));
        Assert.Equal(["r1"], Texts(second));
        Assert.Equal(3, first.GetProperty("total").GetInt32());
        Assert.StartsWith("Profile game", first.GetProperty("items")[0].GetProperty("game").GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await factory.CreateClient().GetAsync(Url(user, "/reviews?page=0"))).StatusCode);
    }

    [Fact]
    public async Task Own_profile_and_privacy_routes_still_win_over_usernames()
    {
        var client = factory.CreateAuthenticatedClient((await UserAsync(library: true)).Id);
        var privacy = await (await client.GetAsync("/api/Profile/privacy")).ReadJsonAsync();
        Assert.True(privacy.GetProperty("isLibraryPublic").GetBoolean());
        Assert.True((await (await client.GetAsync("/api/Profile")).ReadJsonAsync()).TryGetProperty("email", out _));
    }
}
