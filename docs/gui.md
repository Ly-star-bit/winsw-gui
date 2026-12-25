# Graphical console

`WinSW.Gui` is a desktop companion for the wrapper. It finds every service on the machine
that is hosted by a WinSW executable, shows their state live, and drives the wrapper's own
commands from buttons instead of a terminal.

It is a separate program. The wrapper binary is unchanged and does not depend on it.

## What it does

| Page | Purpose |
| --- | --- |
| **Services** | Lists WinSW-managed services with live status and process ID, the process tree of the running service, and Start / Stop / Restart / Apply config / Terminate / Uninstall. |
| **Configuration** | A form over the XML configuration file with live validation and a preview of exactly what will be written. Comments and formatting in an existing file are preserved. A configuration that is not yet a service can be installed as one from here — the bundled wrapper is placed beside it if there is not one already; a configuration that already belongs to a service can be pushed to it with `winsw refresh`. |
| **Desktop tasks** | Programs that need a real desktop — an automation robot above all — hosted in the logged-on session by a scheduled task rather than in session 0 by the service control manager, with the same configuration, logs and supervision. See [Desktop tasks](desktop-tasks.md) ([中文](desktop-tasks.zh-CN.md)). |
| **Logs** | Tails the service's log files (including rolled files) with filtering, follow mode and pause. |
| **Traffic** | What each service, and every other program, sends and receives over the network — live, or over the last hour, day, week or month, or any time between two moments — as a chart and as a list sortable by any column. Counting needs administrator rights; see *Traffic per service*. |
| **New service** | A four-step wizard: pick the program, describe the service, choose logging and recovery, then write the configuration and install it — one elevation prompt covers both install and start. Each service gets a folder of its own under an install root (`%ProgramData%\WinSW` by default, changeable in Settings), all sharing one WinSW executable in `bin`; the program's own folder is left untouched unless asked for. The first step also chooses between a Windows service and a [desktop task](desktop-tasks.md); a desktop task needs no elevation at all and installs under `%LOCALAPPDATA%\WinSW`. |

Across the pages:

- **Encoding-aware logs.** Console programs on Windows write the system code page (GBK on
  Chinese systems) unless they opt into UTF-8, and the wrapper stores their bytes verbatim.
  The viewer detects UTF-8 versus the ANSI page per file and lets you force either.
- **Windows events.** The Logs page has a tab with the Application and System log records
  about the service, which is where "why did it not start" is usually answered.
- **Careful stops.** `stop` and `restart` do not pass `--force`; if other services depend on
  the one being stopped, the GUI asks before stopping them too. A service that does not
  finish within its `stoptimeout` plus a margin is reported as stuck, with Terminate offered.
- **Uninstall** stops a running service first, and leaves it installed if it refuses to stop.
  Windows only marks a service for deletion while it is running or while a program such as
  `services.msc` has it open; the row then reads *Marked for deletion* until it is gone.
- **A changed ID is noticed.** The wrapper finds a service by the `<id>` in its configuration.
  When that is no longer the name the service was installed under, the Services page says so and
  refuses Start, Restart, Apply config and wrapper upgrades, which would miss the service or act
  on another. Stop, Terminate and Uninstall go by the installed name and keep working.
- **Background rescan** every 30 seconds picks up services installed by other tools.
- **Notifications** when a service stops without the GUI having asked it to, optionally
  with the window minimised to the tray. *Start with Windows* (Settings) adds a per-user
  sign-in entry that starts the console in the tray, so the watching begins without anyone
  remembering to open it. One console runs per sign-in: launching it again brings the running
  one forward instead of starting a second that would announce every stop twice. A launch
  with an .xml does the same and hands the file over; see *Command line and Explorer*. A
  launch of another executable or another version asks instead whether it should take the
  running one's place; see *Updates*.
- **Scheduled restarts**: the detail panel can have a service restarted every day, or on
  one day of the week, at a set time — by a task in the task scheduler (`\WinSW\Restart`),
  running as SYSTEM, so nobody needs to be signed in. It restarts only a service that is
  running, and does not force one that other services depend on. Setting or removing it
  takes one elevation prompt.
