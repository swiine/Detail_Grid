using CoWork.Core;
using Xunit;

namespace CivDoom.Engine.Tests;

/// <summary>Reactions, read receipts and tidying old "last seen" notes.</summary>
public class ChatExtrasTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-extras-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_folder, true); } catch { } }

    [Fact]
    public void AnyoneCanReactAndReactingAgainTakesItBack()
    {
        var corey = new ChatStore(_folder, "coreyy", "Corey", "PC1");
        var daniel = new ChatStore(_folder, "danielv", "Daniel", "PC2");
        ChatMessage m = corey.Post("lobby", "Levels are in");
        daniel.React("lobby", m.Id, "👍");
        corey.React("lobby", m.Id, "👍");
        daniel.React("lobby", m.Id, "✅");
        daniel.React("lobby", m.Id, "✅");   // takes it back
        daniel.React("lobby", m.Id, "🤖");   // not one of the choices: ignored

        ChatMessage seen = corey.History("lobby").Single();
        Assert.Equal("Levels are in", seen.Text);
        Assert.Equal(new[] { "👍" }, seen.Reactions!.Keys);
        Assert.Equal(new[] { "danielv", "coreyy" }, seen.Reactions["👍"]);
    }

    [Fact]
    public void ReadMarksOnlyMoveForward()
    {
        var corey = new ChatStore(_folder, "coreyy", "Corey", "PC1");
        var t = new DateTimeOffset(2026, 11, 9, 10, 42, 0, TimeSpan.Zero);
        corey.MarkRead("lobby", t);
        corey.MarkRead("lobby", t.AddMinutes(-5));
        Assert.Equal(t, corey.ReadMarks("lobby")["coreyy"]);
        corey.MarkRead("lobby", t.AddMinutes(3));
        Assert.Equal(t.AddMinutes(3), corey.ReadMarks("lobby")["coreyy"]);
    }

    [Fact]
    public void PeopleNotSeenForNinetyDaysAreTidiedAway()
    {
        var corey = new ChatStore(_folder, "coreyy", "Corey", "PC1");
        var old = new ChatStore(_folder, "oldtimer", "Old Timer", "PC9");
        corey.SayOnline(new[] { "lobby" });
        old.SayOnline(new[] { "lobby" });
        string file = Path.Combine(_folder, "online", "oldtimer.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace(DateTimeOffset.UtcNow.Year.ToString(), (DateTimeOffset.UtcNow.Year - 1).ToString()));
        Assert.Equal(1, corey.TidyOnline());
        Assert.Equal(new[] { "coreyy" }, corey.LastSeen().Select(p => p.User));
    }
}

public class HealthTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-health-" + Guid.NewGuid().ToString("N"));

    public HealthTests() => Directory.CreateDirectory(_folder);

    public void Dispose() { try { Directory.Delete(_folder, true); } catch { } }

    [Fact]
    public void AGoodFolderAndClockPass()
    {
        var (folder, clock) = Health.CheckFolder(_folder);
        Assert.Equal(Health.Level.Ok, folder.Level);
        Assert.Equal(Health.Level.Ok, clock!.Level);
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "logs", "check"))); // tidies up after itself
    }

    [Fact]
    public void AClockThatIsOutIsCaught()
    {
        var (_, clock) = Health.CheckFolder(_folder, () => DateTime.UtcNow.AddSeconds(30)); // this PC runs 30 s fast
        Assert.Equal(Health.Level.Fail, clock!.Level);
        Assert.Contains("ahead", clock.Detail);
    }

    [Fact]
    public void AMissingFolderFails()
    {
        Assert.Equal(Health.Level.Fail, Health.CheckFolder(Path.Combine(_folder, "nope")).Folder.Level);
        Assert.Equal(Health.Level.Fail, Health.CheckFolder("").Folder.Level);
        Assert.StartsWith("✘ Shared folder:", Health.Format(new[] { Health.CheckFolder("").Folder }));
    }
}

