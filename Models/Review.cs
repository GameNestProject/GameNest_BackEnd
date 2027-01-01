namespace GameNest_BackEnd.Models;

/// <summary>A user's rating of a catalog game with an optional text. One per user and game.</summary>
public class Review
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public int GameId { get; set; }

    /// <summary>1 to 5 stars.</summary>
    public int Rating { get; set; }

    /// <summary>Empty when the user only rated the game.</summary>
    public string Text { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;

    public Game Game { get; set; } = null!;
}