- **Light, dark or system theme**, remembered window placement, F5 / Ctrl+S / Esc. The
  window is kept within the screen it opens on: a size saved in a wider remote desktop
  session is brought down to this one's, a screen too small for the window's usual size gets
  it maximized, and a reconnect at another resolution fits it again. On a screen smaller than
  the window's minimum — 1024×768 at 125 % or 150 % — the minimum gives way to the screen, so
  that restoring down from maximized also stays on it.
- **Elevated save**: when a configuration lives somewhere a standard user cannot write, the
  file is staged and copied into place with one elevation prompt. There is also a
  "Restart as administrator" button in the rail for prompt-free sessions. Over unsaved
  changes in the editor it first asks whether to save them; the restarted console opens the
  configuration the editor was showing, as `WinSW.Gui.exe myapp.xml` would, and one that was
  watching from the tray (started with Windows) still goes to the tray when its window is
  closed.
- **Try run**: the Configuration page can launch the program with the configured arguments,
  working directory and environment as the current user, without installing anything, and
  show its output — the fastest way to find a bad path or argument. The panel also spells out
  where a try run and a service run differ (account, environment, mapped drives, desktop),
  which is where most first starts fail; **Install as a service** on the same page is the
  step after it.
- **Proxy check**: the Environment tab probes the configured `<proxy>` against a URL you name,
  in two steps — whether anything answers at the proxy's host and port, and whether a request
  through it comes back — because a proxy that is not running and a proxy that will not carry
  the request want different fixes. It runs as the signed-in user, which the hint beside it
  says: a service usually runs as another account, whose network can differ.
- **Configuration history**: before every save — from the editor or over an existing file
  from the wizard — the version on disk is copied to `%LOCALAPPDATA%\WinSW.Gui\history`,
  keeping the last 20 per configuration. *History* on the Configuration page compares any of
  them with the file as it is on disk — what restoring would bring back, what it would drop —
  and restores it from that comparison; saving puts it back, and sets aside the version it
  replaces. The
  copies belong to the Windows user who saved, and carry whatever the configuration carries.
- **Log housekeeping**: the Logs page shows how many files a service has and what they come
  to, and deletes those last written more than a chosen number of days ago (30 by default)
  after asking. Age alone decides — the file being written now is never that old — and a file
  the user may not delete goes in one elevated batch.
- **Groups**: a service can be filed under a group from the detail panel, and *Group* in the
  header shows the list under group headings, the ungrouped last. Groups are kept per user,
  not in the service's configuration, and the search box matches them.
- **Alerts to a group chat**: Settings takes a WeCom, DingTalk or Feishu robot's webhook (or
  any receiver that accepts a JSON `text` field) and a signing secret, and posts each
  unexpected stop there as well as to the tray, naming the machine. Both are stored encrypted
  to the Windows user; *Send a test* checks them. A failed send is recorded with every message
  in its chain ("no such host", a certificate the machine does not trust), and Settings shows
  when the last alert went out and how.
- **Alerts when nobody is signed in** (Settings, off by default): the console's own alerts come
  only while it runs in a signed-in session. With this on, a task in the task scheduler
  (`\WinSW\Alert`, running as SYSTEM) starts on the failures the service control manager
  records in the System log — 7031 and 7034 (stopped unexpectedly), 7000 (failed to start),
  7009 (did not start in time), 7023 and 7024 (stopped with an error) — looks the service up,
  ignores anything that is not a WinSW service, and posts to the same webhook: after a reboot
  for updates at night as well. A service failing over and over is posted once per 5 minutes,
  the next message saying how many failures were held back
  (`%ProgramData%\WinSW.Gui\alert-state.json`); each attempt is a line in
  `%ProgramData%\WinSW.Gui\alerts.log`. Turning it on or off takes one elevation prompt. The
  task works from its own copies in `%ProgramData%\WinSW.Gui\Alert`, a folder only
  administrators and SYSTEM can open: the webhook, sealed to the machine rather than to a user,
  and the console's executable, so that nothing a standard user can replace ever runs as
  SYSTEM. When the address, the secret or the console's version changes, Settings says the
  copy is out of date and offers *Apply again*. While the task is on and posts to the console's
  own webhook, the console leaves the failures it covers to it (a program that ended with exit
  code 0 is not a failure to Windows, and still posted by the console); a task still posting to
  an address or secret changed since, or another administrator's, does not silence the
  console. Tray notifications are unchanged. Applying again takes the task down first, waits up
  to a minute and a half for a run still posting with the old copy, and registers the task
  again only over a complete new one; if anything fails on the way the task is left off, so
  the console posts, and Settings says why. SYSTEM has no per-user proxy, so it has to reach
  the robot's host directly.
