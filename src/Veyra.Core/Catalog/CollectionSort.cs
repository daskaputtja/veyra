using System.Globalization;
using Veyra.Core.Models;

namespace Veyra.Core.Catalog;

/// <summary>Orders for a library's Collections tab. Silo's endpoint has no sort parameter, so Veyra sorts what it receives.</summary>
public enum CollectionSortMode
{
    /// <summary>The order the server administrator set.</summary>
    Server,
    TitleAscending,
    TitleDescending,
    RecentlyAdded,
    MostTitles,
}

public static class CollectionSort
{
    public static IReadOnlyList<(CollectionSortMode Mode, string Label)> Options { get; } =
    [
        (CollectionSortMode.Server, "Default order"),
        (CollectionSortMode.TitleAscending, "A–Z"),
        (CollectionSortMode.TitleDescending, "Z–A"),
        (CollectionSortMode.RecentlyAdded, "Recently added"),
        (CollectionSortMode.MostTitles, "Most titles"),
    ];

    private static readonly string[] Articles = ["the ", "a ", "an "];

    /// <summary>
    /// Sorts one group's cards. Ties, and collections the server gave no date for, keep their server order;
    /// undated collections go after dated ones when sorting by recently added.
    /// </summary>
    public static IReadOnlyList<LibraryCollectionCard> Apply(
        IReadOnlyList<LibraryCollectionCard> cards,
        CollectionSortMode mode,
        IReadOnlyDictionary<string, DateTimeOffset> addedAt)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(addedAt);
        StringComparer titles = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

        // OrderBy is stable, so equal keys keep the server's order.
        return mode switch
        {
            CollectionSortMode.TitleAscending => [.. cards.OrderBy(c => SortTitle(c.Title), titles)],
            CollectionSortMode.TitleDescending => [.. cards.OrderByDescending(c => SortTitle(c.Title), titles)],
            CollectionSortMode.RecentlyAdded => [.. cards.OrderByDescending(c => addedAt.TryGetValue(c.Id, out DateTimeOffset at) ? at : DateTimeOffset.MinValue)],
            CollectionSortMode.MostTitles => [.. cards.OrderByDescending(c => c.ItemCount)],
            _ => cards,
        };
    }

    /// <summary>The title without a leading article, so "The Godfather Collection" files under G.</summary>
    public static string SortTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        string trimmed = title.TrimStart();
        foreach (string article in Articles)
        {
            if (trimmed.Length > article.Length && trimmed.StartsWith(article, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[article.Length..].TrimStart();
            }
        }

        return trimmed;
    }

    public static CollectionSortMode Parse(string? name) =>
        Enum.TryParse(name, out CollectionSortMode mode) && Enum.IsDefined(mode) ? mode : CollectionSortMode.Server;
}
