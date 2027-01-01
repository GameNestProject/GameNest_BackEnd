using GameNest_BackEnd.Data;
using GameNest_BackEnd.DTOs;
using GameNest_BackEnd.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace GameNest_BackEnd.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProfileController(GameNestDbContext context) : ControllerBase
{
    private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    [Authorize, HttpGet]
    public async Task<IActionResult> GetProfile() { var u=await context.Users.FindAsync([CurrentUserId], HttpContext.RequestAborted); return u is null ? Unauthorized() : Ok(new { u.Id,u.Username,u.Email,u.Role,u.EmailConfirmed }); }
    [Authorize, HttpPut]
    public async Task<IActionResult> UpdateProfile(UpdateProfileDto dto) { var name=dto.Username.Trim(); if(await context.Users.AnyAsync(u=>u.Id!=CurrentUserId&&u.Username==name)) return Conflict(new { code="username_already_exists" }); var u=await context.Users.FindAsync([CurrentUserId],HttpContext.RequestAborted); if(u is null)return Unauthorized();u.Username=name;await context.SaveChangesAsync();return Ok(new {u.Id,u.Username,u.Email,u.Role,u.EmailConfirmed}); }
    [HttpGet("{username}")]
    public async Task<IActionResult> GetPublicProfile(string username)
    {
        var ct = HttpContext.RequestAborted;
        var user = await FindPublicAsync(username, ct);
        if (user is null) return ProfileNotFound();

        var rating = await PublicReviews(user.Id).GroupBy(r => r.UserId)
            .Select(g => new { Average = g.Average(r => r.Rating), Count = g.Count() })
            .SingleOrDefaultAsync(ct);

        LibraryStatsResponse? library = null;
        if (user.IsLibraryPublic)
        {
            var counts = await PublicLibrary(user.Id).GroupBy(x => x.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
            library = new(counts.Values.Sum(), LibraryStatuses.All.ToDictionary(s => s, s => counts.GetValueOrDefault(s)));
        }

        return Ok(new PublicProfileResponse(user.Id, user.Username, user.AvatarUrl,
            rating is null ? GameRatingResponse.None : GameRatingResponse.From(rating.Average, rating.Count), library));
    }

    /// <summary>A user's reviews, most recently changed first.</summary>
    [HttpGet("{username}/reviews")]
    public async Task<IActionResult> GetPublicReviews(string username, [FromQuery] ReviewPageQuery query)
    {
        var ct = HttpContext.RequestAborted;
        var user = await FindPublicAsync(username, ct);
        if (user is null) return ProfileNotFound();

        var reviews = PublicReviews(user.Id);
        var total = await reviews.CountAsync(ct);
        var items = await reviews.Include(r => r.Game)
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .ToListAsync(ct);
        return Ok(new ProfileReviewPageResponse(items.Select(ProfileReviewResponse.From).ToList(), query.Page, query.PageSize, total));
    }

    /// <summary>A user's library by game title; 403 when the profile is public but the library is not.</summary>
    [HttpGet("{username}/library")]
    public async Task<IActionResult> GetPublicLibrary(string username)
    {
        var ct = HttpContext.RequestAborted;
        var user = await FindPublicAsync(username, ct);
        if (user is null) return ProfileNotFound();
        if (!user.IsLibraryPublic) return StatusCode(StatusCodes.Status403Forbidden, new { code = "library_private" });

        var items = await PublicLibrary(user.Id).Include(x => x.Game)
            .OrderBy(x => x.Game.Title).ThenBy(x => x.GameId).ToListAsync(ct);
        return Ok(items.Select(x => new PublicLibraryItemResponse(x.Status, GameSummaryResponse.From(x.Game))));
    }

    // A private profile looks exactly like one that does not exist, also to its owner.
    private Task<User?> FindPublicAsync(string username, CancellationToken ct) =>
        context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username && u.IsProfilePublic, ct);

    private NotFoundObjectResult ProfileNotFound() => NotFound(new { code = "profile_not_found" });

    // Archived games have no page to link to, so public lists and counts leave them out.
    private IQueryable<Review> PublicReviews(int userId) =>
        context.Reviews.AsNoTracking().Where(r => r.UserId == userId && !r.Game.IsArchived);

    private IQueryable<UserGame> PublicLibrary(int userId) =>
        context.UserGames.AsNoTracking().Where(x => x.UserId == userId && !x.Game.IsArchived);

    [Authorize, HttpGet("privacy")]
    public async Task<IActionResult> GetPrivacy(){var u=await context.Users.AsNoTracking().SingleOrDefaultAsync(u=>u.Id==CurrentUserId);return u is null?Unauthorized():Ok(new {u.IsProfilePublic,u.IsLibraryPublic});}
    [Authorize, HttpPut("privacy")]
    public async Task<IActionResult> UpdatePrivacy(UpdatePrivacyDto dto){var u=await context.Users.FindAsync([CurrentUserId],HttpContext.RequestAborted);if(u is null)return Unauthorized();u.IsProfilePublic=dto.IsProfilePublic;u.IsLibraryPublic=dto.IsLibraryPublic;await context.SaveChangesAsync();return Ok(new {u.IsProfilePublic,u.IsLibraryPublic});}
    [Authorize(Roles="Admin"), HttpGet("admin")]
    public IActionResult AdminTest()=>Ok("Ти маєш роль Admin.");
}