- **Action log**: every start, stop, restart, uninstall, upgrade, install, schedule change
  and configuration save made from the console is recorded, one tab-separated line each —
  time, user, action, target, outcome — in `%LOCALAPPDATA%\WinSW.Gui\actions.log`, set aside
  as `actions.1.log` past 1 MB. Settings has a button that opens it.
- **Settings file**: the console's own preferences — language, theme, groups, alert webhook,
  install roots, window placement — are kept per user in
  `%LOCALAPPDATA%\WinSW.Gui\settings.json`, written to a temporary file beside it and then
  swapped in, so a write cut short leaves the previous file whole. A file that cannot be
  used is not written over with the defaults: it is moved aside to `settings.bad.json`, the
  console starts with its defaults, the Settings page says so and the reason goes to the
  error log. When it cannot even be moved (another program holding it), it is left alone and
  not written for that session.
- **Error log**: the console's own failures — what reaches the "unexpected error" dialog, a
  crash that closes it, and a background task that failed with nobody waiting for it — are
  appended to `%LOCALAPPDATA%\WinSW.Gui\errors.log` with the time, the console, Windows and
  .NET versions, and the full exception with its stack trace; set aside as `errors.1.log`
  past 1 MB, and opened from Settings like the action log. It is the file to send when the
  console misbehaves. Only one error dialog is shown at a time: failures that arrive while it
  is open are counted and the count given when it is dismissed. Those come from the console's
  own background work — the dialog is modal — so their repeats in the next 10 minutes are
  only recorded; a command that fails is still answered every time.
- **Full configuration coverage**: lifecycle hooks (`prestart` … `poststop`), network drive
  mappings, and the `<extensions>` element as raw XML. The preview pane can also be switched
  to a raw XML editor and applied back to the form; the form is locked meanwhile, and saving,
  installing or trying the configuration takes the text along without a separate *Apply*.
- **Values the wrapper would stop at**: a log mode, failure action, priority or start mode it
  does not know is listed as a problem before the file is saved. A switch written as `yes` or
  `1`, or a `Roll` in place of `roll`, is read as what it was meant to be, with a note that the
  file itself still says otherwise until it is saved; *Save & apply* and *Install* write it first.
- **Runtime metrics** in the detail panel: uptime, CPU, memory, handles, last exit code, a
  CPU sparkline and a memory line covering the last hour at one point a minute — drawn from
  zero, so a leak shows as a climb and a wobble stays a wobble — plus what the service
  depends on and what depends on it.
