CoWork 1.5.1 - chat, friends and live multiplayer drafting for Civil 3D 2025 / 2026
==========================================================================

Its own tool: its own folder, settings and commands. It doesn't use or touch
TTW Chat (it refuses any folder with "TTWChat" in its path).

INSTALL (each PC)
  1. Close Civil 3D.
  2. Double-click Install-CoWork.cmd (it also removes the older
     "CivilInteractive" test version if you had it).
  3. Start Civil 3D.
  4. The CoWork strip appears docked on the right. No licence or access
     request is needed.

UPDATES ARE AUTOMATIC
  You only install once. When a new version is published, you get it the
  next time you close and reopen Civil 3D. (If the network is down, the
  last version on your PC is used.) The command line says which version
  started, e.g. "CoWork 1.2.0 (updated to 1.2.0)".
  Uninstall: close Civil 3D, double-click Uninstall-CoWork.cmd.

THE COWORK STRIP
  A slim strip of icons on the edge of the screen. Drag its title to dock
  it left or right, or float it - like Properties / Toolspace.
  Click an icon and its page slides out. It tucks away when your mouse
  leaves it - click the pin to keep it open.
    Chat      messages (red number = unread)
    Friends   who's online, what they're working on, message / join them
    CoWork    start a live session in this drawing, or join someone's
    Teams     Teams status and chats (off until IT approves it)
    -------   YOUR OWN BUTTONS: click to run. "+" adds one (any command,
              e.g. LAYISO or -PURGE A * N). Right-click one to remove it.
    Gear      settings: name, pop-ups, colours, crosshair
  Closed it? Type CW to bring it back.

COWORK (multiplayer drafting)
  1. Host: open a SAVED drawing on a network drive, CoWork icon ->
     "CoWork in <drawing>" (or type COWORK).
  2. Others: click "Join" (in the chat, on Friends or on the CoWork page).
     The drawing opens read-only for them.
  3. Draw. Changes in model space appear on everyone's screen a moment
     after each command. You see everyone's crosshair with their name.
  4. Only the host saves - their file has everyone's work in it.
  5. Leave from the CoWork page (or CWLEAVE). If the host ends it, turns
     CoWork off, closes the drawing / Civil 3D, or loses the network, every
     guest's copy closes with a "You have been disconnected" message.

  What syncs: model space objects, LAYERS (colour, linetype, on/off,
  freeze, lock...), and in Civil 3D: COGO POINTS (by point number) and
  POINT GROUPS. Not yet: alignments, surfaces, corridors.

  LOCK WHILE EDITING: what you've selected is yours until you let go.
  Others see it in your crosshair colour, "Sam is editing this", and
  can't select it. Pick your colour in Settings (gear icon).

CHAT TABS
  General = everyone. The x on a tab closes it (history is kept); "+N"
  lists closed chats to reopen. Private chats reopen when the other
  person writes; a job's chat reopens when you open one of its drawings.

CROSSHAIR COLOUR
  Settings (gear) -> pick a swatch, or "Custom colour" for a colour wheel.

COLOURS AND LOGO
  Settings (gear) -> Colours: six schemes (Slate & Mint is the default)
  or Civil 3D's greys and blue. The logo (Interlock: two brackets that
  slot together) takes its colours from the scheme - the status-bar icon
  changes straight away; the strip recolours after a restart.
  Your own status-bar icon instead: put cowork-icon.png (16 x 16,
  transparent background) or cowork-icon.ico in CoWork.bundle\Contents\
  and restart Civil 3D.

SESSIONS
  Join or Watch (view only). Hosts: View only / Let edit, Make host, Remove
  next to each guest on the CoWork page. Autosave while hosting (Settings).

SHARE A VIEW
  The pin button next to Send posts "Look here" with your zoom and selected
  objects. Others click "Go to view". CoWork also tells you when someone
  else has your drawing open.

PROBLEMS
  Settings -> "Something went wrong?" -> Send problem report.

EDIT / DELETE / PIN
  Right-click a message: edit or delete your own, or pin any message to the
  top of the chat ("📌 2 pinned").

DO NOT DISTURB (always on)
  CoWork only pops up for jobs you're working in (a drawing of that 6-digit
  job is open): that job's chat, someone opening a drawing in it, a CoWork
  session in it, or a private message from someone working in it.
  Everything else, @mentions included, just adds to the unread counts.
  Settings -> Pop-ups: untick "Do not disturb, except jobs I'm working in"
  to go back to pop-ups for every private message and @mention.
  Friends page -> "Busy 1 hour" / "Until tomorrow" (or type CWBUSY) pauses
  even your jobs' pop-ups; friends see you're busy.

@MENTIONS
  Type @Sam (or @SamSmith / @login) in a message. Typing @ suggests names.

TEAMS (OFF until IT approves it)
  Give IT TEAMS-IT-SETUP.md. When they send a tenant id and a client id,
  put them in CoWork.bundle\Contents\cowork.json ("teams"), reinstall,
  then Teams icon -> Sign in to Teams.

COMMANDS
  CWLICENSE  shows whether CoWork is available for you
  CW / CWCHAT open the strip   COWORK  start a session   CWJOIN / CWLEAVE
  CWBUSY  CWSHARE  CWFRIENDS  CWFRIEND  CWTEAMS  CWNAME  CWFOLDER  CWPOPUPS

SHARED FOLDER
  A CoWork-data folder on the network, set in
  CoWork.bundle\Contents\cowork.json ("folder"). Everyone needs
  permission to save files there; CoWork creates it if it's missing.
