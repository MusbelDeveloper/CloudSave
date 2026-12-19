using System.Net;
using CloudSave.Core.Backlog;
using CloudSave.Core.Emulators;
using CloudSave.Core.Services;

namespace CloudSave.Core.Tests;

public sealed class BacklogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-backlog-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 19, 18, 0, 0, DateTimeKind.Utc);

    public BacklogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string File => Path.Combine(_root, "backlog.json");
    private BacklogService New() => new(File, () => _now);

    private static BacklogItem Game(string name, string? serial = null) =>
        new() { Name = name, Platform = "ps2", Serial = serial };

    [Fact]
    public void Only_the_main_game_is_unlocked_until_it_is_beaten()
    {
        var backlog = New();
        var abyss = backlog.Add(Game("Tales of the Abyss", "SLUS-21386"));
        var dq8 = backlog.Add(Game("Dragon Quest VIII"));
        var ffx = backlog.Add(Game("Final Fantasy X"));

        Assert.Equal(abyss.Id, backlog.Active!.Id);
        Assert.False(backlog.IsLocked(abyss));
        Assert.True(backlog.IsLocked(dq8));
        Assert.Throws<CloudSaveException>(() => backlog.StartTimer(dq8.Id));
        Assert.Throws<CloudSaveException>(() => backlog.MarkBeaten(ffx.Id));
        Assert.Throws<CloudSaveException>(() => backlog.Move(abyss.Id, 1));

        var next = backlog.MarkBeaten(abyss.Id);
        Assert.Equal(dq8.Id, next!.Id);
        Assert.False(backlog.IsLocked(dq8));
        Assert.Equal([abyss.Id], backlog.Beaten.Select(i => i.Id));
        Assert.Equal([ffx.Id], backlog.Queue.Select(i => i.Id));
    }

    [Fact]
    public void The_queue_can_be_reordered_but_never_ahead_of_the_main_game()
    {
        var backlog = New();
        var a = backlog.Add(Game("A"));
        var b = backlog.Add(Game("B"));
        var c = backlog.Add(Game("C"));

        backlog.Move(c.Id, -5);
        Assert.Equal(a.Id, backlog.Active!.Id);
        Assert.Equal([c.Id, b.Id], backlog.Queue.Select(i => i.Id));

        // Se guarda: otra instancia ve el mismo orden
        Assert.Equal([a.Id, c.Id, b.Id], New().Items.Select(i => i.Id));
    }

    [Fact]
    public void A_started_main_game_cannot_be_dropped_to_skip_it()
    {
        var backlog = New();
        var a = backlog.Add(Game("A"));
        var b = backlog.Add(Game("B"));

        Assert.True(backlog.CanRemove(a, TimeSpan.Zero)); // aún no empezado
        backlog.StartTimer(a.Id);
        _now = _now.AddMinutes(30);
        backlog.StopTimer(a.Id);
        var played = backlog.Played(backlog.Active!, null);
        Assert.Equal(TimeSpan.FromMinutes(30), played);
        Assert.False(backlog.CanRemove(backlog.Active!, played));
        Assert.Throws<CloudSaveException>(() => backlog.Remove(a.Id, played));

        backlog.Remove(b.Id, TimeSpan.Zero); // los bloqueados sí se pueden quitar
        Assert.Single(backlog.Items);
    }

    [Fact]
    public void Played_time_adds_the_emulator_and_the_timer_and_remaining_uses_the_goal()
    {
        var backlog = New();
        var abyss = backlog.Add(new BacklogItem { Name = "Tales of the Abyss", Serial = "SLUS-21386", IgdbHours = 60 });
        var pcsx2 = new Dictionary<string, Playtime>(StringComparer.OrdinalIgnoreCase)
        {
            ["SLUS-21386"] = new("SLUS-21386", TimeSpan.FromHours(20), null),
        };

        backlog.StartTimer(abyss.Id);
        _now = _now.AddHours(2);
        // Sesión en marcha: también cuenta
        var item = backlog.Active!;
        Assert.Equal(TimeSpan.FromHours(22), backlog.Played(item, pcsx2));
        Assert.Equal(TimeSpan.FromHours(38), BacklogService.Remaining(item, backlog.Played(item, pcsx2)));

        // El objetivo del usuario manda sobre el de IGDB
        item.TargetHours = 21;
        backlog.Update(item);
        Assert.Equal(TimeSpan.Zero, BacklogService.Remaining(backlog.Active!, backlog.Played(backlog.Active!, pcsx2)));
        Assert.Null(BacklogService.Remaining(new BacklogItem { Name = "x" }, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void A_forgotten_timer_counts_at_most_a_day()
    {
        var backlog = New();
        var a = backlog.Add(Game("A"));
        backlog.StartTimer(a.Id);
        _now = _now.AddDays(5);
        backlog.StopTimer(a.Id);
        Assert.Equal(TimeSpan.FromHours(24), backlog.Played(backlog.Active!, null));
    }

    [Fact]
    public void Beating_games_and_earning_points_levels_you_up()
    {
        Assert.Equal(1, BacklogService.LevelFor(0).Level);
        Assert.Equal(2, BacklogService.LevelFor(1000).Level);
        Assert.Equal(3, BacklogService.LevelFor(3000).Level);
        Assert.Equal(0.5, BacklogService.LevelFor(2000).Progress, 3);

        var backlog = New();
        var a = backlog.Add(Game("A"));
        backlog.StartTimer(a.Id);
        _now = _now.AddHours(10);
        backlog.SetAchievements(a.Id, earned: 5, total: 40, pointsEarned: 50, pointsTotal: 400);
        backlog.MarkBeaten(a.Id);

        var level = backlog.Level(null);
        Assert.Equal(BacklogService.XpPerBeatenGame + 10 * BacklogService.XpPerHour + 50, level.Xp);
        Assert.Equal(2, level.Level);
    }

    [Fact]
    public void Invalid_items_and_files_are_rejected_without_losing_data()
    {
        var backlog = New();
        Assert.Throws<CloudSaveException>(() => backlog.Add(new BacklogItem { Name = "  " }));
        Assert.Throws<CloudSaveException>(() => backlog.Add(new BacklogItem { Name = "x", Serial = "SLUS 21386" }));
        Assert.Throws<CloudSaveException>(() => backlog.Add(new BacklogItem { Name = "x", TargetHours = -1 }));
        Assert.Throws<CloudSaveException>(() => backlog.Add(new BacklogItem { Name = "x", RetroAchievementsId = 0 }));

        System.IO.File.WriteAllText(File, "{ esto no es json");
        Assert.Throws<CloudSaveException>(() => New());
        Assert.Equal("{ esto no es json", System.IO.File.ReadAllText(File));
    }

    [Fact]
    public void Hand_edited_files_with_duplicate_ids_are_repaired()
    {
        System.IO.File.WriteAllText(File, """
            { "version": 1, "items": [
              { "id": "same", "name": "A", "timerSeconds": -5 },
              { "id": "same", "name": "B" },
              { "name": "" } ] }
            """);
        var backlog = New();
        Assert.Equal(2, backlog.Items.Count);
        Assert.Equal(2, backlog.Items.Select(i => i.Id).Distinct().Count());
        Assert.Equal(0, backlog.Items[0].TimerSeconds);
    }
}

public sealed class RetroAchievementsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-ra-" + Guid.NewGuid().ToString("N"));

    public RetroAchievementsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private const string Progress = """
        {
          "ID": 2672, "Title": "Tales of the Abyss", "ConsoleName": "PlayStation 2",
          "NumAchievements": "3", "NumAwardedToUser": 2, "HighestAwardKind": "beaten-hardcore",
          "Achievements": {
            "1": { "ID": 1, "Title": "Fon Master", "Description": "a", "Points": 10, "DateEarned": "2026-12-01 10:00:00" },
            "2": { "ID": 2, "Title": "Mieu Fire", "Description": "b", "Points": "25", "DateEarnedHardcore": "2026-12-02 11:00:00" },
            "3": { "ID": 3, "Title": "Akzeriuth", "Description": "c", "Points": 50 }
          }
        }
        """;

    [Fact]
    public void Progress_counts_earned_achievements_points_and_the_beaten_award()
    {
        var p = RetroAchievementsClient.ParseProgress(Progress);
        Assert.Equal("Tales of the Abyss", p.Title);
        Assert.Equal((2, 3, 35, 85), (p.Earned, p.Total, p.PointsEarned, p.PointsTotal));
        Assert.True(p.IsBeaten);
        Assert.Equal(new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc), p.Achievements[1].EarnedUtc);

        var none = RetroAchievementsClient.ParseProgress("""{ "Title": "X", "Achievements": [], "HighestAwardKind": null }""");
        Assert.Equal((0, 0), (none.Earned, none.Total));
        Assert.False(none.IsBeaten);
        Assert.Throws<CloudSaveException>(() => RetroAchievementsClient.ParseProgress("""{ "Title": null }"""));
        Assert.Throws<CloudSaveException>(() => RetroAchievementsClient.ParseProgress("<html>"));
    }

    [Fact]
    public void The_account_is_validated_and_stored_privately()
    {
        var file = Path.Combine(_root, "ra.json");
        var ra = new RetroAchievementsClient(file);
        Assert.False(ra.IsConfigured);
        Assert.Throws<CloudSaveException>(() => ra.SaveAccount(new("bad user", "0123456789abcdef0123")));
        Assert.Throws<CloudSaveException>(() => ra.SaveAccount(new("Matt", "short")));

        ra.SaveAccount(new(" Matt ", "0123456789abcdef0123456789ABCDEF "));
        Assert.Equal(new RetroAchievementsAccount("Matt", "0123456789abcdef0123456789ABCDEF"), ra.Account);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(file));

        ra.SaveAccount(null);
        Assert.False(ra.IsConfigured);
    }

    [Fact]
    public async Task Requests_go_to_retroachievements_and_errors_never_show_the_key()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Progress) });
        var ra = new RetroAchievementsClient(Path.Combine(_root, "ra.json"), new HttpClient(handler), _root);
        const string key = "0123456789abcdef0123456789ABCDEF";
        ra.SaveAccount(new("Matt", key));

        var p = await ra.GetProgressAsync(2672);
        Assert.Equal(2, p.Earned);
        var uri = handler.Requests.Single();
        Assert.Equal("https", uri.Scheme);
        Assert.Equal("retroachievements.org", uri.Host);
        Assert.Contains("g=2672", uri.Query);

        var failing = new RetroAchievementsClient(Path.Combine(_root, "ra.json"),
            new HttpClient(new StubHandler(_ => throw new HttpRequestException($"fallo en https://retroachievements.org/?y={key}"))), _root);
        var e = await Assert.ThrowsAsync<CloudSaveException>(() => failing.GetProgressAsync(1));
        Assert.DoesNotContain(key, e.Message);

        var denied = new RetroAchievementsClient(Path.Combine(_root, "ra.json"),
            new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized))), _root);
        Assert.DoesNotContain(key, (await Assert.ThrowsAsync<CloudSaveException>(() => denied.GetProgressAsync(1))).Message);
    }

    [Fact]
    public async Task Game_search_uses_a_cached_list_per_console()
    {
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    [ { "ID": 2672, "Title": "Tales of the Abyss", "ConsoleName": "PlayStation 2", "NumAchievements": 60 },
                      { "ID": "3000", "Title": "Tales of Legendia", "NumAchievements": 40 },
                      { "ID": 4000, "Title": "Abyss Watchers" } ]
                    """),
            };
        });
        var ra = new RetroAchievementsClient(Path.Combine(_root, "ra.json"), new HttpClient(handler), _root);
        ra.SaveAccount(new("Matt", "0123456789abcdef0123456789ABCDEF"));

        var found = await ra.SearchAsync(21, "tales of");
        Assert.Equal(["Tales of Legendia", "Tales of the Abyss"], found.Select(g => g.Title).Order());
        Assert.Equal(2672, (await ra.SearchAsync(21, "Tales of the Abyss"))[0].Id);
        Assert.Equal(1, calls); // la segunda búsqueda usa la caché
        Assert.Empty(await ra.SearchAsync(0, "x"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
