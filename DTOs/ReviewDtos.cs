using System.ComponentModel.DataAnnotations;
using GameNest_BackEnd.Models;

namespace GameNest_BackEnd.DTOs;

/// <summary>The author always comes from the JWT, never from the request.</summary>
public class SaveReviewDto
{
    public const int TextMaxLength = 2000;

    // Nullable so that a missing rating is a validation error instead of 0.
    [Required, Range(1, 5)] public int? Rating { get; set; }
    [StringLength(TextMaxLength)] public string? Text { get; set; }
}

public class ReviewPageQuery
{
    [Range(1, 100_000)] public int Page { get; set; } = 1;
    [Range(1, 50)] public int PageSize { get; set; } = 20;
}

/// <summary>Average is rounded to one decimal; null when nobody has rated the game.</summary>
public record GameRatingResponse(double? Average, int Count)
{
    public static readonly GameRatingResponse None = new(null, 0);

    public static GameRatingResponse From(double average, int count) =>
        new(Math.Round(average, 1, MidpointRounding.AwayFromZero), count);
}

/// <summary><c>Username</c> and <c>AvatarUrl</c> are null when the author's profile is private (unless the author is the caller).</summary>
public record ReviewResponse(
    int Id, int GameId, int Rating, string Text, DateTime CreatedAt, DateTime UpdatedAt,
    string? Username, string? AvatarUrl, bool IsMine)
{
    /// <summary>Requires <see cref="Review.User"/> to be loaded.</summary>
    public static ReviewResponse From(Review r, int? callerId)
    {
        var isMine = r.UserId == callerId;
        var showAuthor = isMine || r.User.IsProfilePublic;
        return new(r.Id, r.GameId, r.Rating, r.Text, r.CreatedAt, r.UpdatedAt,
            showAuthor ? r.User.Username : null, showAuthor ? r.User.AvatarUrl : null, isMine);
    }
}

/// <summary><c>Total</c> counts the reviews over all pages.</summary>
public record ReviewPageResponse(GameRatingResponse Rating, IReadOnlyList<ReviewResponse> Items, int Page, int PageSize, int Total);
