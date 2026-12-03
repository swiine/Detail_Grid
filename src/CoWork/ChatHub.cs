using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;
using CoWork.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CoWork
{
    /// <summary>A chat room as shown in the palette: shared (General, a job, a private chat) or a Teams chat.</summary>
    public sealed class Room
    {
        public Room(string id) { Id = id; }
        public string Id { get; }
        public string Title => ChatHub.TitleOf(this);
        public List<ChatMessage> Messages { get; } = new();
        public List<OnlinePerson> Online { get; set; } = new();
        public int Unread { get; set; }

        /// <summary>Messages pinned to the top of this room.</summary>
        public List<PinEvent> Pins { get; internal set; } = new();

        /// <summary>For a Teams chat: the Teams chat id and the friend it's with.</summary>
        public string? TeamsChatId { get; internal set; }
        public Friend? TeamsFriend { get; internal set; }

        public bool IsTeams => TeamsChatId != null;

        /// <summary>Closed (its tab is hidden; the history is kept).</summary>
        public bool Hidden { get; internal set; }

        /// <summary>How far each person has read this chat (private chats; login file name -> time).</summary>
        public Dictionary<string, DateTimeOffset> ReadBy { get; internal set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Who's typing here now (name -> until when).</summary>
        public Dictionary<string, DateTime> Typing { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Private and Teams chats reopen by themselves when the other person writes.</summary>
        public bool IsOneToOne => IsTeams || Core.Rooms.IsPrivate(Id);
        internal bool Loaded;
    }

    /// <summary>
    /// The chat for this Civil 3D session: reads the shared folder in the background and raises events on the
    /// UI thread. Always in General; joins a job's room when a drawing from that job is opened, and any private
    /// chat someone starts with you. Also keeps your friends list.
    /// </summary>
    public static class ChatHub
    {
        // How often to look for new messages comes from the settings (half a second unless changed).
        private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan OnlineWindow = TimeSpan.FromSeconds(35);

        private static Dispatcher? _ui;
        private static Timer? _timer;
        private static ChatStore? _store;
        private static int _busy, _ticks;
        // Everything else (who's online, new people in a room, pins, read marks) is read every few seconds, or straight
        // away when the server says something changed; new messages are read on every tick.
        private static readonly TimeSpan FullRead = TimeSpan.FromSeconds(5);
        // No new messages for a minute: read every 2 s instead (until the next message, or you send one).
        private static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(1), QuietRate = TimeSpan.FromSeconds(2);
        private static DateTime _lastFull = DateTime.MinValue, _lastNews = DateTime.UtcNow;
        private static volatile bool _readAll = true;
        private static TimeSpan _period;
        private static DateTime _lastHeartbeat = DateTime.MinValue;
        private static List<OnlinePerson> _everyone = new();
        private static HashSet<string> _onlineUsers = new(StringComparer.OrdinalIgnoreCase);
        private static bool _firstOnline = true;

        public static CiSettings Settings { get; private set; } = new();
        public static List<Room> Rooms { get; } = new();
        public static string? Problem { get; private set; } = "Starting...";
        public static string? CurrentJobRoom { get; private set; }

        /// <summary>Your work email (sign-in name), from Windows; shared so friends can find you in Teams.</summary>
        public static string? MyEmail { get; } = Upn();

        public static event Action<Room>? RoomAdded;
        public static event Action<Room>? RoomLoaded;
        public static event Action<Room, ChatMessage>? MessageAdded;
        public static event Action<Room>? OnlineChanged;
        public static event Action? StatusChanged;
        /// <summary>A message from someone else (for pop-ups).</summary>
        public static event Action<Room, ChatMessage>? Incoming;
        /// <summary>A job room became current (the palette switches to it).</summary>
        public static event Action<Room>? JobRoomActivated;
        /// <summary>Your friends list, or what your friends are up to, changed.</summary>
        public static event Action? FriendsChanged;
        /// <summary>A message in a room was edited or deleted (the palette redraws that room).</summary>
        public static event Action<Room>? MessageChanged;

        /// <summary>A room's pinned messages changed.</summary>
        public static event Action<Room>? PinsChanged;

        /// <summary>A chat tab was closed or reopened.</summary>
        public static event Action? RoomsChanged;

        /// <summary>Someone else has one of the drawings you have open (raised once per person and drawing).</summary>
        /// <summary>Someone opened a drawing in a job you're working in (or the very drawing you have open).</summary>
        public static event Action<JobAlerts.Alert>? SharedDrawing;

        /// <summary>A friend just came online.</summary>
        public static event Action<Friend>? FriendCameOnline;

        public static void Start()
        {
            _ui = Dispatcher.CurrentDispatcher;
            AddRoom(Core.Rooms.Lobby);
            AcApp.DocumentManager.DocumentActivated += (_, e) => { JoinJobRoom(e.Document?.Name, reopen: false); SayOnlineSoon(); };
            AcApp.DocumentManager.DocumentCreated += (_, _) => NoteOpenDrawings();
            AcApp.DocumentManager.DocumentDestroyed += (_, _) => NoteOpenDrawings();
            NoteOpenDrawings();
            AcApp.DocumentManager.DocumentCreated += (_, e) => JoinJobRoom(e.Document?.Name, reopen: true); // opening a job drawing reopens its chat
            Reload();
            JoinJobRoom(AcApp.DocumentManager.MdiActiveDocument?.Name, reopen: false);
        }

        /// <summary>(Re)reads the settings and reconnects to the folder.</summary>
        public static void Reload()
        {
            Settings = CiSettings.Load();
            _timer?.Dispose();
            _store = null;
            foreach (Room r in Rooms.Where(r => !r.IsTeams)) { r.Loaded = false; r.Messages.Clear(); }
            FriendsChanged?.Invoke();
            if (string.IsNullOrWhiteSpace(Settings.Folder))
            {
                SetProblem("No CoWork folder set - run CWFOLDER");
                return;
            }
            _store = new ChatStore(Settings.Folder!, Environment.UserName, Settings.Name, Environment.MachineName);
            _lastHeartbeat = DateTime.MinValue;
            _readAll = true;
            _lastNews = DateTime.UtcNow;
            _period = Settings.ChatRefresh;
            _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, _period);
            ServerLink.Start();
            // Once a session: forget people who haven't been on for 90 days.
            ChatStore tidy = _store;
            System.Threading.Tasks.Task.Run(() =>
            {
                try { if (tidy.TidyOnline() is int n and > 0) CoWork.Core.Log.Info($"Tidied {n} people not seen for 90 days"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoWork.Core.Log.Swallowed(ex); }
            });
        }

        public static void Stop()
        {
            _timer?.Dispose();
            _timer = null;
            try { _store?.SayOffline(); } catch (System.Exception swallowed) { CoWork.Core.Log.Swallowed(swallowed); }
            ServerLink.Stop(); // the server tells everyone you've gone, and they read the folder again
        }

        public static string DataFolder => Settings.Folder ?? "";
        public static bool Connected => Problem == null;

        public static Room AddRoom(string id)
        {
            Room? r = Rooms.FirstOrDefault(x => x.Id == id);
            if (r != null) return r;
            r = new Room(id) { Hidden = id != Core.Rooms.Lobby && Settings.HiddenRooms?.Contains(id) == true };
            Rooms.Add(r);
            RoomAdded?.Invoke(r);
            SayOnlineSoon(); // tell others we're in it
            return r;
        }

        /// <summary>A Teams chat with a friend, as a room (see <see cref="TeamsLink"/>).</summary>
        public static Room AddTeamsRoom(Friend f, string chatId)
        {
            string id = "teams-" + Core.Rooms.Safe(f.User);
            Room? r = Rooms.FirstOrDefault(x => x.Id == id);
            if (r != null) return r;
            r = new Room(id) { TeamsChatId = chatId, TeamsFriend = f };
            if (Settings.HiddenRooms?.Contains(id) == true) SetHidden(r, false); // you asked for it: show it
            Rooms.Add(r);
            RoomAdded?.Invoke(r);
            return r;
        }

        /// <summary>Your private chat with someone (it appears for them as soon as you send something).</summary>
        public static Room OpenPrivate(string user)
        {
            Room r = AddRoom(Core.Rooms.Private(Environment.UserName, user));
            if (r.Hidden) SetHidden(r, false);
            return r;
        }

        /// <summary>Closes a chat tab (or reopens it). The history isn't touched; General can't be closed.</summary>
        public static void SetHidden(Room r, bool hidden)
        {
            if (r.Id == Core.Rooms.Lobby || r.Hidden == hidden) return;
            r.Hidden = hidden;
            if (hidden) r.Unread = 0;
            CiSettings mine = CiSettings.LoadUserOnly();
            var list = mine.HiddenRooms ?? new List<string>();
            list.RemoveAll(x => x == r.Id);
            if (hidden) list.Add(r.Id);
            mine.HiddenRooms = list.Count > 0 ? list : null;
            mine.Save();
            Settings.HiddenRooms = mine.HiddenRooms;
            RoomsChanged?.Invoke();
        }

        public static string TitleOf(Room r)
        {
            if (r.TeamsFriend is { } tf) return "Teams: " + tf.Name;
            if (Core.Rooms.OtherPerson(r.Id, Environment.UserName) is { } other) return "@" + NameOf(other);
            return Core.Rooms.Title(r.Id);
        }

        /// <summary>A person's display name from their login (friends list first, then what they last told us).</summary>
        public static string NameOf(string user)
        {
            string safe = Core.Rooms.Safe(user);
            Friend? f = Settings.Friends.FirstOrDefault(x => Core.Rooms.Safe(x.User) == safe);
            if (f != null) return f.Name;
            OnlinePerson? p = _everyone.FirstOrDefault(x => Core.Rooms.Safe(x.User) == safe);
            return p?.Name ?? user;
        }

        private static void JoinJobRoom(string? drawing, bool reopen)
        {
            string? job = Core.Rooms.ForDrawing(drawing);
            if (job == null) return;
            CurrentJobRoom = job;
            Room r = AddRoom(job);
            if (reopen && r.Hidden) SetHidden(r, false);
            JobRoomActivated?.Invoke(r);
        }

        /// <summary>Sends a message in a room, noting the drawing it was sent from.</summary>
        public static bool Send(Room room, string text, MessageButton? button = null)
        {
            if (text.Trim().Length == 0) return false;
            if (room.IsTeams)
            {
                if (!TeamsLink.SignedIn) return false;
                TeamsLink.Send(room, text.Trim());
                return true;
            }
            ChatStore? store = _store;
            if (store == null) return false;
            string? drawing = null;
            try
            {
                string? name = AcApp.DocumentManager.MdiActiveDocument?.Name;
                if (name != null && Path.IsPathRooted(name)) drawing = name;
            }
            catch (System.Exception swallowed) { CoWork.Core.Log.Swallowed(swallowed); }
            try
            {
                ChatMessage m = store.Post(room.Id, text, drawing, button);
                _lastNews = DateTime.UtcNow; // you're chatting: read at the usual rate again
                ServerLink.Poke("chat:" + room.Id);
                AddMessages(room, new List<ChatMessage> { m });
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetProblem("Can't write to the CoWork folder: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------ edit, delete, pin, busy

        public static void Edit(Room room, ChatMessage m, string text)
        {
            if (room.IsTeams || _store == null || !IsMine(m) || text.Trim().Length == 0) return;
            try { AddMessages(room, new List<ChatMessage> { _store.Edit(room.Id, m.Id, text) }); ServerLink.Poke("chat:" + room.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetProblem("Couldn't save the edit: " + ex.Message); }
        }

        public static void Delete(Room room, ChatMessage m)
        {
            if (room.IsTeams || _store == null || !IsMine(m)) return;
            try { AddMessages(room, new List<ChatMessage> { _store.Delete(room.Id, m.Id) }); ServerLink.Poke("chat:" + room.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetProblem("Couldn't delete it: " + ex.Message); }
        }

        public static void Pin(Room room, ChatMessage m, bool pinned) => Pin(room, m.Id, m, pinned);

        // ------------------------------------------------------------------ reactions, read receipts, typing

        /// <summary>Raised (UI thread) when someone starts or stops typing in a room, or reads a private chat.</summary>
        public static event Action<Room>? TypingChanged;
        public static event Action<Room>? ReadChanged;

        /// <summary>React to a message (again takes it back).</summary>
        public static void React(Room room, ChatMessage m, string emoji)
        {
            if (room.IsTeams || _store == null) return;
            try { AddMessages(room, new List<ChatMessage> { _store.React(room.Id, m.Id, emoji) }); ServerLink.Poke("chat:" + room.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetProblem("Couldn't save the reaction: " + ex.Message); }
        }

        /// <summary>You're looking at this room: note you've read it up to its newest message (in the background).</summary>
        public static void MarkRead(Room room)
        {
            ChatStore? store = _store;
            if (store == null || room.IsTeams || room.Messages.Count == 0) return;
            DateTimeOffset upTo = room.Messages[^1].Time;
            if (room.ReadBy.TryGetValue(ChatStore.FileOf(Environment.UserName), out DateTimeOffset mine) && mine >= upTo) return;
            room.ReadBy[ChatStore.FileOf(Environment.UserName)] = upTo;
            string id = room.Id;
            System.Threading.Tasks.Task.Run(() =>
            {
                try { store.MarkRead(id, upTo); ServerLink.Poke("read:" + id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoWork.Core.Log.Swallowed(ex); }
            });
        }

        /// <summary>When the other person in a private chat last read it (null if not yet / not private).</summary>
        public static DateTimeOffset? SeenByOther(Room room)
        {
            if (!Core.Rooms.IsPrivate(room.Id) || Core.Rooms.OtherPerson(room.Id, Environment.UserName) is not { } other) return null;
            return room.ReadBy.TryGetValue(ChatStore.FileOf(other), out DateTimeOffset t) ? t : null;
        }

        private static DateTime _lastTypingSent;

        /// <summary>You're typing in a room: tell the others (at most every 2.5 s; needs the server).</summary>
        public static void Typing(Room room)
        {
            if (room.IsTeams || DateTime.UtcNow - _lastTypingSent < TimeSpan.FromSeconds(2.5)) return;
            _lastTypingSent = DateTime.UtcNow;
            ServerLink.Client?.SendTyping(room.Id);
        }

        /// <summary>Someone else is typing (from the server, any thread).</summary>
        public static void SomeoneTyping(string roomId, string user, string name)
        {
            if (string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase)) return;
            Ui(() =>
            {
                Room? r;
                lock (Rooms) r = Rooms.FirstOrDefault(x => x.Id == roomId);
                if (r == null) return;
                r.Typing[name.Length > 0 ? name : user] = DateTime.UtcNow.AddSeconds(4);
                TypingChanged?.Invoke(r);
                var clear = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
                clear.Tick += (_, _) =>
                {
                    clear.Stop();
                    foreach (string k in r.Typing.Where(kv => kv.Value < DateTime.UtcNow).Select(kv => kv.Key).ToList()) r.Typing.Remove(k);
                    TypingChanged?.Invoke(r);
                };
                clear.Start();
            });
        }

        /// <summary>Stops showing "typing" for someone whose message just arrived.</summary>
        private static void StoppedTyping(Room r, string name)
        {
            if (r.Typing.Remove(name)) TypingChanged?.Invoke(r);
        }

        public static void Unpin(Room room, PinEvent pin) =>
            Pin(room, pin.Id, new ChatMessage(pin.Id, room.Id, "", pin.Author, pin.Posted, pin.Text), false);

        private static void Pin(Room room, string id, ChatMessage m, bool pinned)
        {
            if (room.IsTeams || _store == null) return;
            try
            {
                _store.Pin(room.Id, m, pinned);
                ServerLink.Poke("pins:" + room.Id);
                room.Pins = _store.Pins(room.Id);
                PinsChanged?.Invoke(room);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetProblem("Couldn't pin it: " + ex.Message); }
        }

        /// <summary>Do not disturb until a time (null = off). Pop-ups pause; friends see you're busy.</summary>
        public static void SetBusy(DateTimeOffset? until)
        {
            CiSettings mine = CiSettings.LoadUserOnly();
            mine.BusyUntil = until;
            mine.Save();
            Settings.BusyUntil = until;
            SayOnlineSoon();
            CoWork.Core.Log.Info(until == null ? "Do not disturb off" : $"Do not disturb until {until.Value.LocalDateTime:HH:mm}");
            FriendsChanged?.Invoke();
            StatusChanged?.Invoke();
        }

        /// <summary>Someone's busy-until time, if they're busy now.</summary>
        public static DateTimeOffset? BusyUntil(string user) =>
            LastSeenOf(user) is { } p && IsOnline(user) && p.IsBusy(DateTimeOffset.UtcNow) ? p.BusyUntil : null;

        // ------------------------------------------------------------------ friends

        public static Friend? FriendOf(string user) =>
            Settings.Friends.FirstOrDefault(f => string.Equals(f.User, user, StringComparison.OrdinalIgnoreCase));

        public static bool AddFriend(string user, string name, string? email)
        {
            CiSettings mine = CiSettings.LoadUserOnly();
            bool added = mine.AddFriend(new Friend(user, name, email));
            mine.Save();
            Settings.Friends = mine.Friends;
            FriendsChanged?.Invoke();
            return added;
        }

        public static void RemoveFriend(string user)
        {
            CiSettings mine = CiSettings.LoadUserOnly();
            mine.RemoveFriend(user);
            mine.Save();
            Settings.Friends = mine.Friends;
            FriendsChanged?.Invoke();
        }

        public static void SetFriendAlerts(bool on)
        {
            CiSettings mine = CiSettings.LoadUserOnly();
            mine.FriendAlerts = on;
            mine.Save();
            Settings.FriendAlerts = on;
        }

        /// <summary>The latest note from someone (online or not), for "last seen", their drawing and email.</summary>
        public static OnlinePerson? LastSeenOf(string user) =>
            _everyone.FirstOrDefault(p => string.Equals(p.User, user, StringComparison.OrdinalIgnoreCase));

        public static bool IsOnline(string user) => _onlineUsers.Contains(user);

        // ------------------------------------------------------------------ who has this drawing open

        private static volatile string[] _openDrawings = Array.Empty<string>();

        /// <summary>The drawings open on this PC (network paths).</summary>
        public static IReadOnlyList<string> OpenDrawings => _openDrawings;
        private static HashSet<string> _overlaps = new();

        /// <summary>The network paths of the drawings open here (kept up to date on the UI thread).</summary>
        private static void NoteOpenDrawings()
        {
            try
            {
                _openDrawings = AcApp.DocumentManager.Cast<Autodesk.AutoCAD.ApplicationServices.Document>()
                    .Where(d => Path.IsPathRooted(d.Name)).Select(d => LiveDrafting.Unc(d.Name)).ToArray();
                SayOnlineSoon(); // tell others straight away
            }
            catch (Exception ex) { CoWork.Core.Log.Swallowed(ex); }
        }

        /// <summary>Who else (online now) has this drawing open.</summary>
        public static List<OnlinePerson> OthersIn(string drawing)
        {
            string unc = Path.IsPathRooted(drawing) ? LiveDrafting.Unc(drawing) : drawing;
            return OnlineNow.Where(p => p.HasOpen(unc)).ToList();
        }

        /// <summary>Everyone who's online right now (for adding friends).</summary>
        public static IEnumerable<OnlinePerson> OnlineNow =>
            _everyone.Where(p => _onlineUsers.Contains(p.User) && !string.Equals(p.User, Environment.UserName, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------ background

        private static void Tick()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) { _again = true; return; }
            ChatStore? store = _store;
            try
            {
                if (store == null) return;
                if (!Directory.Exists(Settings.Folder))
                {
                    // First person on: make the folder, as long as the place it goes exists (so a typo isn't made real).
                    string? parent = Path.GetDirectoryName(Settings.Folder!.TrimEnd('\\', '/'));
                    if (parent == null || !Directory.Exists(parent)) throw new DirectoryNotFoundException("Can't reach " + (parent ?? Settings.Folder));
                    Directory.CreateDirectory(Settings.Folder);
                }
                _ticks++;
                DateTime now = DateTime.UtcNow;
                bool all = _readAll || now - _lastFull >= FullRead;
                if (all) { _readAll = false; _lastFull = now; }
                Room[] rooms;
                lock (Rooms) rooms = Rooms.Where(r => !r.IsTeams).ToArray();
                foreach (Room r in rooms)
                {
                    if (!r.Loaded)
                    {
                        List<ChatMessage> history = store.History(r.Id);
                        r.Loaded = true; // so the next tick reads only what's new
                        Ui(() => OnHistory(r, history));
                    }
                    else
                    {
                        List<ChatMessage> fresh = store.ReadNew(r.Id, rescan: all);
                        if (fresh.Count > 0) { _lastNews = now; Ui(() => AddMessages(r, fresh)); }
                    }
                }
                if (all)
                {
                    // Private chats someone started with you.
                    foreach (string id in store.PrivateRoomsForMe())
                        if (rooms.All(r => r.Id != id)) Ui(() => AddRoom(id));
                }
                if (Settings.BusyUntil is { } busy && busy <= DateTimeOffset.UtcNow) Ui(() => SetBusy(null)); // ran out
                if (all)
                    foreach (Room r in rooms.Where(r => r.Loaded && Core.Rooms.IsPrivate(r.Id)))
                    {
                        Dictionary<string, DateTimeOffset> marks = store.ReadMarks(r.Id);
                        if (marks.Count != r.ReadBy.Count || marks.Any(kv => !r.ReadBy.TryGetValue(kv.Key, out var t) || t != kv.Value))
                            Ui(() => { r.ReadBy = marks; ReadChanged?.Invoke(r); });
                    }
                if (all)
                    foreach (Room r in rooms.Where(r => r.Loaded))
                    {
                        List<PinEvent> pins = store.Pins(r.Id);
                        if (string.Join("|", pins.Select(p => p.Id)) != string.Join("|", r.Pins.Select(p => p.Id)))
                            Ui(() => { r.Pins = pins; PinsChanged?.Invoke(r); });
                    }
                if (DateTime.UtcNow - _lastHeartbeat > Heartbeat)
                {
                    bool news = _lastHeartbeat == DateTime.MinValue; // something about you changed, not just the regular heartbeat
                    _lastHeartbeat = DateTime.UtcNow;
                    string? drawing = null;
                    try { drawing = Path.GetFileName(AcApp.DocumentManager.MdiActiveDocument?.Name); } catch (System.Exception swallowed) { CoWork.Core.Log.Swallowed(swallowed); }
                    store.SayOnline(rooms.Select(r => r.Id), drawing, LiveDrafting.SessionId, MyEmail, TeamsLink.Me?.Id, _openDrawings,
                        Settings.IsBusy ? Settings.BusyUntil : null);
                    if (news) ServerLink.Poke("online");
                }
                if (all)
                {
                    List<OnlinePerson> everyone = store.LastSeen();
                    Ui(() => OnPeople(everyone));
                }
                if (Problem != null) Ui(() => SetProblem(null));
            }
            catch (Exception ex)
            {
                CoWork.Core.Log.Swallowed(ex);
                string msg = ex is UnauthorizedAccessException ? "No permission to use the CoWork folder" : ex.Message;
                Ui(() => SetProblem(msg));
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
                if (_again) { _again = false; Nudge(); } // a change arrived while reading: read again
                else if (Period != _period) { try { _period = Period; _timer?.Change(_period, _period); } catch (ObjectDisposedException) { } }
            }
        }

        private static volatile bool _again;

        /// <summary>How often the folder is read: the usual rate, or every 3 s as a backstop while the server tells us of changes.</summary>
        private static TimeSpan Period => ServerLink.Connected && Settings.ChatRefresh < TimeSpan.FromSeconds(3) ? TimeSpan.FromSeconds(3)
            : DateTime.UtcNow - _lastNews > QuietAfter && Settings.ChatRefresh < QuietRate ? QuietRate : Settings.ChatRefresh;

        /// <summary>Something changed (the server said so): read the folder now.</summary>
        public static void Nudge()
        {
            _readAll = true;
            try { _period = Period; _timer?.Change(TimeSpan.Zero, _period); } catch (ObjectDisposedException) { }
        }

        /// <summary>The server connected or dropped: switch read rate.</summary>
        public static void Retime() => Nudge();

        /// <summary>Tell others about you (online, drawing, busy) on the next read, straight away.</summary>
        private static void SayOnlineSoon()
        {
            _lastHeartbeat = DateTime.MinValue;
            Nudge();
        }

        private static void Ui(Action a) => _ui?.BeginInvoke(new Action(() => { try { a(); } catch (System.Exception swallowed) { CoWork.Core.Log.Swallowed(swallowed); } }));

        private static void SetProblem(string? p)
        {
            if (p == Problem) return;
            Problem = p;
            StatusChanged?.Invoke();
        }

        private static void OnHistory(Room r, List<ChatMessage> list)
        {
            r.Messages.Clear();
            r.Messages.AddRange(list);
            RoomLoaded?.Invoke(r);
        }

        /// <summary>Adds messages to a room (skipping ones it has), raising events for the palette and pop-ups.</summary>
        public static void AddMessages(Room r, List<ChatMessage> list)
        {
            bool first = r.IsTeams && !r.Loaded;
            foreach (ChatMessage m in list)
            {
                if (m.IsChange)
                {
                    // An edit or delete (only the author's count): change the message in place, quietly.
                    if (ChatView.Apply(r.Messages, m) != null) MessageChanged?.Invoke(r);
                    continue;
                }
                if (r.Messages.Any(x => x.Id == m.Id)) continue;
                r.Messages.Add(m);
                StoppedTyping(r, m.Name);
                if (r.Messages.Count > 500) r.Messages.RemoveAt(0);
                MessageAdded?.Invoke(r, m);
                if (first || IsMine(m)) continue;
                if (r.Hidden)
                {
                    // A closed chat stays quiet - unless it's just the two of you, or you're @mentioned.
                    if (!r.IsOneToOne && !MentionsMe(m)) continue;
                    SetHidden(r, false);
                }
                Incoming?.Invoke(r, m);
            }
            if (first) { r.Loaded = true; RoomLoaded?.Invoke(r); }
        }

        private static string _peopleSig = "";
        private static bool _firstPeople = true; // don't list everyone already in your job the moment CoWork starts

        private static void OnPeople(List<OnlinePerson> everyone)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var online = everyone.Where(p => !p.Left && now - p.Seen < OnlineWindow).ToList();
            var onlineUsers = new HashSet<string>(online.Select(p => p.User), StringComparer.OrdinalIgnoreCase);

            // Pop up for friends who weren't online last time (not for everyone already on when you start).
            if (!_firstOnline && Settings.FriendAlerts)
                foreach (Friend f in Settings.Friends)
                    if (onlineUsers.Contains(f.User) && !_onlineUsers.Contains(f.User)) FriendCameOnline?.Invoke(f);
            _firstOnline = false;

            _everyone = everyone;
            _onlineUsers = onlineUsers;

            // Someone opened a drawing in a job you're working in: say so once per drawing (again if they close and
            // reopen it). People in other jobs are never mentioned.
            var overlaps = new HashSet<string>();
            foreach (JobAlerts.Alert a in JobAlerts.Find(_openDrawings, online, Environment.UserName))
            {
                overlaps.Add(a.Key);
                if (!_overlaps.Contains(a.Key) && !_firstPeople) SharedDrawing?.Invoke(a);
            }
            _overlaps = overlaps;
            _firstPeople = false;
            string sig = string.Join("|", online.Select(p => $"{p.User}/{p.Name}/{string.Join(",", p.Rooms)}/{p.Drawing}/{p.LiveSession}"));
            if (sig == _peopleSig) return;
            _peopleSig = sig;
            foreach (Room r in Rooms)
            {
                r.Online = online.Where(p => p.Rooms.Contains(r.Id)).ToList();
                OnlineChanged?.Invoke(r);
            }
            FriendsChanged?.Invoke();
        }

        /// <summary>Whether a message @mentions you (it pops up even with pop-ups off).</summary>
        public static bool MentionsMe(ChatMessage m) => !IsMine(m) && Mentions.IsFor(m.Text, Environment.UserName, Settings.Name);

        /// <summary>People you can @mention: friends and everyone who's been on, by name.</summary>
        public static List<(string Name, string User)> MentionCandidates()
        {
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (OnlinePerson p in _everyone) all[p.User] = p.Name;
            foreach (Friend f in Settings.Friends) all[f.User] = f.Name;
            all.Remove(Environment.UserName);
            return all.Select(kv => (kv.Value, kv.Key))
                .OrderByDescending(x => _onlineUsers.Contains(x.Key)).ThenBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                .Select(x => (x.Value, x.Key)).ToList();
        }

        public static bool IsMine(ChatMessage m) => string.Equals(m.User, Environment.UserName, StringComparison.OrdinalIgnoreCase);

        [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserNameEx(int nameFormat, StringBuilder name, ref uint size);

        /// <summary>The Windows sign-in name (user principal name), usually the work email on a company PC.</summary>
        private static string? Upn()
        {
            try
            {
                var sb = new StringBuilder(256);
                uint size = (uint)sb.Capacity;
                return GetUserNameEx(8, sb, ref size) && sb.ToString().Contains('@') ? sb.ToString() : null;
            }
            catch { return null; }
        }
    }
}
