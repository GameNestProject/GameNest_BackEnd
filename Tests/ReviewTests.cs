using GameNest_BackEnd.Data;
using GameNest_BackEnd.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace GameNest_BackEnd.Tests;

public class ReviewTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<T> WithDbAsync<T>(Func<GameNestDbContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<GameNestDbContext>());
    }

    private Task<int> SeedGameAsync(bool archived = false) => WithDbAsync(async db =>
    {
        var title = "Reviewed " + TestHelpers.UniqueSuffix();
        var game = new Game { Title = title, GameTitle = new GameTitle { Title = title }, IsArchived = archived };
        db.Games.Add(game);
        await db.SaveChangesAsync();
        return game.Id;
    });

    private static string Url(int gameId) => $"/api/Games/{gameId}/reviews";
    private static string MineUrl(int gameId) => Url(gameId) + "/mine";

    private async Task<(User User, HttpClient Client)> UserAsync(string role = "User")
    {
        var user = await factory.SeedUserAsync(role);
        return (user, factory.CreateAuthenticatedClient(user.Id, role));
    }

    private static async Task<JsonElement> SaveAsync(HttpClient client, int gameId, int rating, string? text = null)
    {
        var response = await client.PutAsJsonAsync(MineUrl(gameId), new { rating, text });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadJsonAsync();
    }

    private static async Task AssertCodeAsync(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.ReadJsonAsync()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Saving_twice_replaces_the_review_and_keeps_one_row()
    {
        var gameId = await SeedGameAsync();
        var (user, client) = await UserAsync();

        var first = await SaveAsync(client, gameId, 2, "  meh  ");
        Assert.Equal("meh", first.GetProperty("text").GetString());
        Assert.Equal(user.Username, first.GetProperty("username").GetString());
        var second = await SaveAsync(client, gameId, 5);

        Assert.Equal(first.GetProperty("id").GetInt32(), second.GetProperty("id").GetInt32());
        var mine = await (await client.GetAsync(MineUrl(gameId))).ReadJsonAsync();
        Assert.Equal(5, mine.GetProperty("rating").GetInt32());
        Assert.Equal("", mine.GetProperty("text").GetString());
        Assert.Equal(1, await WithDbAsync(db => db.Reviews.CountAsync(r => r.GameId == gameId)));
    }

    [Theory]
    [InlineData("""{"rating":0}""")]
    [InlineData("""{"rating":6}""")]
    [InlineData("""{"rating":4.5}""")]
    [InlineData("""{"text":"no rating"}""")]
    public async Task Invalid_ratings_are_rejected(string json)
    {
        var gameId = await SeedGameAsync();
        var (_, client) = await UserAsync();
        var response = await client.PutAsync(MineUrl(gameId), new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.Reviews.CountAsync(r => r.GameId == gameId)));
    }

    [Fact]
    public async Task Text_length_is_limited()
    {
        var gameId = await SeedGameAsync();
        var (_, client) = await UserAsync();
        await SaveAsync(client, gameId, 3, new string('a', 2000));
        var response = await client.PutAsJsonAsync(MineUrl(gameId), new { rating = 3, text = new string('a', 2001) });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_callers_can_read_but_not_write()
    {
        var gameId = await SeedGameAsync();
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(Url(gameId))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(MineUrl(gameId))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(MineUrl(gameId), new { rating = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync(MineUrl(gameId))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync("/api/Reviews/1")).StatusCode);
    }

    [Fact]
    public async Task Archived_and_unknown_games_have_no_reviews()
    {
        var (_, client) = await UserAsync();
        foreach (var gameId in new[] { await SeedGameAsync(archived: true), int.MaxValue })
        {
            await AssertCodeAsync(HttpStatusCode.NotFound, "game_not_found", await client.GetAsync(Url(gameId)));
            await AssertCodeAsync(HttpStatusCode.NotFound, "game_not_found", await client.PutAsJsonAsync(MineUrl(gameId), new { rating = 5 }));
        }
    }

    [Fact]
    public async Task Ratings_are_averaged_in_reviews_and_catalog()
    {
        var gameId = await SeedGameAsync();
        var unratedId = await SeedGameAsync();
        foreach (var rating in new[] { 5, 4, 4 })
            await SaveAsync((await UserAsync()).Client, gameId, rating);
        var client = factory.CreateClient();

        var list = (await (await client.GetAsync("/api/Games")).ReadJsonAsync()).EnumerateArray().ToList();
        JsonElement[] ratings =
        [
            (await (await client.GetAsync(Url(gameId))).ReadJsonAsync()).GetProperty("rating"),
            (await (await client.GetAsync($"/api/Games/{gameId}")).ReadJsonAsync()).GetProperty("rating"),
            list.Single(g => g.GetProperty("id").GetInt32() == gameId).GetProperty("rating")
        ];
        Assert.All(ratings, r =>
        {
            Assert.Equal(4.3, r.GetProperty("average").GetDouble());
            Assert.Equal(3, r.GetProperty("count").GetInt32());
        });

        JsonElement[] unrated =
        [
            (await (await client.GetAsync(Url(unratedId))).ReadJsonAsync()).GetProperty("rating"),
            (await (await client.GetAsync($"/api/Games/{unratedId}")).ReadJsonAsync()).GetProperty("rating"),
            list.Single(g => g.GetProperty("id").GetInt32() == unratedId).GetProperty("rating")
        ];
        Assert.All(unrated, r =>
        {
            Assert.Equal(JsonValueKind.Null, r.GetProperty("average").ValueKind);
            Assert.Equal(0, r.GetProperty("count").GetInt32());
        });
    }

    [Fact]
    public async Task Authors_with_a_private_profile_are_anonymous_to_others()
    {
        var gameId = await SeedGameAsync();
        var (user, client) = await UserAsync();
        await SaveAsync(client, gameId, 4, "secretly good");
        await client.PutAsJsonAsync("/api/Profile/privacy", new { isProfilePublic = false, isLibraryPublic = false });

        foreach (var other in new[] { factory.CreateClient(), (await UserAsync()).Client })
        {
            var response = await other.GetAsync(Url(gameId));
            Assert.DoesNotContain(user.Username, await response.Content.ReadAsStringAsync());
            var seen = Assert.Single((await response.ReadJsonAsync()).GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("username").ValueKind);
            Assert.False(seen.GetProperty("isMine").GetBoolean());
            Assert.Equal("secretly good", seen.GetProperty("text").GetString());
            Assert.False(seen.TryGetProperty("userId", out _));
        }

        var own = Assert.Single((await (await client.GetAsync(Url(gameId))).ReadJsonAsync()).GetProperty("items").EnumerateArray());
        Assert.Equal(user.Username, own.GetProperty("username").GetString());
        Assert.True(own.GetProperty("isMine").GetBoolean());
    }

    [Fact]
    public async Task Reviews_are_paged_with_the_latest_change_first()
    {
        var gameId = await SeedGameAsync();
        var clients = new List<HttpClient>();
        for (var i = 1; i <= 3; i++)
        {
            clients.Add((await UserAsync()).Client);
            await SaveAsync(clients[^1], gameId, i);
        }
        await SaveAsync(clients[0], gameId, 5); // the oldest review was edited last

        var client = factory.CreateClient();
        var first = await (await client.GetAsync(Url(gameId) + "?page=1&pageSize=2")).ReadJsonAsync();
        var second = await (await client.GetAsync(Url(gameId) + "?page=2&pageSize=2")).ReadJsonAsync();

        static int[] Ratings(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("rating").GetInt32()).ToArray();
        Assert.Equal([5, 3], Ratings(first));
        Assert.Equal([2], Ratings(second));
        Assert.Equal(3, second.GetProperty("total").GetInt32());
        foreach (var query in new[] { "?page=0", "?pageSize=0", "?pageSize=51" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(gameId) + query)).StatusCode);
    }

    [Fact]
    public async Task Deleting_removes_only_the_callers_review()
    {
        var gameId = await SeedGameAsync();
        var (_, first) = await UserAsync();
        var (_, second) = await UserAsync();
        await SaveAsync(first, gameId, 1);
        await SaveAsync(second, gameId, 5);

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(MineUrl(gameId))).StatusCode);
        await AssertCodeAsync(HttpStatusCode.NotFound, "review_not_found", await first.DeleteAsync(MineUrl(gameId)));
        await AssertCodeAsync(HttpStatusCode.NotFound, "review_not_found", await first.GetAsync(MineUrl(gameId)));
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync(MineUrl(gameId))).StatusCode);
    }

    [Fact]
    public async Task Only_admins_can_delete_other_users_reviews()
    {
        var gameId = await SeedGameAsync();
        var (_, author) = await UserAsync();
        var id = (await SaveAsync(author, gameId, 1, "spam")).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Forbidden, (await (await UserAsync()).Client.DeleteAsync($"/api/Reviews/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.DeleteAsync($"/api/Reviews/{id}")).StatusCode);
        var (_, admin) = await UserAsync("Admin");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/Reviews/{id}")).StatusCode);
        await AssertCodeAsync(HttpStatusCode.NotFound, "review_not_found", await admin.DeleteAsync($"/api/Reviews/{id}"));
    }
}
