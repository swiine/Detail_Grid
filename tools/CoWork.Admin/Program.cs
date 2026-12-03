using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CoWork.Core;
using CoWork.Loader;

// CoWork Admin - keep this, and cowork-private.key next to it, to yourself.
// Anyone with the private key can let people in and publish updates that every PC will run.
string here = AppContext.BaseDirectory;
string keyFile = Path.Combine(here, "cowork-private.key");
string deputyFile = Path.Combine(here, "cowork-deputy.key");
// Main admin (has the private key) or a deputy (has a deputy key: can approve people, nothing else).
bool isDeputy = !File.Exists(keyFile) && File.Exists(deputyFile);
DeputyCert? me = isDeputy ? Licensing.DeputyOf(File.ReadAllText(deputyFile)) : null;
if (isDeputy && me == null) { Console.WriteLine("cowork-deputy.key isn't a valid CoWork deputy key."); Console.ReadLine(); return; }
string logFile = Path.Combine(here, "issued-licences.csv");
var config = ReadConfig(Path.Combine(here, "cowork.json"));
// Licences are switched off unless cowork.json says "licencesRequired": true. The licence options stay in the code
// and come back when that's turned on; blocking works either way.
bool licences = config.Licences;

if (args.Length >= 3 && args[0] == "sign") // build step: sign <folder> <version>
{
    Updater.Sign(args[1], args[2], Signer(ReadKey()));
    Console.WriteLine($"Signed {args[1]} as {args[2]}");
    return;
}

Console.WriteLine(isDeputy ? $"CoWork Admin - deputy: {me!.Name}" : "CoWork Admin");
Console.WriteLine("============");
if (isDeputy && me!.Until is { } du) Console.WriteLine($"You can approve people until {du:d MMM yyyy}.");
if (!isDeputy && !File.Exists(keyFile)) Console.WriteLine($"Note: no cowork-private.key next to this program ({here}). You'll be asked where it is.");
while (true)
{
    Console.WriteLine();
    if (licences)
    {
        Console.WriteLine("  1  Approve access requests");
        Console.WriteLine("  P  Pre-approve people (before they ask)");
        Console.WriteLine("  2  Issue a licence");
    }
    else Console.WriteLine("  (Licences are off: everyone can use CoWork except people you block.)");
    Console.WriteLine("  K  Block a person (CoWork becomes unavailable for them)");
    Console.WriteLine("  U  Unblock a person");
    if (licences || !isDeputy)
        Console.WriteLine(isDeputy ? "  3  Revoke (cancel) a licence" : licences ? "  3  Revoke (cancel) a licence or a deputy" : "  3  Revoke a deputy");
    if (!isDeputy)
    {
        Console.WriteLine("  4  Publish an update (to everyone or the test group)");
        Console.WriteLine("  T  Test group: who's in it, give the test version to everyone, or stop the test");
        Console.WriteLine("  B  Roll back: everyone back to the version before");
        Console.WriteLine("  D  Make a deputy (someone else who can block people" + (licences ? " and approve them" : "") + ")");
    }
    Console.WriteLine("  R  Problem reports and logs");
    if (licences)
    {
        Console.WriteLine("  5  Check a licence key");
        Console.WriteLine("  6  List licences issued");
    }
    Console.WriteLine("  0  Exit");
    string pick = Ask("Choose");
    try
    {
        switch (pick)
        {
            case "1" when licences: Approve(); break;
            case "p" or "P" when licences: PreApprove(); break;
            case "2" when licences: IssueByHand(); break;
            case "k" or "K": Block(); break;
            case "u" or "U": Unblock(); break;
            case "3" when licences || !isDeputy: Revoke(); break;
            case "4" when !isDeputy: Publish(); break;
            case "t" or "T" when !isDeputy: TestGroup(); break;
            case "b" or "B" when !isDeputy: RollBack(); break;
            case "d" or "D" when !isDeputy: MakeDeputy(); break;
            case "r" or "R": Reports(); break;
            case "5" when licences: CheckKey(); break;
            case "6" when licences: ListIssued(); break;
            case "0": case "": return;
        }
    }
    catch (Exception ex) { Console.WriteLine("Problem: " + ex.Message); }
}

// ---------------------------------------------------------------- the menu items