public class LiveBatchTests
{
    [Fact]
    public void BatchesCarryStylesLayoutsPipesAndSampleLines()
    {
        var empty = new LiveBatch(1, "p", DateTimeOffset.UtcNow, new(), new(), new());
        Assert.True(empty.IsEmpty);
        Assert.False((empty with { Records = new() { LiveBatch.Record("dim", "Civil - 2.5") } }).IsEmpty);
        Assert.False((empty with { Pipes = new() { new LivePipePart("Storm", "Pipe - (1)", true, 0, 0, 10, 20, 0, 9.8) } }).IsEmpty);
        Assert.False((empty with { SampleLines = new() { new LiveSampleLine("SLG-1", "0+20.00", 20, null) } }).IsEmpty);
        Assert.Equal(("block", "North Arrow:2"), LiveBatch.SplitRecord("block:North Arrow:2")); // names may contain ':'

        var full = empty with
        {
            Changed = new() { "g:1" }, Layouts = new() { ["g:1"] = "Sheet 01" },
            Records = new() { "text:Notes" },
            Pipes = new() { new LivePipePart("Storm", "MH-01", false, 5, 6, 10, 0, 0, 0, 10.2, 7.9) },
            SampleLines = new() { new LiveSampleLine("SLG-1", "0+20.00", 20, new() { new[] { 1.0, 2, 3 }, new[] { 4.0, 5, 6 } }) },
        };
        LiveBatch back = LiveFolder.BatchFromJson(LiveFolder.BatchJson(full))!;
        Assert.Equal("Sheet 01", back.Layouts!["g:1"]);
        Assert.Equal("text:Notes", back.Records!.Single());
        Assert.Equal(10.2, back.Pipes!.Single().Rim);
        Assert.Equal(new[] { 4.0, 5, 6 }, back.SampleLines!.Single().Vertices![1]);
    }

    [Fact]
    public void BatchesCarryAlignmentsAndProfiles()
    {
        var empty = new LiveBatch(1, "p", DateTimeOffset.UtcNow, new(), new(), new());
        var road = new LiveAlignment("Road A", "C-ROAD", "Proposed", 0, new()
        {
            new LiveAlignmentPart("L", 0, 0, 100, 0),
            new LiveAlignmentPart("S", 100, 0, 130, 2, Px: 115, Py: 0, Spiral: "Clothoid"),
            new LiveAlignmentPart("A", 130, 2, 200, 40, Radius: 150, Clockwise: false),
        });
        var fg = new LiveProfile("Road A", "Road A - FG", "C-ROAD-PROF", "Design", new()
        {
            new LivePvi(0, 10), new LivePvi(80, 12.5, "sym", 40), new LivePvi(160, 11, "asym", 20, 30), new LivePvi(220, 11.5),
        });
        Assert.False((empty with { Alignments = new() { road } }).IsEmpty);
        Assert.False((empty with { ErasedProfiles = new() { LiveBatch.ProfileKey("Road A", "Old FG") } }).IsEmpty);
        Assert.False((empty with { ErasedAlignments = new() { "Road B" } }).IsEmpty);

        LiveBatch back = LiveFolder.BatchFromJson(LiveFolder.BatchJson(empty with { Alignments = new() { road }, Profiles = new() { fg } }))!;
        Assert.True(back.Alignments!.Single().SameAs(road));
        Assert.Equal("Clothoid", back.Alignments![0].Parts[1].Spiral);
        Assert.True(back.Profiles!.Single().SameAs(fg));
        Assert.Equal(30, back.Profiles![0].Pvis[2].Length2);

        // Rounding noise isn't a change (so applying it doesn't rebuild anything)...
        var nudged = road with { Parts = road.Parts.Select(x => x with { X2 = x.X2 + 1e-5 }).ToList() };
        Assert.True(road.SameAs(nudged));
        // ...but a moved PI, a new radius, a longer curve or a new PVI is.
        Assert.False(road.SameAs(road with { Parts = road.Parts.Select((x, i) => i == 2 ? x with { Radius = 160 } : x).ToList() }));
        Assert.False(road.SameAs(road with { StartStation = 1000 }));
        Assert.False(fg.SameAs(fg with { Pvis = fg.Pvis.Select((v, i) => i == 1 ? v with { Length1 = 60 } : v).ToList() }));
        Assert.False(fg.SameAs(fg with { Pvis = fg.Pvis.Append(new LivePvi(260, 12)).ToList() }));
    }
}

