using MySpace.Core.Data;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Tests;

public sealed class LibraryBackupTests : IAsyncLifetime
{
    // The shape public/js/store.js exportBackup() writes.
    private const string WebsiteFile = """
        {"app":"animee-space","version":1,"exported":"2026-12-01T10:00:00.000Z",
         "library":[
           {"a":"21","s":1,"ep":5,"t":610,"d":1420,"w":[1,2,3,4],"u":1799000000,
            "m":{"title":"One Piece","cover":"https://cdn.myanimelist.net/images/anime/6/73245l.webp","format":"TV","episodes":null,"year":1999}},
           {"a":"5114","s":3,"ep":0,"t":0,"d":0,"w":[],"u":1799000100,"m":{"title":"Fullmetal Alchemist: Brotherhood"}},
           {"a":"not-a-number","s":1},
           {"a":"9","s":999999,"w":[0,-3,"x",2,2,90000],"u":1}
         ],
         "history":[{"animeId":"21","ep":5,"at":1}]}
        """;

    private AppDatabase _db = null!;
    private LibraryStore _store = null!;
    private readonly FakeClock _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    public async Task InitializeAsync()
    {
        _db = await AppDatabase.OpenInMemoryAsync();
        _store = new LibraryStore(_db, _clock);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    [Fact]
    public void Reads_the_website_file_and_drops_what_isnt_valid()
    {
        var backup = LibraryBackup.Parse(WebsiteFile);
        Assert.Equal(Site.Animee, backup.Site);
        Assert.Equal(["21", "5114", "9"], backup.Entries.Select(e => e.Id));

        var onePiece = backup.Entries[0];
        Assert.Equal((1, 5, 610, 1420), (onePiece.S, onePiece.Episode, onePiece.Time, onePiece.Duration));
        Assert.Equal([1, 2, 3, 4], onePiece.Watched);
        Assert.Equal("One Piece", onePiece.Name);
        Assert.Equal("https://cdn.myanimelist.net/images/anime/6/73245l.jpg", onePiece.Cover);
        Assert.Equal(1999, onePiece.Year);
        Assert.Null(onePiece.Total);

        // Garbage status bits and watched numbers are cleaned the way the website does.
        var odd = backup.Entries[2];
        Assert.Equal(LibraryBackup.CleanStatus(999999), odd.S);
        Assert.True((odd.S & 7) <= 6);
        Assert.Equal([2], odd.Watched);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"app":"something-else","library":[]}""")]
    [InlineData("""{"app":"mangee"}""")]
    [InlineData("[]")]
    public void Refuses_files_that_arent_backups(string json)
        => Assert.Throws<FormatException>(() => LibraryBackup.Parse(json));

    [Fact]
    public void Knows_which_service_a_file_is_for()
    {
        Assert.Equal(Site.Cinemee, LibraryBackup.Parse("""{"app":"cinemee","library":[]}""").Site);
        var manga = LibraryBackup.Parse("""{"app":"mangee","library":[{"a":"7","s":1,"m":{"title":"X","cover":"/api/mdimg?u=a"}}]}""");
        Assert.Equal(Site.Mangee, manga.Site);
        Assert.Equal("https://mangee.animee.space/api/mdimg?u=a", manga.Entries[0].Cover);
    }

    [Fact]
    public async Task Add_restores_new_titles_keeps_newer_ones_here_and_marks_them_for_upload()
    {
        // Already here and changed after the backup was made: stays as it is.
        await _store.UpdateAsync(Site.Animee, "5114", e => { e.Status = ListStatus.Watching; e.Episode = 30; });
        // Here, but only watched episodes (no status or progress): the backup fills it in.
        await _store.UpdateAsync(Site.Animee, "21", e => e.WatchedEpisodes.Add(9));

        var restored = await _store.ImportBackupAsync(LibraryBackup.Parse(WebsiteFile), replace: false);

        Assert.Equal(2, restored);
        var onePiece = (await _store.GetAsync(Site.Animee, "21"))!;
        Assert.Equal((ListStatus.Watching, 5, 610), (onePiece.Status, onePiece.Episode, onePiece.Time));
        Assert.Equal([1, 2, 3, 4, 9], onePiece.WatchedEpisodes); // nothing watched is lost
        Assert.Equal("One Piece", onePiece.Name);
        Assert.Equal(1999, onePiece.Year);
        var fma = (await _store.GetAsync(Site.Animee, "5114"))!;
        Assert.Equal((ListStatus.Watching, 30), (fma.Status, fma.Episode));
        Assert.Equal(3, await _store.DirtyCountAsync(Site.Animee)); // 21, 5114 (from the edit) and 9
        Assert.Empty(await _store.AllAsync(Site.Cinemee));
    }

    [Fact]
    public async Task Replace_clears_the_list_first()
    {
        await _store.UpdateAsync(Site.Animee, "100", e => { e.Status = ListStatus.Planning; e.Episode = 2; e.WatchedEpisodes.Add(1); });
        await _store.UpdateAsync(Site.Animee, "5114", e => { e.Status = ListStatus.Watching; e.Episode = 30; });
        await _store.UpdateAsync(Site.Mangee, "100", e => e.Status = ListStatus.Planning);

        var restored = await _store.ImportBackupAsync(LibraryBackup.Parse(WebsiteFile), replace: true);

        Assert.Equal(3, restored);
        var gone = (await _store.GetAsync(Site.Animee, "100"))!;
        Assert.Equal((0, 0), (gone.S, gone.Episode));
        Assert.Equal([1], gone.WatchedEpisodes); // watched ticks stay, as on the website
        Assert.Equal(ListStatus.Completed, (await _store.GetAsync(Site.Animee, "5114"))!.Status);
        Assert.Equal(ListStatus.Planning, (await _store.GetAsync(Site.Mangee, "100"))!.Status); // other services untouched
    }

    [Fact]
    public async Task A_file_written_by_the_app_reads_back_the_same()
    {
        await _store.UpdateAsync(Site.Cinemee, "6031", e => { e.Status = ListStatus.Completed; e.IsFavourite = true; e.Rating = 9; e.Time = 50; });
        await _store.RememberTitleAsync(Site.Cinemee, "6031", "The Matrix", "https://image.tmdb.org/t/p/w342/x.jpg", "Movie", null, 1999);

        var json = LibraryBackup.Write(Site.Cinemee, await _store.AllAsync(Site.Cinemee), _clock.GetUtcNow());
        var back = LibraryBackup.Parse(json);

        Assert.Equal(Site.Cinemee, back.Site);
        Assert.Contains("\"app\": \"cinemee\"", json);
        var matrix = Assert.Single(back.Entries);
        Assert.Equal("6031", matrix.Id);
        Assert.Equal("The Matrix", matrix.Name);
        Assert.Equal(1999, matrix.Year);
    }
}
