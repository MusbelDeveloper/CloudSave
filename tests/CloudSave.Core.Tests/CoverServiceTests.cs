using CloudSave.Core.Services;

namespace CloudSave.Core.Tests;

public sealed class CoverServiceTests
{
    [Fact]
    public void PickCover_PrefersExactName_OverEarlierResults() =>
        Assert.Equal("main", CoverService.PickCover("Elden Ring", new (string?, string?, int)[]
        {
            ("Elden Ring Nightreign", "nightreign", 0),
            ("Elden Ring: Shadow of the Erdtree", "dlc", 0),
            ("Elden Ring", "main", 0),
        }));

    [Theory]
    [InlineData("dark souls ii")]
    [InlineData("Dark Souls II")]
    [InlineData("DARK SOULS: II")]
    public void PickCover_IgnoresCaseAndPunctuation(string name) =>
        Assert.Equal("ds2", CoverService.PickCover(name, new (string?, string?, int)[]
        {
            ("Dark Souls II: Scholar of the First Sin", "sotfs", 0),
            ("Dark Souls II", "ds2", 0),
        }));

    [Fact]
    public void PickCover_IgnoresAccents() =>
        Assert.Equal("p", CoverService.PickCover("Pokemon Rojo", new (string?, string?, int)[] { ("Pokémon Rojo", "p", 0) }));

    [Fact]
    public void PickCover_NoExactMatch_FallsBackToFirstWithCover() =>
        Assert.Equal("b", CoverService.PickCover("Hollow", new (string?, string?, int)[]
        {
            ("Hollow Knight", null, 0),
            ("Hollow Knight: Silksong", "b", 0),
        }));

    [Fact]
    public void PickCover_ExactMatchWithoutCover_IsSkipped() =>
        Assert.Equal("other", CoverService.PickCover("Elden Ring", new (string?, string?, int)[]
        {
            ("Elden Ring Nightreign", "other", 0),
            ("Elden Ring", null, 0),
        }));

    [Fact]
    public void PickCover_Nothing_ReturnsNull() =>
        Assert.Null(CoverService.PickCover("x", Array.Empty<(string?, string?, int)>()));

    [Fact]
    public void PickCover_SameName_PrefersTheMostVoted() =>
        Assert.Equal("2020", CoverService.PickCover("Hades", new (string?, string?, int)[]
        {
            ("Hades", "1995", 0), ("Hades", "2020", 1825), ("Hades II", "ii", 5000),
        }));
}

public sealed class SuggestionRankingTests
{
    private static GameSuggestion S(string name) => new(name, null, null);

    [Fact]
    public void Rank_ExactFirst_ThenPrefix_ThenRest_KeepingIgdbOrder()
    {
        var ranked = CoverService.RankSuggestions("elden ring", new[]
        {
            S("Elden Ring Nightreign"), S("Tarnished: Elden Ring Fan Game"), S("Elden Ring"), S("Elden Ring GB"),
        });
        Assert.Equal(new[] { "Elden Ring", "Elden Ring Nightreign", "Elden Ring GB", "Tarnished: Elden Ring Fan Game" },
            ranked.Select(r => r.Name));
    }

    [Fact]
    public void Rank_IgnoresCaseAndPunctuation() =>
        Assert.Equal("Hollow Knight: Silksong",
            CoverService.RankSuggestions("hollow knight silksong", new[] { S("Hollow Knight"), S("Hollow Knight: Silksong") })[0].Name);

    [Fact]
    public void Rank_SameName_MostVotedFirst_WithoutMovingTheRest()
    {
        var ranked = CoverService.RankSuggestions("hades", new[]
        {
            new GameSuggestion("Hades", 1995, null), new GameSuggestion("Hades 2", 2001, null),
            new GameSuggestion("Hades", 2020, null, 1825), new GameSuggestion("Hades II", 2025, null, 189),
        });
        Assert.Equal(new int?[] { 2020, 1995, 2001, 2025 }, ranked.Select(r => r.Year));
    }
}