public class TimeLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-time-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_folder, true); } catch { } }

    [Fact]
    public void MinutesAddUpPerJobPerDayAcrossMonths()
    {
        var log = new TimeLog(_folder);
        var d1 = new DateOnly(2026, 10, 31);
        var d2 = new DateOnly(2026, 11, 2);
        for (int i = 0; i < 95; i++) log.Add(d1, "241796");
        log.Add(d1, "250012", 20);
        log.Add(d2, "241796", 7);
        log.Add(d2, "", 30); // no job: not counted

        List<TimeLog.Entry> all = new TimeLog(_folder).Between(d1, d2); // read back from disk
        Assert.Equal(3, all.Count);
        Assert.Equal(95, all.Single(e => e.Day == d1 && e.Job == "241796").Minutes);
        Assert.Equal("241796 1.75 h, 250012 0.25 h", TimeLog.Summary(all)); // 102 min -> 1.75 h; 20 min -> 0.25 h
        Assert.Equal(1.5, TimeLog.Hours(95));
        Assert.Equal(0.25, TimeLog.Hours(3)); // a few minutes still shows
        string csv = TimeLog.Csv(all);
        Assert.StartsWith("Date,Job,Hours,Minutes\n2026-10-31,241796,1.50,95\n", csv);
        Assert.Contains("2026-11-02,241796,0.00", TimeLog.Csv(new[] { new TimeLog.Entry(d2, "241796", 0) }));
    }
}

public class ProbeTests
{
    [Fact]
    public void TheConnectionTestSaysWhatsWrong()
    {
        using var server = new CoWorkServer(0, address: System.Net.IPAddress.Loopback);
        server.Start();
        Assert.Equal(Health.Level.Ok, Health.Probe("Session server", $"127.0.0.1:{server.Port}").Level);

        int closed = server.Port;
        server.Dispose();
        Health.Result refused = Health.Probe("Session server", $"127.0.0.1:{closed}");
        Assert.Equal(Health.Level.Fail, refused.Level);
        Assert.Contains("nothing is listening", refused.Detail);
    }

    [Fact]
    public void ListeningOnAnyAcceptsIPv4AndIPv6()
    {
        using var server = new CoWorkServer(0);
        server.Start();
        Assert.Equal(Health.Level.Ok, Health.Probe("v4", $"127.0.0.1:{server.Port}").Level);
        if (System.Net.Sockets.Socket.OSSupportsIPv6)
            Assert.Equal(Health.Level.Ok, Health.Probe("v6", $"[::1]:{server.Port}").Level);
    }
}

public class JobAlertTests
{
    private static OnlinePerson Person(string user, params string[] open) =>
        new(user, user, "PC", Array.Empty<string>(), DateTimeOffset.UtcNow, OpenDrawings: open);

    private const string Jobs = @"\\ttw\dfs\ttwcad\jobs\25\";

    [Fact]
    public void OnlyPeopleInTheSameJobAreAlerted()
    {
        string mine = Jobs + @"252525\civil\sheets\0\0\C-ROAD.dwg";
        var matt = Person("matt", Jobs + @"251920\civil\sheets\9\C-GRADING.dwg");          // another job: nothing
        var sam = Person("sam", Jobs + @"252525\civil\sheets\1\C-DRAINAGE.dwg");           // same job, other drawing
        var jo = Person("jo", (Jobs + @"252525\civil\sheets\0\0\c-road.dwg").Replace('\\', '/')); // the same drawing
        var none = Person("lee", @"C:\Temp\sketch.dwg");                                    // not in a job

        List<JobAlerts.Alert> alerts = JobAlerts.Find(new[] { mine }, new[] { matt, sam, jo, none, Person("coreyy", mine) }, "coreyy");
        Assert.Equal(new[] { "sam", "jo" }, alerts.Select(a => a.Person.User));
        Assert.False(alerts[0].SameDrawing);
        Assert.True(alerts[1].SameDrawing);
        Assert.Equal("252525", alerts[0].Job);

        // Matt's side: he's in 251920, you're in 252525 - he isn't told either.
        Assert.Empty(JobAlerts.Find(new[] { Jobs + @"251920\civil\sheets\9\C-GRADING.dwg" }, new[] { Person("coreyy", mine) }, "matt"));
        // Nothing of yours in a job folder: no alerts at all.
        Assert.Empty(JobAlerts.Find(new[] { @"C:\Temp\mine.dwg" }, new[] { sam }, "coreyy"));
    }
}