void Approve()
{
    string data = DataFolder();
    var requests = Licensing.ReadRequests(data);
    if (requests.Count == 0) { Console.WriteLine("No one is waiting."); return; }
    foreach (var r in requests)
    {
        Console.WriteLine();
        Console.WriteLine($"{r.Name}  ({r.Domain}\\{r.User}, PC {r.Machine}, asked {r.Time.LocalDateTime:d MMM HH:mm})");
        string a = Ask("Let them in? y = yes, n = no (removes the request), s = skip").ToLowerInvariant();
        if (a == "s" || a == "") continue;
        string file = Path.Combine(Licensing.RequestsFolder(data), Rooms.Safe(r.User) + ".json");
        if (a != "y") { File.Delete(file); Console.WriteLine("Request removed."); continue; }
        DateOnly? until = AskDate("Until (yyyy-mm-dd, blank = no end date)");
        bool pcOnly = Ask($"Only on PC {r.Machine}? (y/N)").ToLowerInvariant() == "y";
        var info = new LicenseInfo(Licensing.NewId(), r.Name, new[] { r.User }, r.Domain, pcOnly ? new[] { r.Machine } : null, until, DateTimeOffset.UtcNow);
        string key = Sign(info);
        Directory.CreateDirectory(Licensing.Folder(data));
        File.WriteAllText(Licensing.UserKeyFile(data, r.User), key);
        File.Delete(file);
        Log(info);
        Console.WriteLine($"Approved: {Licensing.Describe(info)}. Their CoWork unlocks within about 15 seconds.");
    }
}

void PreApprove()
{
    string data = DataFolder();
    string logins = Ask("Windows logins to let in, comma separated (e.g. danielV, coreyy)");
    var list = logins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l != "*").ToList();
    if (list.Count == 0) { Console.WriteLine("Nobody named - cancelled."); return; }
    string domain = AskDomain();
    DateOnly? until = AskDate("Until (yyyy-mm-dd, blank = no end date)");
    Directory.CreateDirectory(Licensing.Folder(data));
    foreach (string login in list)
    {
        string name = Ask($"Name for {login} (blank = {login})");
        var info = new LicenseInfo(Licensing.NewId(), name.Length > 0 ? name : login, new[] { login }, domain.Length > 0 ? domain : null,
            null, until, DateTimeOffset.UtcNow);
        File.WriteAllText(Licensing.UserKeyFile(data, login), Sign(info));
        Log(info);
        Console.WriteLine($"Pre-approved: {Licensing.Describe(info)}");
    }
    Console.WriteLine("They'll go straight in the first time they open Civil 3D with CoWork - no request needed.");
}

void MakeDeputy()
{
    string name = Ask("Deputy's name (e.g. Daniel V)");
    if (name.Length == 0) return;
    DateOnly? until = AskDate("They can approve people until (yyyy-mm-dd, blank = until you revoke them)");
    var (cert, file) = Licensing.MakeDeputy(name, until, ReadKey());
    string folder = Path.Combine(here, "deputies", Rooms.Safe(name) + "-" + cert.Id, "CoWork-Admin");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "cowork-deputy.key"), file);
    if (Environment.ProcessPath is { } exe && Path.GetFileName(exe).StartsWith("CoWork-Admin", StringComparison.OrdinalIgnoreCase))
        File.Copy(exe, Path.Combine(folder, Path.GetFileName(exe)), true);
    if (File.Exists(Path.Combine(here, "cowork.json"))) File.Copy(Path.Combine(here, "cowork.json"), Path.Combine(folder, "cowork.json"), true);
    File.WriteAllText(Path.Combine(folder, "README-DEPUTY.txt"),
        $"CoWork Admin for {name} (deputy).\r\n\r\nDouble-click CoWork-Admin.exe. You can approve access requests, pre-approve people and issue\r\n" +
        "licences. Revoking and publishing updates stay with the main admin.\r\n\r\n" +
        "Keep cowork-deputy.key to yourself: anyone with it can let people into CoWork in your name.\r\n");
    Log(new LicenseInfo(cert.Id, name + " (DEPUTY)", new[] { "(approves people)" }, null, null, until, DateTimeOffset.UtcNow));
    Console.WriteLine($"Deputy made: {name} [{cert.Id}]{(until is { } u ? $", until {u:d MMM yyyy}" : "")}.");
    Console.WriteLine($"Give them this folder (zip it): {Path.GetDirectoryName(folder)}");
    Console.WriteLine("To take their rights away later: 3 Revoke, and pick their DEPUTY line (licences they issued stop too).");
}