- **Traffic per service**: the Traffic page adds up what a service's wrapper and every process
  under it send and receive, TCP and UDP, IPv4 and IPv6. The chips along the top choose the time:
  *Live* is the last five minutes, with the rates now and the sums since counting began; the
  others show the average rate, the peak and the amount over that time. *Show other programs*
  lists what no service started as well, by the name of the executable, with the process IDs
  under it. *List each process*, in the live figures, has a row for every process instead, with
  its PID, the service it belongs to, the full path of the file it runs — for Python, Node, Java
  and other interpreters the script and not the interpreter, so with eight processes called
  `python.exe`, this is how to find the one Resource Monitor shows — and its working directory. A
  process that ends stays in the list, marked as ended, until *Reset* (the 200 with the most
  traffic). Over a time gone by the same box reads *List each file*: a row for each file run in
  each working directory, however often it was started. Select a row to have its file, directory
  and command line written out over the chart, to copy, or to open in Explorer. The directory is
  read from the process's own memory, which is not done to Windows' own programs other than
  interpreters. Searching for a PID finds the row it is in either way. Click a row to see it
  alone in the chart, a column heading to sort by it and again to reverse the order. Windows
  keeps no such figures, so they are counted from the kernel's own network events, which has
  consequences:
    - Reading them takes administrator rights (or membership of *Performance Log Users*);
      without them the page offers to restart the console as administrator. The history can be
      looked at without them.
    - There is a history only of the time the console was counting in. Counting starts when the
      page is first opened, goes on behind other pages and in the tray, and starts by itself
      with every later run of the console, until *Stop counting*. A time it was not counting in
      is a gap in the chart, not a zero.
    - The history is kept under `%LOCALAPPDATA%\WinSW.Gui\traffic`: a week to the minute, then
      a year to the hour. It holds names of services and executables, the paths of the files they
      ran and of their working directories, and amounts; no addresses and no command lines. What
      was recorded before the files were has its traffic under *file not known*. *Reset* starts the
      live sums over and leaves the history alone; to delete the history, stop counting and delete
      the folder.
    - The figures are the data itself, without TCP and IP headers and retransmissions, so a
      network card's own counters read somewhat higher.
    - Programs on the machine talking to each other (127.0.0.1, or the machine's own address)
      are counted, as Resource Monitor counts them, once for the one that sent and once for the
      one that received. Clear *Include traffic within this machine* to see only what left the
      machine or came in; a program with nothing else then leaves the list.
    - The history is kept by name, so single processes are in the live figures only. One that
      has ended leaves the list; its traffic stays in the sums of its service or program.
      Passwords and tokens that can be recognised in the arguments are masked.
    - A script given by a relative path is looked for in the process's working directory, and
      `python -m` and `uvicorn main:app` by the module's name there. A worker started by
      Python's `multiprocessing` goes by its parent's script. Where no file is found —
      `python -c`, a module installed with pip, a directory that may not be read — the row has
      the arguments and the directory instead.
    - Some traffic cannot be put down to a service and is listed among the other programs: what
      Windows carries itself for programs built on HTTP.sys (.NET's `HttpListener`) and for
      file shares, under *System*, and that of a child process that started and ended within a
      few seconds, between two looks at the process list.
    - Desktop tasks are not told apart: what they run is among the other programs.
- **A program left running**: a service reads as stopped once its wrapper has gone, whatever
  became of the program the wrapper started. When that program is still up — typically after
  the wrapper crashed or was ended from Task Manager — the row carries a marker and the detail
  panel names it with its PID, and with the process that started it: when that is still
  running, it is what brings the program back after it is ended; when it has exited, the
  program was simply left behind. A button ends it (and what it started) after asking; Start
  then runs it under the service again. When the parent is still running — uvicorn's main
  process restarting a worker, a script looping over the program — a second button ends the
  parent and everything under it, since ending the program alone only has the parent start
  another. It is never offered for Windows' own processes (explorer, svchost, services and the
  like). It is found either as a process the console saw
  under the service's wrapper while it ran, or by the executable's full path when that can be
  read. A program named bare in the configuration (`java`, `python`) is only found the first
  way, and nothing under a WinSW wrapper or started by the console's own try run is claimed.
- **A change that is not running yet**: the wrapper reads its configuration once, at start,
  and `winsw refresh` pushes only what the service control manager holds. When the file has
  been written since the running process started, the row carries a marker and the detail
  panel says so, with a Restart button beside it.
- **Batch operations**: Ctrl/Shift-select several services and start, stop or restart them
  under one elevation prompt.
- **Clone**: the wizard can start from an existing service; it can also brand the wrapper
  (`winsw customize`) so the service appears under its own name in Task Manager.
- **Export**: copies the wrapper, the configuration and a generated `install.ps1` to a folder
  for a machine without the GUI.
- **Diagnostics bundle**: one zip with the configuration, log tails, Windows events and
  versions, for bug reports.
- **Wrapper upgrades**: the detail panel compares an installed service's wrapper against the
  one bundled with the console and can swap it in, with no network involved. Services under
  the install root share one executable, so the upgrade is a group operation — stop them all,
  replace the file once, start the ones that were running — under a single prompt. A running
  process locks its own image, so the steps are chained unconditionally: a copy that fails
  leaves the services as it found them rather than stopped, and success is judged afterwards
  from the file's own version. Crossing a major version, or replacing a self-contained
  wrapper with the bundled .NET Framework build, is called out in the confirmation.
- **Remote**: services on another computer, through the SCM's RPC interface, with your
  current credentials — their status, and Start, Stop and Restart for the selected one, which
  are the service control manager's own operations and need nothing installed there. Stop does
  not take dependent services down with it; the other machine refuses, and the page says so.
  Installing or changing a configuration there still needs the wrapper on that machine.
- **Command line and Explorer**: `WinSW.Gui.exe myapp.xml` opens that service (or the file in
  the editor if it is not installed); an optional "Open in WinSW" verb on .xml files is
  registered per user from the rail. When a console is already running in the session, the
  file is handed to it over a per-session pipe and opened there, its window brought forward,
  and the launch exits; over unsaved changes to another configuration in the editor, it
  first asks whether to save them. Only a console it cannot reach still gets a second one
  beside it: one running at another elevation than the launch (as administrator when the
  launch is not, or the other way round), or one that does not answer — hung, or an older
  version that does not listen for files (the launch waits two seconds for it). A console
  from an earlier release is first offered to be ended in the launch's favour; see *Updates*.
- **Accessibility**: high-contrast mode is honoured automatically; controls carry automation
  names for screen readers.
- **First run**: an empty dashboard offers to create the first service or open a file, and
  the wizard can download the right WinSW build for the machine and install everything
  into the program's own folder.
- **Everyday polish**: filter by clicking the stat cards, sort by status, double-click a
  service for its logs, Ctrl+C / Ctrl+wheel / wrap in the log viewer, a pick-a-service box
  on the Logs page, transient notices for action results, red borders on invalid fields,
  masked passwords with a reveal toggle, number-and-unit editors for durations, a
  collapsible icon-only rail, a resizable preview pane, and a Settings page that gathers
  language, theme, tray and the shell verb. Closing with unsaved edits asks first, and so
  does opening another configuration over them, from whichever page, or reloading the file.
- **Services keep to themselves**: the wizard installs into `<root>\<service id>\`, so the
  configuration and its logs never land in a folder something else owns — a Python or JDK
  installation whose next upgrade would take them along. One WinSW executable in `<root>\bin`
  serves them all; asking for a branded wrapper gives that service a copy of its own. The
  working directory suggested for an interpreter follows the script named in the arguments,
  not the interpreter's own folder.
- **The wrapper travels with the console**: WinSW itself is embedded in the executable, so
  the wizard installs a service on a machine that has never seen WinSW and cannot reach
  GitHub — no download, no file to hunt for. The bundled build is the 0.65 MB net462 one,
  which runs on x86, x64 and ARM64 alike against .NET Framework 4.6.2 or later; the Download and Browse buttons are still there
  for anyone who wants a specific wrapper version or the self-contained .NET build.
- **XML reference, ready for an assistant**: the Configuration page has an *XML rules*
  button that opens the complete configuration specification
  ([English](xml-config-cheatsheet.md), [中文](xml-config-cheatsheet.zh-CN.md)) inside the
  application — searchable contents, a copy button on every example, and *Copy as AI prompt*,
  which puts the specification, the file currently open in the editor and a filled-in task
  description on the clipboard. Paste that into an assistant, paste the XML it returns into
  the preview pane's raw editor, and apply it back to the form. The document is embedded in
  the executable, so it works with no network.
- **A desktop for programs that need one**: session 0 has no display, so a service cannot
  show a window, read the screen or move the mouse. The Desktop tasks page registers the
  program as a scheduled task with a logon trigger instead, which starts it in the session
  the user is logged on to. What the task starts is still the wrapper — `winsw console` —
  so the configuration, the log rotation and the stop hooks are the ones already understood
  here. Stopping asks the wrapper to shut the program down cleanly and only terminates the
  task if that runs out of time. See [Desktop tasks](desktop-tasks.md).
- **Updates**: the Settings page shows when a newer GUI release exists, and a console that
  stays open — started with Windows, say — asks again once a day. *Update now* downloads the
  release's executable of the running one's kind (self-contained x64 or arm64, or
  framework-dependent x64), checks it against the `SHA256SUMS.txt` every release carries,
  renames the running executable to `<name>.old`, puts the new one under its name and restarts
  into it; the next start deletes the `.old`. Unsaved changes in the editor are asked about
  first, and the tray watch, the sign-in entry and the Explorer verb carry on, the path being
  the same. A file that does not match the list is deleted, never started. A release without
  the list, a build from source, or a folder the user may not write to (Program Files, without
  administrator rights) is left to *Open release page* — which on Windows Server opens in
  Internet Explorer, whose enhanced security blocks the download, hence the button.
  Launching another executable or another version while a console runs — a newer download
  double-clicked beside the one in the tray — used to bring the old one forward, which looked
  like the update had worked. The running console now asks whether the new one should take its
  place and, on yes, hands over as *Update now* does, moving the sign-in entry and the Explorer
  verb to the new executable when they started the old one. A console from an earlier release
  cannot be asked; the launch finds it by its process and offers to end it — losing whatever it
  had not saved — and to take its place. Each release also carries winget manifests
  (`winget-manifests.zip`) ready for submission to winget-pkgs.

## Which executable to download

Each release carries three builds of the same console:

| File | Size | Needs |
| --- | --- | --- |
| `WinSW.Gui-win-x64.exe` | ~69 MB | nothing — the .NET runtime is inside |
| `WinSW.Gui-win-arm64.exe` | ~65 MB | nothing — the .NET runtime is inside |
| `WinSW.Gui-win-x64-framework-dependent.exe` | ~8 MB | the .NET 10 Desktop Runtime (x64) |

**On a server, use `WinSW.Gui-win-x64.exe`.** The framework-dependent build starts only where
the .NET 10 *Desktop* Runtime is installed, and a server seldom has it: the ASP.NET Core Hosting
Bundle installed for IIS does not include it, and neither does the plain .NET Runtime. Without
it the console never opens. .NET shows an English dialog asking for the runtime instead, and
its download link opens in Internet Explorer, whose Enhanced Security Configuration on a
server blocks the download. The framework-dependent build is for a machine that already has
the Desktop Runtime and keeps it patched.

The console is built on .NET 10, an LTS release supported until **14 November 2028**. Earlier
releases were built on .NET 8, whose support ends on 10 November 2026, after which Microsoft
publishes no more fixes for it, security fixes included; their framework-dependent build needs the
.NET 8 Desktop Runtime. A self-contained executable carries the runtime as it was patched when its
release was built; the framework-dependent one runs on whichever .NET 10 Desktop Runtime the
machine has.

*Update now* keeps a console to its own kind. To move from the framework-dependent build to the
self-contained one, put `WinSW.Gui-win-x64.exe` where the console is to live and start it while
the old one runs, then let it take the old one's place (see *Updates* above) — which moves the
sign-in entry and the Explorer verb to it as well, when they started the old one. `SHA256SUMS.txt`, in the same release,
lists each executable's SHA-256 for checking a download by hand.

## Icon

`src/WinSW.Gui/Assets/WinSW.Gui.ico` carries sizes 16 through 256 and is the executable's
icon, both windows' icon and the notification-area icon — one file, so they cannot drift.
It is generated by `make-icon.py` beside it, which draws a rounded square in the accent
gradient from `Palette.xaml` with a white W, thickening the stroke and dropping the padding
at 24 pixels and below. Change the script and re-run it rather than editing the binary:

```bash
cd src/WinSW.Gui/Assets && python3 make-icon.py
```

## Building

Tests live in `WinSW.Gui.Tests` (configuration round-trip, command-line splitting, log
tailing and encoding detection) and run on the Windows CI runner:

```powershell
cd src
dotnet test WinSW.Gui.Tests
```

The project targets `net10.0-windows` — the LTS release, supported until 14 November 2028;
WPF has carried a native folder picker since .NET 8 — and lives in the main solution. Building
it needs the .NET 10 SDK.
The wrapper it embeds is built from `WinSW.csproj` first; see the workflow.

```powershell
cd src
dotnet build WinSW.Gui -c Release
dotnet run --project WinSW.Gui
```

To produce one self-contained executable:

```powershell
dotnet publish WinSW.Gui -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

The result lands under `artifacts\bin\WinSW.Gui\Release\net10.0-windows\win-x64\publish\`. CI also publishes a `win-arm64` build and a framework-dependent `win-x64` one; see *Which executable to download*.

## How it finds services

The wrapper installs a service whose image path is `"<wrapper.exe>"`, optionally followed by
`"<config.xml>"`. The GUI reads that path back from
`HKLM\SYSTEM\CurrentControlSet\Services\<name>\ImagePath` for every Win32 service and claims
the ones whose configuration file exists and declares a `<service>` root. When the file is
missing but the executable's version information identifies it as WinSW, the service is
still listed, flagged as needing attention.

This works for a standard user and does not need any particular wrapper executable to be at hand,
which is why it is used instead of `winsw dev list`.

## Elevation

The GUI runs as the invoking user (`asInvoker`). Browsing, reading configuration and tailing
logs need no elevation. Each command that changes a service — install, uninstall, start, stop,
restart, refresh, kill — launches the wrapper, or `sc.exe` for an uninstall, through
ShellExecute with the `runas` verb,
so you see one UAC prompt per action. Start the GUI from an elevated prompt to avoid the
prompts altogether; the rail shows which mode you are in.

## Language

The interface is available in English, Simplified Chinese, Traditional Chinese and Japanese. The picker at the bottom of the
navigation rail switches the whole UI in place, without a restart, and the choice is remembered
in `%LOCALAPPDATA%\WinSW.Gui\settings.json`. With no saved choice the GUI follows the
Windows display language.

To add a language, copy `WinSW.Gui/Localization/Strings.en.xaml` to `Strings.<code>.xaml`,
translate the values (keep the keys and the `{n}` placeholders), and add the code to
`Localizer.Languages`.

## Notes for contributors

- The GUI does not reference `WinSW.Core`. `XmlServiceConfig`'s constructor sets process-wide
  environment variables (`BASE`, `SERVICE_ID`, every `<env>` entry), which would leak between
  the many configurations a GUI loads. `WinSW.Gui/Model/ServiceConfigModel.cs` mirrors the
  parser's element names instead and must be kept in step with it. The one exception is
  `WinSW.Core/Configuration/ProxyConfig.cs`, compiled into the GUI as a linked source file: a
  `<proxy>` element has to expand into exactly the same variables on both sides, and that type
  is deliberately free of side effects and of dependencies on the rest of the wrapper.
- Log files are discovered by scanning the log directory for `<logname>*.log`, not by
  reproducing each appender's naming, because the naming differs by mode.
- Every user-visible string is a keyed resource in `Localization/Strings.<code>.xaml`. XAML uses
  `DynamicResource`; code uses `Localizer.Get`/`Localizer.Format` and re-raises computed
  properties on `Localizer.Changed`. Hard-coded English in a view or view model is a bug.
- WPF-UI provides the Fluent styles for standard controls and the Mica window; everything
  else is defined in `WinSW.Gui/Theme/`. The GUI intentionally uses none of the library's
  resource keys, so upgrading it should not change the look.