public class DailySummaryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-daily-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_folder, true); } catch { } }

    [Fact]
    public void MondayShowsFridayReadyToPaste()
    {
        var log = new TimeLog(_folder);
        var friday = new DateOnly(2026, 11, 6);
        var monday = new DateOnly(2026, 11, 9);
        log.Add(friday.AddDays(-1), "111111", 60);
        log.Add(friday, "252525", 75);
        log.Add(friday, "241796", 210);
        log.Add(monday, "241796", 30); // today doesn't count

        var last = log.LastWorkingDay(monday);
        Assert.NotNull(last);
        Assert.Equal(friday, last!.Value.Day);
        Assert.Equal("241796\t3.50\r\n252525\t1.25", TimeLog.Timesheet(last.Value.Entries));

        Assert.Null(new TimeLog(_folder).LastWorkingDay(new DateOnly(2026, 12, 25))); // nothing in the week before
    }
}

public class PopupRuleTests
{
    [Fact]
    public void OnlyDirectMessagesMentionsAndYourJobsPopUp()
    {
        var mine = PopupRules.JobsOf(new[] { @"\\ttw\dfs\ttwcad\jobs\25\252525\civil\sheets\0\C-ROAD.dwg", @"C:\Temp\x.dwg" });
        Assert.Equal(new[] { "252525" }, mine);
        Assert.True(PopupRules.ForMessage(Rooms.Private("coreyy", "matt"), false, mine));   // directly messaged
        Assert.True(PopupRules.ForMessage("job-252525", false, mine));                       // your job
        Assert.False(PopupRules.ForMessage("job-251920", false, mine));                      // someone else's job
        Assert.False(PopupRules.ForMessage(Rooms.Lobby, false, mine));                        // General
        Assert.True(PopupRules.ForMessage(Rooms.Lobby, true, mine));                          // ...unless @mentioned
        Assert.False(PopupRules.ForMessage("job-252525", false, PopupRules.JobsOf(Array.Empty<string>()))); // no drawings open
    }

    [Fact]
    public void DoNotDisturbLetsOnlyYourJobsThrough()
    {
        var mine = PopupRules.JobsOf(new[] { @"\\ttw\dfs\ttwcad\jobs\25\252525\civil\sheets\0\C-ROAD.dwg" });
        string dm = Rooms.Private("coreyy", "matt");
        var inMyJob = new[] { @"\\ttw\dfs\ttwcad\jobs\25\252525\civil\sheets\0\C-DRAIN.dwg" };
        var elsewhere = new[] { @"\\ttw\dfs\ttwcad\jobs\25\251920\civil\sheets\0\C-ROAD.dwg" };
        Assert.True(PopupRules.ForMessageInMyJobs("job-252525", mine, null));          // your job's chat
        Assert.False(PopupRules.ForMessageInMyJobs("job-251920", mine, inMyJob));      // another job's chat
        Assert.False(PopupRules.ForMessageInMyJobs(Rooms.Lobby, mine, inMyJob));       // General, even @mentioned
        Assert.True(PopupRules.ForMessageInMyJobs(dm, mine, inMyJob));                 // DM from someone in your job
        Assert.False(PopupRules.ForMessageInMyJobs(dm, mine, elsewhere));              // DM from someone in another job
        Assert.False(PopupRules.ForMessageInMyJobs(dm, mine, null));                   // DM, sender's drawings unknown
        Assert.False(PopupRules.ForMessageInMyJobs("job-252525", PopupRules.JobsOf(Array.Empty<string>()), null)); // no drawings open
        Assert.False(PopupRules.ForMessageInMyJobs("teams:abc", mine, inMyJob));       // Teams chat
    }

    [Fact]
    public void DoNotDisturbIsOnUnlessTurnedOff()
    {
        Assert.True(new CiSettings().OnlyMyJobs);
        Assert.True(new CiSettings().NoNotifications);
        string dir = Path.Combine(Path.GetTempPath(), "cw-dnd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string user = Path.Combine(dir, "settings.json");
        File.WriteAllText(user, "{\"popups\": true}");                                 // settings from before 1.5.1
        Assert.True(CiSettings.Load(Path.Combine(dir, "none.json"), user).OnlyMyJobs);
        Assert.True(CiSettings.Load(Path.Combine(dir, "none.json"), user).NoNotifications);
        new CiSettings { OnlyMyJobs = false }.Save(user);
        Assert.False(CiSettings.Load(Path.Combine(dir, "none.json"), user).OnlyMyJobs);
        Directory.Delete(dir, true);
    }
}
