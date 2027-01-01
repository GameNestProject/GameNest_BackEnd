using GameNest_BackEnd.Models;

namespace GameNest_BackEnd.DTOs;

/// <summary>What everyone sees about a user with a public profile. <c>Library</c> is null when the library is private.</summary>
public record PublicProfileResponse(int Id, string Username, string? AvatarUrl, GameRatingResponse Reviews, LibraryStatsResponse? Library);

/// <summary><c>ByStatus</c> has every library status as a key, including those with 0 games.</summary>
public record LibraryStatsResponse(int Total, IReadOnlyDictionary<string, int> ByStatus);

public record GameSummaryResponse(int Id, string Title, string CoverUrl)
{
    public static GameSummaryResponse From(Game g) => new(g.Id, g.Title, g.CoverUrl);
}

/// <summary>Leaves out the purchased flag: it is only for the owner.</summary>
public record PublicLibraryItemResponse(string Status, GameSummaryResponse Game);

public record ProfileReviewResponse(int Id, int Rating, string Text, DateTime CreatedAt, DateTime UpdatedAt, GameSummaryResponse Game)
{
    /// <summary>Requires <see cref="Review.Game"/> to be loaded.</summary>
    public static ProfileReviewResponse From(Review r) =>
        new(r.Id, r.Rating, r.Text, r.CreatedAt, r.UpdatedAt, GameSummaryResponse.From(r.Game));
}

/// <summary><c>Total</c> counts the reviews over all pages.</summary>
public record ProfileReviewPageResponse(IReadOnlyList<ProfileReviewResponse> Items, int Page, int PageSize, int Total);
