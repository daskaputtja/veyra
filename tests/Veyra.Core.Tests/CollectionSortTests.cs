using Veyra.Core.Catalog;
using Veyra.Core.Models;
using Xunit;

namespace Veyra.Core.Tests;

public class CollectionSortTests
{
    private static LibraryCollectionCard Card(string id, string title, int count = 10) =>
        new(id, title, null, false, count, null, null);

    private static readonly LibraryCollectionCard[] Server =
    [
        Card("1", "Trending Movies", 50),
        Card("2", "The Godfather Collection", 3),
        Card("3", "A24", 0),
        Card("4", "Best of 2024", 50),
        Card("5", "Écrans d'or", 12),
        Card("6", "Best of 2023", 50),
    ];

    private static readonly Dictionary<string, DateTimeOffset> Added = new()
    {
        ["1"] = DateTimeOffset.Parse("2026-03-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        ["2"] = DateTimeOffset.Parse("2026-11-20T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        ["4"] = DateTimeOffset.Parse("2026-12-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        ["6"] = DateTimeOffset.Parse("2025-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string[] Ids(CollectionSortMode mode) => [.. CollectionSort.Apply(Server, mode, Added).Select(c => c.Id)];

    [Fact]
    public void Default_keeps_the_server_order() => Assert.Equal(["1", "2", "3", "4", "5", "6"], Ids(CollectionSortMode.Server));

    [Fact]
    public void A_to_z_ignores_leading_articles_and_accents()
    {
        // A24, Best of 2023, Best of 2024, Écrans d'or, (The) Godfather, Trending
        Assert.Equal(["3", "6", "4", "5", "2", "1"], Ids(CollectionSortMode.TitleAscending));
    }

    [Fact]
    public void Z_to_a_is_the_reverse() => Assert.Equal(["1", "2", "5", "4", "6", "3"], Ids(CollectionSortMode.TitleDescending));

    [Fact]
    public void Recently_added_puts_undated_collections_last_in_server_order() =>
        Assert.Equal(["4", "2", "1", "6", "3", "5"], Ids(CollectionSortMode.RecentlyAdded));

    [Fact]
    public void Most_titles_breaks_ties_by_server_order() =>
        Assert.Equal(["1", "4", "6", "5", "2", "3"], Ids(CollectionSortMode.MostTitles));

    [Theory]
    [InlineData("The Godfather Collection", "Godfather Collection")]
    [InlineData("A Quiet Place Collection", "Quiet Place Collection")]
    [InlineData("An American Tail", "American Tail")]
    [InlineData("A24", "A24")]
    [InlineData("Theatre Classics", "Theatre Classics")]
    [InlineData("The", "The")]
    public void Sort_title_drops_only_a_whole_leading_article(string title, string expected) =>
        Assert.Equal(expected, CollectionSort.SortTitle(title));

    [Fact]
    public void Unknown_saved_choice_falls_back_to_default()
    {
        Assert.Equal(CollectionSortMode.Server, CollectionSort.Parse(null));
        Assert.Equal(CollectionSortMode.Server, CollectionSort.Parse("Shuffle"));
        Assert.Equal(CollectionSortMode.RecentlyAdded, CollectionSort.Parse("RecentlyAdded"));
    }
}