void IssueByHand()
{
    string name = Ask("Who is it for (name or team)");
    string users = Ask("Their Windows logins, comma separated (or * for everyone on a domain)");
    string[] list = users.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (list.Length == 0) { Console.WriteLine("Nobody named - cancelled."); return; }
    string domain = AskDomain();
    string pcs = Ask("Only on these PCs, comma separated (blank = any PC)");
    DateOnly? until = AskDate("Until (yyyy-mm-dd, blank = no end date)");
    var info = new LicenseInfo(Licensing.NewId(), name, list, domain.Length > 0 ? domain : null,
        pcs.Length > 0 ? pcs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null, until, DateTimeOffset.UtcNow);
    string key = Sign(info);
    Log(info);
    Console.WriteLine();
    Console.WriteLine(Licensing.Describe(info));
    Console.WriteLine("Licence key (they paste this into CoWork's licence window):");
    Console.WriteLine();
    Console.WriteLine(key);
    Console.WriteLine();
    string save = Path.Combine(here, "licences", $"{Rooms.Safe(name)}-{info.Id}.key");
    Directory.CreateDirectory(Path.GetDirectoryName(save)!);
    File.WriteAllText(save, key);
    Console.WriteLine($"Also saved to {save}");
    if (list.Length == 1 && list[0] != "*" && TryDataFolder() is { } data &&
        Ask($"Put it in the shared folder so {list[0]}'s CoWork unlocks by itself? (Y/n)").ToLowerInvariant() != "n")
    {
        Directory.CreateDirectory(Licensing.Folder(data));
        File.WriteAllText(Licensing.UserKeyFile(data, list[0]), key);
        Console.WriteLine("Done.");
    }
}

void Revoke()
{
    string data = DataFolder();
    Licensing.RevokedSet now = AllRevoked(data);
    // What can be revoked: licences in the shared folder, plus what's in this PC's log. Deputies can't revoke deputies.
    var items = new List<(string Id, string Text, bool Deputy)>();
    foreach (string f in Directory.Exists(Licensing.Folder(data)) ? Directory.GetFiles(Licensing.Folder(data), "*.key") : Array.Empty<string>())
        if (!Path.GetFileName(f).StartsWith("revoked", StringComparison.OrdinalIgnoreCase) && Licensing.Read(File.ReadAllText(f)) is { } li)
            items.Add((li.Id, Licensing.Describe(li), false));
    foreach (var (id, text) in ReadLog())
        if (items.All(x => x.Id != id)) items.Add((id, text, text.Contains("(DEPUTY)")));
    var live = items.Where(x => !now.ByMain.Contains(x.Id) && !now.ByDeputies.Contains(x.Id) && !(isDeputy && x.Deputy) && (licences || x.Deputy)).ToList();
    if (live.Count == 0) { Console.WriteLine("Nothing to revoke."); return; }
    for (int i = 0; i < live.Count; i++) Console.WriteLine($"  {i + 1,2}  [{live[i].Id}] {live[i].Text}");
    string pick = Ask("Which to revoke (numbers or ids, comma separated)");
    var ids = new List<string>();
    foreach (string p in pick.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        ids.Add(int.TryParse(p, out int n) && n >= 1 && n <= live.Count ? live[n - 1].Id : p);
    if (isDeputy) ids.RemoveAll(id => items.Any(x => x.Id == id && x.Deputy));
    if (ids.Count == 0) return;

    ChangeMyList(data, ids, Array.Empty<string>());
    foreach (string id in ids)
        foreach (string f in Directory.GetFiles(Licensing.Folder(data), "*.key"))
            if (Licensing.Read(File.ReadAllText(f))?.Id == id) File.Delete(f);
    Console.WriteLine($"Revoked {string.Join(", ", ids)}. CoWork locks for them within 10 minutes (or at their next start).");
}

// Adds to (and takes off) your own numbered list (main key) or this deputy's own list, and keeps a copy here too.
void ChangeMyList(string data, IEnumerable<string> add, IEnumerable<string> remove)
{
    string signer = isDeputy ? me!.Id : "main";
    string sharedFile = isDeputy ? Licensing.DeputyRevokedFile(data, me!.Id) : Licensing.RevokedFile(data);
    string localCopy = Path.Combine(here, isDeputy ? "revoked-mine.key" : "revoked.key");
    Licensing.RevokedSet mine = Licensing.RevokedAll(new[] { ReadIf(sharedFile), ReadIf(localCopy) });
    var current = Licensing.ReadRevokedSigned(mine.Keep.GetValueOrDefault(signer))?.List ?? new Licensing.RevokedList(0, Array.Empty<string>());
    var gone = new HashSet<string>(remove);
    var next = new Licensing.RevokedList(current.Serial + 1, current.Ids.Where(x => !gone.Contains(x)).Concat(add).ToArray());
    string signed = isDeputy ? Licensing.SignRevokedAsDeputy(next, File.ReadAllText(deputyFile)) : Licensing.SignRevoked(next, ReadKey());
    Directory.CreateDirectory(Licensing.Folder(data));
    File.WriteAllText(sharedFile, signed);
    File.WriteAllText(localCopy, signed); // your own copy, in case someone deletes the shared one
}

void Block()
{
    string data = DataFolder();
    Licensing.RevokedSet now = AllRevoked(data);
    var blocked = now.BlockedUsers().ToList();
    Console.WriteLine(blocked.Count == 0 ? "Nobody is blocked." : "Blocked now: " + string.Join(", ", blocked));
    var users = Ask("Windows login(s) to block, comma separated (e.g. sam.smith)")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Licensing.Login)
        .Where(u => u.Length > 0 && !now.Blocks(u)).Distinct().ToList();
    if (users.Count == 0) { Console.WriteLine("Nobody new - nothing changed."); return; }
    // Blocking someone you'd let back in (after a deputy blocked them) takes that back too.
    ChangeMyList(data, users.Select(Licensing.BlockId), users.Select(Licensing.AllowId));
    Console.WriteLine($"Blocked {string.Join(", ", users)}. CoWork becomes unavailable for them within 10 minutes (or at their next start).");
}

