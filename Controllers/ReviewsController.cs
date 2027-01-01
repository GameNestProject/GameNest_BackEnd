using GameNest_BackEnd.Data;
using GameNest_BackEnd.DTOs;
using GameNest_BackEnd.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace GameNest_BackEnd.Controllers;

[ApiController, Authorize]
public class ReviewsController(GameNestDbContext context) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Null for anonymous callers of the public endpoint.</summary>
    private int? CallerId => User.Identity?.IsAuthenticated == true ? UserId : null;

    /// <summary>Reviews of a game, most recently changed first, with the game's overall rating.</summary>
    [AllowAnonymous, HttpGet("api/Games/{gameId:int}/reviews")]
    public async Task<IActionResult> GetForGame(int gameId, [FromQuery] ReviewPageQuery query)
    {
        var ct = HttpContext.RequestAborted;
        if (!await GameExists(gameId, ct)) return GameNotFound();

        var reviews = context.Reviews.AsNoTracking().Where(r => r.GameId == gameId);
        var rating = await reviews.GroupBy(r => r.GameId)
            .Select(g => new { Average = g.Average(r => r.Rating), Count = g.Count() })
            .SingleOrDefaultAsync(ct);
        var items = await reviews.Include(r => r.User)
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .ToListAsync(ct);

        return Ok(new ReviewPageResponse(
            rating is null ? GameRatingResponse.None : GameRatingResponse.From(rating.Average, rating.Count),
            items.Select(r => ReviewResponse.From(r, CallerId)).ToList(),
            query.Page, query.PageSize, rating?.Count ?? 0));
    }

    [HttpGet("api/Games/{gameId:int}/reviews/mine")]
    public async Task<IActionResult> GetMine(int gameId)
    {
        var review = await context.Reviews.AsNoTracking().Include(r => r.User)
            .SingleOrDefaultAsync(r => r.GameId == gameId && r.UserId == UserId, HttpContext.RequestAborted);
        return review is null ? NotFound(new { code = "review_not_found" }) : Ok(ReviewResponse.From(review, UserId));
    }

    /// <summary>Creates or replaces the caller's review of a game.</summary>
    [HttpPut("api/Games/{gameId:int}/reviews/mine")]
    public async Task<IActionResult> SaveMine(int gameId, SaveReviewDto dto)
    {
        var ct = HttpContext.RequestAborted;
        if (!await GameExists(gameId, ct)) return GameNotFound();

        var now = DateTime.UtcNow;
        var review = await context.Reviews.SingleOrDefaultAsync(r => r.GameId == gameId && r.UserId == UserId, ct);
        if (review is null)
        {
            review = new Review { GameId = gameId, UserId = UserId, CreatedAt = now };
            context.Reviews.Add(review);
        }
        review.Rating = dto.Rating!.Value;
        review.Text = GameFields.Text(dto.Text);
        review.UpdatedAt = now;

        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // e.g. a double click: a parallel request created (unique index) or deleted the same review first.
            return Conflict(new { code = "concurrent_update" });
        }

        await context.Entry(review).Reference(r => r.User).LoadAsync(ct);
        return Ok(ReviewResponse.From(review, UserId));
    }

    [HttpDelete("api/Games/{gameId:int}/reviews/mine")]
    public async Task<IActionResult> DeleteMine(int gameId)
    {
        var userId = UserId;
        var deleted = await context.Reviews.Where(r => r.GameId == gameId && r.UserId == userId)
            .ExecuteDeleteAsync(HttpContext.RequestAborted);
        return deleted == 0 ? NotFound(new { code = "review_not_found" }) : NoContent();
    }

    /// <summary>Moderation: removes any user's review.</summary>
    [Authorize(Roles = "Admin"), HttpDelete("api/Reviews/{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var deleted = await context.Reviews.Where(r => r.Id == id).ExecuteDeleteAsync(HttpContext.RequestAborted);
        return deleted == 0 ? NotFound(new { code = "review_not_found" }) : NoContent();
    }

    private Task<bool> GameExists(int id, CancellationToken ct) => context.Games.AnyAsync(g => g.Id == id && !g.IsArchived, ct);

    private NotFoundObjectResult GameNotFound() => NotFound(new { code = "game_not_found" });
}
