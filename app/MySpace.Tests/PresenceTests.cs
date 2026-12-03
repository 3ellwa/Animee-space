using MySpace.Core.Library;
using MySpace.Core.Presence;
using MySpace.Core.Sites;

namespace MySpace.Tests;

public sealed class PresenceTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000);
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeMilliseconds(2_000_000);

    private static NowPlaying Watching(bool? paused, double? time = 60, double? duration = 1440) => new(
        Site.Animee, false, "Frieren", "Episode 5", "A Real Hero", null, 5, time, duration, paused,
        "https://example.org/cover.jpg", "https://animee.space/anime/1/frieren");

    [Fact]
    public void PlayingShowsTitleEpisodeAndAClock()
    {
        var a = DiscordActivity.Build(Watching(paused: false), Site.Animee, Since, At);
        Assert.Equal(3, (int)a["type"]!);
        Assert.Equal(2, (int)a["status_display_type"]!);
        Assert.Equal("Frieren", (string)a["details"]!);
        Assert.Equal("Episode 5 · A Real Hero", (string)a["state"]!);
        Assert.Equal("Episode 5", (string)a["assets"]!["large_text"]!);
        Assert.Equal(2_000_000 - 60_000, (long)a["timestamps"]!["start"]!);
        Assert.Equal(2_000_000 - 60_000 + 1_440_000, (long)a["timestamps"]!["end"]!);
        Assert.Equal("Watch it on my space", (string)a["buttons"]![0]!["label"]!);
    }

    [Fact]
    public void PausedOrUnknownHasNoClock()
    {
        var paused = DiscordActivity.Build(Watching(paused: true), Site.Animee, Since, At);
        Assert.Equal("Episode 5 · A Real Hero (paused)", (string)paused["state"]!);
        Assert.Null(paused["timestamps"]);
        Assert.Null(DiscordActivity.Build(Watching(paused: null), Site.Animee, Since, At)["timestamps"]);
    }

    [Fact]
    public void ReadingShowsThePage()
    {
        var now = new NowPlaying(Site.Mangee, true, "Chainsaw Man", "Ch. 12", "", null, 12, 4, 20, null, null, null);
        var a = DiscordActivity.Build(now, Site.Mangee, Since, At);
        Assert.Equal("Ch. 12 · page 4 of 20", (string)a["state"]!);
        Assert.Equal(DiscordActivity.Logo(Site.Mangee), (string)a["assets"]!["large_image"]!);
        Assert.Null(a["buttons"]);
    }

    [Fact]
    public void BrowsingWhenNothingPlays()
    {
        var a = DiscordActivity.Build(null, Site.Cinemee, Since, At);
        Assert.Equal("Browsing cinemee", (string)a["details"]!);
        Assert.Equal(1_000_000, (long)a["timestamps"]!["start"]!);
    }

    [Theory]
    [InlineData("a", "a ")]
    [InlineData(null, "  ")]
    public void ClipPadsShortText(string? text, string expected) => Assert.Equal(expected, DiscordActivity.Clip(text));

    [Fact]
    public void ClipCutsLongText() => Assert.Equal(128, DiscordActivity.Clip(new string('x', 300)).Length);

    [Theory]
    [InlineData(Site.Animee, "1", "Frieren: Beyond Journey's End", "https://animee.space/anime/1/frieren-beyond-journey-s-end")]
    [InlineData(Site.Cinemee, "5501", "Fight Club", "https://cinemee.animee.space/movie/5501/fight-club")]
    [InlineData(Site.Cinemee, "13992", "Pokémon & Friends", "https://cinemee.animee.space/tv/13992/pokemon-and-friends")]
    [InlineData(Site.Mangee, "65", null, "https://mangee.animee.space/manga/65")]
    public void TitleUrlsMatchTheWebsite(Site site, string id, string? title, string expected)
        => Assert.Equal(expected, DiscordActivity.TitleUrl(site, id, title));
}

public sealed class NewEpisodeRuleTests
{
    private static LibraryEntry Entry(params int[] watched) => new() { WatchedEpisodes = new SortedSet<int>(watched) };

    [Fact]
    public void AfterTheLastWatched() => Assert.Equal(8, NewEpisodeRule.NextToCheck(Entry(1, 2, 7), baseline: null, lastAnnounced: 0));

    [Fact]
    public void AfterOneAlreadyAnnounced() => Assert.Equal(10, NewEpisodeRule.NextToCheck(Entry(1, 7), baseline: null, lastAnnounced: 9));

    [Fact]
    public void FollowedNotStartedUsesTheBaseline() => Assert.Equal(13, NewEpisodeRule.NextToCheck(Entry(), baseline: 12, lastAnnounced: 0));

    [Fact]
    public void NothingToGoOnYet() => Assert.Null(NewEpisodeRule.NextToCheck(Entry(), baseline: null, lastAnnounced: 0));

    [Fact]
    public void FollowedOrWatchingOnly()
    {
        Assert.True(NewEpisodeRule.Watches(new LibraryEntry { Status = ListStatus.Watching }));
        Assert.True(NewEpisodeRule.Watches(new LibraryEntry { Status = ListStatus.Planning, IsFollowing = true }));
        Assert.False(NewEpisodeRule.Watches(new LibraryEntry { Status = ListStatus.Completed }));
    }
}