void Unblock()
{
    string data = DataFolder();
    Licensing.RevokedSet now = AllRevoked(data);
    var blocked = now.BlockedUsers().ToList();
    if (blocked.Count == 0) { Console.WriteLine("Nobody is blocked."); return; }
    for (int i = 0; i < blocked.Count; i++) Console.WriteLine($"  {i + 1,2}  {blocked[i]}");
    var users = new List<string>();
    foreach (string p in Ask("Which to unblock (numbers or logins, comma separated)").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        users.Add(int.TryParse(p, out int n) && n >= 1 && n <= blocked.Count ? blocked[n - 1] : Licensing.Login(p));
    users = users.Where(u => u.Length > 0).Distinct().ToList();
    if (users.Count == 0) return;
    // Off your own list; someone a deputy blocked is let back in by your list (a deputy can only undo their own blocks).
    ChangeMyList(data, isDeputy ? Array.Empty<string>() : users.Where(u => now.ByDeputies.Contains(Licensing.BlockId(u))).Select(Licensing.AllowId),
        users.Select(Licensing.BlockId));
    var still = AllRevoked(data);
    foreach (string u in users)
        Console.WriteLine(still.Blocks(u) ? $"{u} is still blocked (by someone else's list - ask the main admin)." : $"{u} can use CoWork again (within 15 seconds if Civil 3D is open).");
}

Licensing.RevokedSet AllRevoked(string data)
{
    var texts = new List<string?> { ReadIf(Path.Combine(here, "revoked.key")), ReadIf(Path.Combine(here, "revoked-mine.key")) };
    if (Directory.Exists(Licensing.Folder(data))) texts.AddRange(Directory.GetFiles(Licensing.Folder(data), "revoked*.key").Select(ReadIf));
    return Licensing.RevokedAll(texts);
}

static string? ReadIf(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

void Publish()
{
    string app = Path.Combine(here, "app");
    string source = Ask($"Folder with the new CoWork files (blank = {app})");
    if (source.Length == 0) source = app;
    string dll = Path.Combine(source, "CoWork.dll");
    if (!File.Exists(dll)) { Console.WriteLine("No CoWork.dll there."); return; }
    string version = AssemblyName.GetAssemblyName(dll).Version?.ToString(3) ?? "1.0.0";
    string release = ReleaseFolder();
    var (latest, test, _) = Updater.Channels(release);
    var testers = Updater.Testers(release);
    Console.WriteLine($"Publishing CoWork {version} to {release} (everyone: {latest ?? "none"}" + (test != null ? $", test group: {test}" : "") + ").");
    string v = Ask($"Version number (blank = {version})");
    if (v.Length > 0) version = v;
    Console.WriteLine(testers.Count == 0 ? "  1  Everyone (no test group set up yet - T sets one up)" : "  1  Everyone");
    Console.WriteLine($"  2  Test group first ({(testers.Count == 0 ? "nobody yet" : string.Join(", ", testers))})");
    string who = Ask("Who gets it (1/2, blank = cancel)");
    if (who is not ("1" or "2")) return;
    bool toTesters = who == "2";
    if (toTesters && testers.Count == 0) { Console.WriteLine("Add people to the test group first (T)."); return; }
    if (Ask(toTesters ? "Go ahead? The test group gets it next time they start Civil 3D (y/N)" : "Go ahead? Everyone gets it next time they start Civil 3D (y/N)").ToLowerInvariant() != "y") return;
    Updater.Manifest m = Updater.Publish(source, release, version, Signer(ReadKey()), toTesters);
    Console.WriteLine($"Published {m.Version}: {m.Files.Count} files, signed" + (toTesters ? ", to the test group. When it's good: T, then 2 gives it to everyone." : $". Changed your mind? B goes back to {latest ?? "the one before"}."));
}

string ReleaseFolder() => config.Updates ?? Ask("Release folder (the 'updates' path)");

void TestGroup()
{
    string release = ReleaseFolder();
    var (latest, test, _) = Updater.Channels(release);
    var testers = Updater.Testers(release);
    Console.WriteLine($"Everyone: {latest ?? "none"}. Test group: {(testers.Count == 0 ? "nobody" : string.Join(", ", testers))}, " +
                      (test != null ? $"testing {test}." : "no test running."));
    Console.WriteLine("  1  Change who's in the test group");
    if (test != null)
    {
        Console.WriteLine($"  2  It's good: give {test} to everyone");
        Console.WriteLine($"  3  Stop the test: the test group goes back to {latest ?? "everyone's version"}");
    }
    switch (Ask("Choose (blank = back)"))
    {
        case "1":
            string list = Ask("Windows logins, comma separated (e.g. coreyy, DanielV; '-' = nobody)");
            if (list.Length == 0) return;
            Updater.SetTesters(release, list == "-" ? Array.Empty<string>() : list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Console.WriteLine("Test group: " + (Updater.Testers(release) is { Count: > 0 } t ? string.Join(", ", t) : "nobody"));
            break;
        case "2" when test != null:
            if (Ask($"Give {test} to everyone? (y/N)").ToLowerInvariant() != "y") return;
            Updater.Promote(release);
            Console.WriteLine($"Everyone gets {test} next time they start Civil 3D. B goes back to {latest} if needed.");
            break;
        case "3" when test != null:
            Updater.EndTest(release);
            Console.WriteLine($"Test stopped. The test group goes back to {latest} next time they start Civil 3D.");
            break;
    }
}

void RollBack()
{
    string release = ReleaseFolder();
    var (latest, _, previous) = Updater.Channels(release);
    if (latest == null || previous == null) { Console.WriteLine("Nothing to roll back to (no earlier version recorded)."); return; }
    if (Ask($"Everyone goes back from {latest} to {previous} next time they start Civil 3D (or within 30 minutes they're told to restart). Go ahead? (y/N)").ToLowerInvariant() != "y") return;
    if (Updater.RollBack(release) is { } r) Console.WriteLine($"Rolled back: {r.From} -> {r.To}. To fix and try again, publish a new version number.");
    else Console.WriteLine($"Can't: the {previous} folder isn't in the release folder any more.");
}

void Reports()
{
    string data = DataFolder();
    var reports = CoWork.Core.Log.Reports(data).Take(20).ToList();
    if (reports.Count == 0) Console.WriteLine("No problem reports.");
    for (int i = 0; i < reports.Count; i++) Console.WriteLine($"  {i + 1,2}  {Path.GetFileNameWithoutExtension(reports[i])}");
    string logs = Path.Combine(data, "logs");
    Console.WriteLine($"Everyone's logs are in {logs}");
    string pick = Ask("Number to read (or a login to read their log, blank = back)");
    if (pick.Length == 0) return;
    string? file = int.TryParse(pick, out int n) && n >= 1 && n <= reports.Count ? reports[n - 1] : Path.Combine(logs, Rooms.Safe(pick) + ".txt");
    if (!File.Exists(file)) { Console.WriteLine("Not found."); return; }
    string[] lines = File.ReadAllLines(file);
    Console.WriteLine();
    foreach (string l in lines.Skip(Math.Max(0, lines.Length - 120))) Console.WriteLine(l);
}

void CheckKey()
{
    string key = Ask("Paste the key");
    LicenseInfo? info = Licensing.Read(key);
    Console.WriteLine(info == null ? "Not a genuine CoWork licence." : "Genuine: " + Licensing.Describe(info) + $" (id {info.Id})");
}

void ListIssued()
{
    var issued = ReadLog();
    var all = TryDataFolder() is { } d ? AllRevoked(d) : Licensing.RevokedSet.None;
    var revoked = new HashSet<string>(all.ByMain.Concat(all.ByDeputies));
    if (issued.Count == 0) Console.WriteLine("None issued from this PC yet.");
    foreach (var i in issued) Console.WriteLine($"  [{i.Id}] {i.Text}{(revoked.Contains(i.Id) ? "  (REVOKED)" : "")}");
}

// ---------------------------------------------------------------- helpers

// Licences are tied to your office's Windows domain unless you say otherwise, so a home PC with a local account
// that happens to have the same name doesn't count.
static string AskDomain()
{
    string mine = Environment.UserDomainName;
    string d = Ask($"Windows domain it works on (blank = {mine}, the office's; type * for any)");
    return d == "*" ? "" : d.Length > 0 ? d : mine;
}

// Signs a licence with your main key, or as a deputy.
string Sign(LicenseInfo info) => isDeputy
    ? Licensing.IssueAsDeputy(info, File.ReadAllText(deputyFile), DateOnly.FromDateTime(DateTime.Today))
    : Licensing.Issue(info with { IssuedBy = Environment.UserName }, ReadKey());

string ReadKey()
{
    string path = keyFile;
    while (!File.Exists(path))
    {
        path = Ask("Where is cowork-private.key").Trim('"');
        if (path.Length == 0) throw new InvalidOperationException("The private key is needed for this.");
    }
    return File.ReadAllText(path).Trim();
}

static Func<byte[], byte[]> Signer(string privateKey) => data =>
{
    using var ec = ECDsa.Create();
    ec.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKey), out _);
    return ec.SignData(data, HashAlgorithmName.SHA256);
};

string DataFolder() => TryDataFolder() ?? throw new InvalidOperationException("Can't reach the CoWork folder: " + config.Folder);

string? TryDataFolder() => config.Folder is { } f && Directory.Exists(f) ? f : null;

void Log(LicenseInfo i)
{
    bool head = !File.Exists(logFile);
    using var w = File.AppendText(logFile);
    if (head) w.WriteLine("id,issued,licensee,users,domain,pcs,expires");
    w.WriteLine(string.Join(",", i.Id, DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Csv(i.Licensee), Csv(string.Join(" ", i.Users)), Csv(i.Domain ?? ""),
        Csv(string.Join(" ", i.Machines ?? Array.Empty<string>())), i.Expires?.ToString("yyyy-MM-dd") ?? ""));
}

List<(string Id, string Text)> ReadLog()
{
    if (!File.Exists(logFile)) return new();
    return File.ReadAllLines(logFile).Skip(1).Select(l => l.Split(',')).Where(p => p.Length >= 7)
        .Select(p => (p[0], $"{p[2].Trim('"')} - {p[3].Trim('"')}{(p[4].Length > 2 ? " on " + p[4].Trim('"') : "")}{(p[6].Length > 0 ? " until " + p[6] : "")} (issued {p[1]})")).ToList();
}

static string Csv(string s) => "\"" + s.Replace("\"", "'") + "\"";

static string Ask(string q)
{
    Console.Write(q + ": ");
    return (Console.ReadLine() ?? "").Trim();
}

static DateOnly? AskDate(string q)
{
    while (true)
    {
        string s = Ask(q);
        if (s.Length == 0) return null;
        if (DateOnly.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out DateOnly d)) return d;
        Console.WriteLine("Please use yyyy-mm-dd, e.g. 2027-06-30.");
    }
}

static (string? Folder, string? Updates, bool Licences) ReadConfig(string path)
{
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        string? Get(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool on = doc.RootElement.TryGetProperty("licencesRequired", out var l) && l.ValueKind == JsonValueKind.True;
        return (Get("folder"), Get("updates"), on);
    }
    catch { return (null, null, false); }
}
