# Web remote

Goal: stand in the room with an iPad or a laptop, hear the room's real speakers and see the real lights, and run,
tweak and edit the show from there. No remote desktop, and nobody radioing the show PC. This is one of VenueMagic's
biggest gaps: it has no good way to be used remotely. Decided 2026-10-29.

**The current plan is [Next](#next-a-server-and-the-same-screens-everywhere).** The sections before it are the
history of how we got there. The Svelte editor they describe (Step 3+, stages 5 and 6) was replaced by the app's own
screens in the browser.

## Decisions

- **Desktop + web remote.** The Avalonia app stays the full desktop editor. The show PC hosts a web app that
  iPads and laptops open in their browser; nothing is installed on them.
- **Everything, eventually:** run and trigger, live faders, tweaking clips, and full editing, in that order.
- **Devices:** iPad (Safari, touch first) and laptop (mouse and keyboard), plus a **simple phone view**: start and
  stop the show, the show buttons, Blackout, and a few stats (what's running, outputs OK, warnings).
- **Two roles, chosen when a device is paired (and changeable on the desktop):**
  - **Editor:** everything.
  - **Operator:** run the show and see its state (the phone view), but no edits to the show and no live faders.
- **The desktop app stays open on the show PC.** It hosts the web app; there's no separate headless host for
  now.
- **A device that disconnects leaves its live levels where they were.** They don't time out; someone releases
  them, from a device or the desktop.
- **Network:** the haunt's private Wi-Fi. Pairing a device takes a PIN shown on the show PC.
- **Sound and light stay on the show PC.** The remote is a control surface; nothing is streamed to it.

## Architecture

```
            ┌──────────────── show PC ────────────────────────────────────┐
 Avalonia ──┤                                                             │
 desktop UI │  Show server (Core)                                         │
            │   - the show (Project), edit operations, one undo history   │
 iPad ──────┤   - playback, DMX, audio, buttons (later triggers)          │
 (browser)  │   - publishes changes and live status                       │
            │  Web host (ASP.NET Core / Kestrel, in-process)              │
 laptop ────┤   - serves the web app, one WebSocket per device, pairing   │
 (browser)  └─────────────────────────────────────────────────────────────┘
```

### Step 1: one owner of the show

Today the desktop's view models edit the show model directly. About 35 `History.Execute(apply, revert)` calls in
the timeline editor capture closures, and undo lives in the app. With two editors at once, that can't work. So:

- **Edit operations become data, in Core.** There's a small set of generic operations on model objects by ID:
  - set a property;
  - insert into a list;
  - remove from a list;
  - move within a list.

  A user action, like "delete clip", which also resets start levels, is a **transaction**: a list of operations
  with a description. Each operation records the old value, so undo and redo are automatic and work for every
  client.
- **One `ShowDocument` service** owns the project, applies transactions, keeps the shared undo history (each step
  labelled with the device that made it), and raises `Changed(transaction, sequence number)`. Playback recompiles
  on changes there, instead of in the desktop's `PlaybackViewModel`.
- **The desktop moves to it first, with no visible change:** its view models submit transactions and refresh on
  `Changed`. The existing app tests are the safety net; this step is done when they all pass on the new path.
  Button edits get undo for free.
- **Drags stay local:** a drag is previewed locally and committed on release, as the timeline canvas already
  does. Only the final edit crosses the network.

### Step 2: the web host

- **Hosting:** ASP.NET Core (Kestrel) runs inside the desktop app (the desktop stays open). It listens on the LAN on a configurable port and advertises `ghostshow.local` (mDNS).
- **Pairing:** a device opens the page and enters the 6-digit PIN shown on the show PC (with a QR code holding the
  address). It then gets a long-lived token and stays paired, as an editor or an operator. The desktop lists paired devices,
  can change their role and can revoke them. The server enforces the role: an operator's edits and live levels are
  refused.
- **Protocol:** one WebSocket per device, carrying JSON messages.
  - On connect, the server sends the **show snapshot** and its sequence number.
  - Server to device: **transactions** (the same ones applied on the server) and **status** at up to 30 Hz:
    - the playhead and what's running;
    - DMX levels, only for what the device is viewing.
  - Device to server: **transactions**, **commands** (play, stop, seek, loop, buttons, Blackout, live levels) and
    what it's viewing.
  - The server is the authority. A transaction against a stale sequence number is checked (do the objects it
    touches still exist?), then applied or refused with a reason.
- **Live faders** go through `IShowCommands`, like the desktop's manual control, and aren't undo steps.

### Step 3+: the web app

- **Stack:** TypeScript, Svelte 5 and Vite, with the timeline drawn on a `<canvas>`, as the desktop draws it.
  Small and fast on an iPad. The built files are embedded in the app (`wwwroot`), so the show PC needs no
  internet and no Node. Node is only needed to build it.
- **Touch first, mouse too.** Big hit targets and pinch zoom on the timeline. Long-press works as right-click. It
  runs fullscreen when added to the Home Screen.
- **The model in TypeScript** mirrors the show JSON. Types are generated from the C# model, so they can't drift.

## Stages

Each stage is usable on its own.

1. **Show server split (Core),** in parts:
   - **1a (done):** `Core/Editing`. It has:
     - `EditOp` (Set, Insert, Remove and Move, addressed by paths) and `Transaction`;
     - `ShowDocument`, with:
       - all-or-nothing apply and per-timeline undo with merging;
       - `Changed` with version numbers, marking timelines unsaved;
       - JSON encode and decode.

     Its tests include a copy of the show kept identical by replaying the changes as JSON.
   - **1b (done):** the timeline editor's edits (about 35, the properties panel and handle groups included) go
     through `ShowDocument.Record`, each naming what it touches.
     - `EditHistory` is gone.
     - Playback recompiles a loaded timeline that changes elsewhere.
     - On a synthetic timeline with 65,000 handles, an edit takes 0.1-0.7 ms.
   - **1c (done):** the timeline tree and the show buttons go through the document. Both gain undo, and both follow
     changes made elsewhere.
     - Undo takes back the latest of the open timeline's edits and the show's.
     - The tree's folders (a sorted set) are compared as a whole and keep their case-insensitive name rule.
     - Deleted timelines close their tabs and stop playing, whoever deleted them.
   - **1d (done):** only the setup screens still change the show directly: Fixtures (patch), DMX setup (universes)
     and the custom fixture types. They re-apply the patch through `ShowSession.Apply` and have never had undo. Devices
     reload the patch when `Applied` fires. Patching from a device is now wanted, so these move too (Next, step 4).
   - Edit operations, transactions and `ShowDocument`, with the desktop moved to them.
   - Done when there's no visible change and all tests pass.
2. **Web host and pairing (done).** See [remote.md](remote.md).
   - `GhostShow.Web`: Kestrel in the app, pairing with the PIN (and QR code), and one WebSocket per device:
     - `hello`, with the snapshot;
     - `change`, with every transaction's operations;
     - `status`, at up to 20 Hz.
   - View → Remote Access…: the switch, the addresses, the PIN, the QR code, and the paired devices (role, Remove).
   - The page (Svelte 5, Vite, TypeScript): pairing, then the show's name, the editor's timeline and its time, and
     what's playing. It reconnects by itself, and resyncs if it misses a change.
   - Not done: `ghostshow.local` (mDNS). Devices use the IP address shown (or the QR code).
3. **Run remote and the phone view (done).** See [remote.md](remote.md).
   - **Commands:** sent over the live WebSocket and answered with a result. They run through the desktop's own
     controls: the editor's transport (with seek), run, stop and open any timeline, stop one running copy, Stop
     all, show buttons, Blackout.
   - **Roles:** the show computer checks each command against the device's role (`open`, and every edit from
     stage 4 on, is editor-only). A role changed on the desktop reaches the device straight away.
   - **The page:**
     - Blackout always at the top.
     - An editor's layout: transport, buttons, Playing and Timelines, in two columns on an iPad.
     - An operator's phone layout: big buttons, Playing, and the desktop's warnings or "everything's working".
4. **Live faders.**
   - Pick fixtures, then set intensity, colour and pan/tilt (a position pad), with "release" back to the show.
   - Lets you find a look or aim a light from the room.
5. **In-room tweaking:** the reason for all this.
   - Open a timeline, loop a section (a loop region: new, desktop too) and select a clip.
   - Change its handles' levels and times, its effect settings or its audio volume.
   - Hear and see each change on the next pass. Edits already recompile live during playback.
6. **Full editing on the web.**
   - Tracks, clips, envelopes, events, cut, copy and paste, and undo.
   - **Decision point at stage 5:** once the web timeline exists, decide whether the desktop keeps its own editor
     or becomes a window around the web app (one UI to maintain). Two full editors is real ongoing cost.

## Next: a server, and the same screens everywhere

Decided 2026-10-30: the main remote is a laptop's browser, running the desktop app's own Avalonia screens compiled to
WebAssembly (`GhostShow.Browser`, served at `/app/`). Sound and DMX stay on the show computer; the browser only sends
requests and edits. Tablets can wait. The simple Svelte pages stay for phones.

Decided 2026-11-02: **GhostShow becomes a server plus clients.** This replaces the earlier decision that the desktop app
stays open as the host.

```
Show computer: GhostShow server (no window)
  show, DMX, audio, playback, saving, fixture library
        │  the same connection for every screen
        ├── laptop browser (Avalonia screens as WebAssembly)
        ├── show computer's browser, same page
        └── optional native window, same screens
```

- **Why:** today the desktop has a direct path to the show and the browser has a second one over the network, so the two
  keep drifting apart and every screen costs double. With one path, a screen looks and works the same anywhere on the
  network.
- **The screens stay Avalonia.** A Svelte or React rewrite would redo the timeline canvas and thousands of lines of
  screens, and Avalonia in the browser already edits a real show.
- **A native window stays, at least for now.** It's the same screens over the same connection. The UI tests can only run
  natively, and a native build is far quicker to try than the 5-minute browser build. Whether it ever ships can wait.
- **A crashed screen can't stop the show,** and autostart and show mode get simpler.
- **Desktop and browser are one for one.** Also decided 2026-11-02: every screen works the same on both. The only thing
  that doesn't move is the hardware: detecting adapters, and running sound and DMX, stay on the show computer, and a device
  sees what it found and picks from what it offers.

Reassessed 2026-11-01 and 2026-11-02.

Decided 2026-11-20, after the browser had drifted behind the desktop again:
- **The web app is the primary interface.** New features wait until the browser shows the desktop's own main view
  ([plan-shared-view.md](plan-shared-view.md), steps 2-7). Until then, nothing new goes into the frame (menus, panels,
  pages) unless it reaches the browser in the same change.
- **The server is a program that starts at login with a tray icon, not a Windows Service.** A service runs in session 0:
  sound to the user's devices is awkward there, and it can't see the show computer's keyboard, which fires triggers.
- **The desktop window is the native app over the connection (step 5).** It's the same screens either way. A browser
  window (WebView2) around `/app/` is the fallback if step 5 goes badly: it can't drift, but it brings the WebAssembly
  download and drawing speed to the show computer, and the UI tests can't run on it.
- **GhostShow manages where shows are saved.** The server keeps a show library (for example `Documents\GhostShow\Shows`):
  open, save as, rename and duplicate by name, and Home lists it. From another device, audio, VenueMagic projects and
  fixture files come in by upload, and a show goes out as a zip download. The native window on the show computer keeps
  its file dialogs for importing. No folder browser for now; a limited one only if uploading proves clumsy. This
  replaces the folder browser in step 6 below.

### Where it stands

**Done, and checked in Chromium against the real app running without a window:**
- **Splitting playback from the screens:** `IPlayback`, with `ShowPlayback` on the show computer and `RemotePlayback`
  in the browser. `PlaybackViewModel` is the same file in both.
- **What the show computer sends:** the fixture profiles, patch, waveforms, levels set by hand, audio devices and
  test tones.
- **Edits from the browser:** a drag reaches the show computer and the other devices, and desktop edits reach the
  browser. Undo, redo and save work. An offline edit is flagged and discarded. An operator's edit is refused and
  reverted.

**Passes tests, but nobody has tried it in a browser:**
- the page reloading the show when another device's edit overtakes one of its own.

**Tried by hand on another laptop, 2026-11-02, with both computers on Wi-Fi:** starting and stopping a timeline, and
controlling a real fixture through the real adapter, both worked. So did adding a custom fixture type from it, placing a
fixture of that type and controlling it.

**Tried by hand on Windows, 2026-11-03:** `dotnet run dev.cs` built everything, and Remote Access then offered the full app.

**Never tried at all:** choosing a real adapter from a browser (DMX setup has only picked fake ones), a long unattended run
with devices connected.

**Problems found:**
- **An exception during layout blanks every page until a reload,** with nothing on screen to say why. That's how the
  blank pages looked: an empty dropdown's template threw a null reference.
- **Nothing in the repo tests the browser build.** It isn't in `GhostShow.slnx`, and the browser test scripts lived
  only in a scratch folder, which has already been wiped once.
- **`/app/` can go stale.** `dotnet build` doesn't rebuild it, so after a protocol change the page can quietly be
  older than the server. Since 2026-12-16 the page says so (step 3); `dev.cs` also missed changes to `Client/`.
- **On Linux and macOS, only a developer can get the full app.** `FindBrowserApp` finds a publish in the source tree, or
  the `GHOSTSHOW_BROWSER_APP` folder. The Windows installer includes it in `browser-app` next to the program.

### Decisions made

Answered 2026-11-01:
- **Saving:** browser edits commit like the desktop's, with no Save button. Auto-save stays, and the browser shows
  Saving… or Saved instead of a button.
- **Lighting and Audio:** patching and adding fixtures in the browser should work like the desktop, so the real screens
  replace the hand-built pages (step 4). Those pages stay only until then, and get nothing new.
- **Desktop feedback:** dragging a timeline onto the event track works, and removing ▶ next to an event was right.

### The order of work

The priorities for the whole program (said 2026-11-03):
1. **Timelines (lighting and audio), full remote editing, and the server and clients design.**
2. **Triggered timelines, with their behaviour right.**
3. **Everything else is a bonus.**

The haunt is in October 2027, and serious prep starts in August. GhostShow should be fairly ready by about June 2027 (said
2026-11-03, replacing an earlier estimate of May). Ideas beyond this plan, screens and room tablets, are in
[plan-screens.md](plan-screens.md).

Small steps; each one leaves the app working.

1. **Fix what blocks real use (done).**
   - The Envelope Editor opens inside the page where there are no windows (`EnvelopeEditorView`, shown by
     `TimelineView`). Checked in Chromium, with edits reaching the show computer's saved file.
   - `apps/GhostShow.Browser/publish.sh` clears the old builds and always uses AOT.
   - The browser's Save button became a save status.
   - The blank Lighting and Audio pages are fixed.
2. **The real Fixtures screen in the browser,** replacing `LightingPage` and the code around it in `ShellView.cs`. It's
   wanted under any design, and it shows how hard moving a screen really is before going further.
   1. Fixtures and universes through `ShowDocument` on the desktop (done). Both screens have Undo and Redo on the show's
      history, and follow the show however it changes, keeping the selection and the wizard's step. `ShowSession`
      re-applies the patch by itself after a fixture or universe edit.
   2. The fixture library behind an interface (done): `IFixtureLibrary`, with `LocalFixtureLibrary` on the show computer
      and `RemoteFixtureLibrary` in the browser, which fetches the whole library, about half a megabyte compressed.
   3. The real screen in the browser, and the hand-built patch page deleted (done).
   4. The rest of Lighting (done, brought forward from step 6): `LightingView` and `LightingViewModel` are the whole section,
      the same on both. Two more interfaces follow the pattern: `IOutputSetup` (the hardware: `LocalOutputSetup`,
      `RemoteOutputSetup`) and `ILiveLevels` (the faders and monitor: `LocalLiveLevels`, `RemoteLiveLevels`). Checked in
      Chromium against fake adapters and simulated outputs; never on a real adapter from a browser.

   Moving a screen takes a change to its view models and a small interface: the pattern holds.
3. **Browser tests in the repo** (Playwright, with their own small host), started alongside step 2 so that moved screens
   have a safety net. With them, a check that the page and the server are the same version, so a stale `/app/` says so.
   The version check is done (2026-12-16): the server and the page are each built with a fingerprint of the page's
   sources (`BrowserAppSources.targets`, the files `dev.cs` goes by, by content), the server sends its own in `hello`,
   and a page whose own differs warns among the show computer's warnings for as long as it's open (`PageBuildTests`).
   `dev.cs` didn't count the connection's code (`apps/GhostShow.App/Client`) as the page's, so a change there left
   `/app/` as it was; it does now. The Playwright tests are still open: they need the browser build, so the
   WebAssembly tools, on the computer that runs them.
4. **Split out the server:** a project with the engine, DMX, audio, saving and the remote server, and no Avalonia. The
   desktop app hosts it in-process at first. `GhostShow.Cli` already runs the engine, DMX and audio with no window.
   Surveyed 2026-11-20, after the shared view: what the server needs still lives in the desktop's view models in five
   places. Each part below moves one, keeps the desktop working and its UI tests passing, and can be committed alone.
   1. **A `GhostShow.Server` project** (no Avalonia; done 2026-11-20): `ShowServices` (was `AppServices`) and
      `ShowServices.StartAsync`, which builds them (was in `App.axaml.cs`), `LocalInputSetup`, `LocalAudioSetup`,
      `LocalDiagnostics`, `ShowThreadProbe` (was `UiResponsivenessProbe`) and `ShowWarnings`. Avalonia's dispatcher
      became `IShowThread` (the desktop's `UiShowThread` posts to its UI thread) and its timer a `Debouncer`. Playback
      in words (`PlaybackText`) moved to Core. The probe now measures the show thread's queue at normal priority
      rather than at input priority.
   2. **Triggers in the server** (done 2026-11-20). `ShowTriggers` (GhostShow.Server) runs them: dispatching inputs,
      arming, run-once and re-arm, firing again while held, pressing buttons. Every Buttons panel shows them through
      `IRemoteTriggers`: a device's over the connection, the desktop's in-process (`LocalTriggers`), sent how they
      stand after each change. The show computer's keys and serial commands are inputs to it; a panel waiting for a
      trigger (on a device or the desktop) is sent the commands that arrive, and learns them itself. The server's own
      tick (part 5) runs them.
   3. **The show's files in the server** (done 2026-11-20): `ShowFiles` (GhostShow.Server) has unsaved changes and
      auto-save, new, open, save and save as, a device's save as and rename by name, copying audio in, and the recent
      list (the future show library). The desktop keeps its file dialogs (importing, choosing a folder, asking to save
      changes) and asks it to do the rest; it tells the desktop when another show is open, and what to say.
   4. **Commands in the server** (done 2026-11-20): `ShowControl` (GhostShow.Server, was `AppShowControl` over the
      desktop's view models) works playback, triggers and files directly. The desktop tells it which timeline is open
      in the editor (the transport's), does Blackout and the test tone for it, and opens a timeline a device asks for
      (`OpenRequested`).
   5. **The remote server's host in the server** (done 2026-11-22): `ShowRemoteHost` (was `AppRemoteHost`) serves
      devices from the server's own pieces, with no view model in sight: the open timeline comes from `ShowControl`,
      unsaved changes from `ShowFiles`, the sound devices from `AudioOutputs` (the desktop's `AudioDeviceList` wraps
      it). `ShowRemote` is Remote Access: the web server, on or off, its port and the paired devices, saved with the
      machine settings; the desktop's Remote Access window is a screen over it. `ServerTick` is the server's own
      refresh: triggers every tick, the load meter twice a second, and once a second the outputs, inputs, a device's
      Diagnostics and Audio screens, the sound devices tracks use, and the warnings. The desktop's refresh timer calls
      it, at background priority as before, so the work and its priority haven't changed; a host with no window calls
      `ServerTick.Start`, which never lets more than one tick wait (`ShowHeartbeat`). Remote Access now says
      "something else is using it" for a port in use, as intended (it used to show the web server's own message).
   Then step 5 points the desktop's screens at the server over the connection instead of in-process.
5. **The native Timeline over the connection.** The riskiest step, and it has never been tried. The existing UI tests
   will show whether the idea holds. If it goes badly, stop here: the current design still works.
   It starts by measuring, on the stress timeline and a real haunt-sized show, before anything else moves (see
   [Performance checks](#performance-checks)):
   - how long the show takes to load over the connection, and to reload (the whole show is sent again when another
     device's edit overtakes one of the window's own: 10,000 events are 8.7 MB of JSON);
   - how fast a drag of many points goes, when each step is sent to the server and comes back;
   - how smoothly the playhead moves (devices get the status 20 times a second; the window refreshes 30 times).
   Go ahead only if these are acceptable.

   Since the shared view, every screen is one `MainView` on a `ShellViewModel`, so the unit that moves is the main view,
   as the browser's did, rather than the Timeline alone (two copies of the show in one window would disagree).
   1. **Measured (done 2026-11-22), and acceptable.** Over loopback with the real web server (results in
      [performance.md](performance.md#working-the-show-over-the-connection)): a haunt-sized show (2.5 MB) arrives in
      about 60 ms and loads into the window's copy in about 50 ms, the 10,000-event stress show (3.2 MB) in about 90 ms
      each; the first connection after starting takes about 0.6 s while the code warms up. An edit is answered in under
      2 ms (200 handles: 1.5-3 ms) and reaches another device as quickly. A drag of handles is one edit, sent when it's
      let go (only its preview follows the mouse), so it doesn't stream. The playhead doesn't: the browser draws it
      where each status puts it, 20 times a second, so the window needs it smoothed (part 3).
   2. **The client side shared (done 2026-11-22):** the browser's connection and its services (`RemoteLink`,
      `RemoteEdits`, `RemotePlayback` and the other `Remote*` classes) are in the desktop's project
      (`apps/GhostShow.App/Client`), compiled for both. `RemoteLink` is given the show computer's address and the
      device's token (`RemoteEndpoint`); the browser's `BrowserPage` reads them from the page. It can be stopped, and
      the commands waiting for an answer are locked, since natively the answers arrive on another thread. One
      `AudioDeviceList` serves both (`LocalAudioDevices` makes the show computer's). `NativeClientTests` runs it
      natively against the desktop's own web remote: the show arrives, and edits go both ways.
   3. **A smooth playhead (done 2026-11-22),** in the browser too: between two status messages, `RemotePlayback`
      moves a playing timeline's position on by the time since the last one, at most a quarter of a second (so a
      stalled connection doesn't run on), stopping at the end or going round if it loops.
   4. **The window over the connection:** it builds its `ShellViewModel` on the client services, connected over
      loopback to the server in the same process (paired as this computer, without a PIN). What only the show
      computer does (Home, its file dialogs, Remote Access, the close warning) keeps calling the server in-process.
      Behind a switch at first; the UI tests run over the connection, and pass, before the switch flips.
      1. **One place builds the server (done 2026-11-22):** `ShowServer` (GhostShow.Server) builds the server's
         pieces from `ShowServices` and connects them: serial commands to the triggers, edits to unsaved changes and
         auto-save, a show replaced to playback, the triggers, inputs, devices and outputs, settings saved, start-up and
         shutdown in order. `MainViewModel` builds one and adds the window's screens, telling it the timeline open in
         the editor and how its screens follow another show. `DedicatedShowThread` is a show thread of its own (awaits
         come back to it), and `ShowServerTests` runs the whole server on one with no window: it starts, serves a
         device the show, and ticks itself.
      2. **What a device's view runs on, shared (done 2026-11-22):** `RemoteShow` (`App/Client`) is the copy of the
         show kept in step over the connection, the services over it, and every message's handling; the browser's
         page only decides what its screens do when the show arrives (its tabs, title, who it's paired as).
         `NativeClientTests` runs it natively: the show arrives, edits go both ways, playing shows.
      3. **The window's own connection (done 2026-11-22):** in memory rather than over loopback (`LocalConnection`:
         two WebSockets joined by pipes), so it needs no port or token and works with Remote Access off; a real
         loopback port waits for step 7, if the window ever runs as a separate program. The web server serves it as
         "This computer" (`RemoteServer.RunLocalAsync`): an editor, not paired, not counted among connected devices;
         its status loops now run while anything is connected, not only while the network side is on. The client
         connects through it (`RemoteEndpoint.Connect`) and takes the fixture library straight from the server
         (`FetchLibrary`, no HTTP). `WindowConnection` makes the window's endpoint.
      4. **The window on it, behind a switch (started 2026-11-22):** `GHOSTSHOW_WINDOW=connected` (the app, and the
         UI tests' `WindowRig`) builds `MainViewModel` on a `RemoteShow` over the window's own connection: the
         screens work its copy, rebuilt whenever the show arrives whole (keeping the open tabs), with the triggers and
         inputs as the server says; Home, the file dialogs, Remote Access, the close warning and the server's refresh
         still call the server directly. All 303 UI tests pass as before; **over the connection, 270 pass and 33
         fail** (all in `UiTests`). Nearly all are the tests' way of working, not the product: they reach into the
         server's show (`rig.Session`, `rig.Lighting`) where the screens now have a copy, so they hand the window
         the server's objects ("the TimelineTrack isn't in the show", `Assert.Same`), change the server's objects
         without the document so the copy never hears ("no matching element", "The Envelope Editor didn't open"), or
         check the server the moment after a UI action, before the edit's round trip ("Values differ"). To look at
         as possibly real: keys and the input monitor, the DMX setup screen keeping its row after an edit, and a
         timeline's length following its last clip. Next: the rig gives tests the window's copy, those 33 are
         reworked, any real difference is fixed, and then the switch flips.
      5. **The UI tests over the connection (done 2026-12-13):** the rig gives tests the show the screens work on
         (`rig.Shown`) and a way to set it up through its document (`rig.Change`), so the server has it too. Over the
         connection **all 306 pass**, as they do directly. The last ones (293 of 303 passed on 2026-11-22) weren't
         what they looked like: traced, none of them resynced. They were:
         - real, fixed in the product:
           - The show computer's keys did nothing over the connection: the window's Buttons panel had a device's way
             to the triggers, and a device's keyboard never fires one. `WindowTriggers` hands this computer's keys to
             the server's triggers in-process, as Home and the file dialogs are; what came of them arrives as any
             input does, for the input monitor (4 tests).
           - An edit to a list whose items have no ID (a clip's handles, the universes) sent the whole list, so over
             the connection its undo replaced every item with a copy: the DMX setup screen rebuilt all its rows, and
             selected handles were lost. Now items added or taken away in one place are inserts and removes
             (`ShowDiff`), and a list sorted again into the same order (every handle move) isn't a change; only a
             reorder sends the whole list (2 tests).
         - the tests' way of working: an undo is the server's, and the test looked before it came back (4 tests).
           `rig.RoundTrip()` waits for it with the new `ping` command, answered after everything sent before it;
           clicks, drags and keys wait for it themselves.
      6. **The switch flipped (2026-12-13):** the window works the show over its connection by default (the app and
         the UI tests); `GHOSTSHOW_WINDOW=direct` brought back the direct path until step 7 deleted it. All 306 UI
         tests pass both ways. The UI load test before and after, on the real window (2026-12-15, on an empty
         settings folder so no real adapter was used): steady p95 0.2 ms both ways. That run over the connection was
         flawed: the load test built its busy show behind the connection's back, so the window never had it. Run again
         in step 7 part 3 with the show sent as any other: steady p95 0.1 ms and longest wait 13 ms, but a slower
         start (the window loads the 2,000 fades itself). See
         [performance.md](performance.md#working-the-show-over-the-connection).
6. **Move the other screens, one at a time** (proposed 2026-11-07 to be done through one shared main view, ahead of
   steps 4 and 5: [plan-shared-view.md](plan-shared-view.md)):
   - Audio, with its settings as commands to the show computer;
   - buttons, and the Diagnostics section;
   - the file menu, with a browser for the show computer's folders (choosing a sound, opening a show, uploading sounds
     from the laptop).

   **Done:** Audio, buttons and Diagnostics through the shared view (plan-shared-view.md steps 4-7, 2026-11-20); the
   file menu in step 8, by name in the show computer's library and with uploads rather than a folder browser (decided
   2026-11-20).
7. **Run the server on its own:** autostart and packaging (the Windows installer already serves `/app/` with no setup,
   from the desktop app). One place in the server builds it (`ShowServer`, step 5 part 4.1), and it runs on its own
   show thread (`DedicatedShowThread`). Then delete the old direct path and what's left of `ShellView.cs`.
   Planned 2026-12-15 as parts, each committed alone with every UI test passing:
   1. **The direct path deleted (done 2026-12-15).** The window always works the show over its connection;
      `GHOSTSHOW_WINDOW` and the UI tests' direct mode are gone, and so is `LocalAudioDevices`.
   2. **One main view model for every device (done 2026-12-15).** What the browser's page and the window both did with
      the connection (the show arriving with the open tabs kept, the status's warnings, saved state and load, who it's
      paired as, notices, which screens the show computer keeps up to date, Blackout) is one shared
      `ConnectedShellViewModel`, with the Audio, Inputs and Diagnostics screens. The status bar's right is the same
      on both (`ConnectionStatusViewModel`): saved or not, who a device is, the show computer's load. `ShellView.cs`
      keeps only what a page does (its title, `?open=`, Ctrl+S), and `BrowserShellViewModel` only a device's File
      menu by name, until the show library makes File the same everywhere. The browser build compiles; it hasn't
      been tried in a browser since (the WebAssembly tools aren't on this computer yet).
   3. **This computer's own things beside its connection (done 2026-12-15).** The window stops reaching into the
      server. What only the show computer's window may do (its keys, opening and saving by folder, Home's recent
      shows, importing a VenueMagic project, Remote Access, its panel widths, whether a universe has an adapter) is
      `IThisComputer`: in-process, each call run on the show's thread and each change raised on the UI thread
      (`LocalThisComputer`). `MainViewModel` has only its connection and that, so the window could be a separate
      program: `IThisComputer` would become commands accepted only on its own connection. `WindowHost` builds the
      server and the window on it, ticks the server, says what closing would stop and shuts down; the app and the UI
      tests both use it. A show replaced by a device (`ShowReplacedElsewhere`) shows the editor and the setup guide
      again; the window's own replacements do that themselves. The UI load test now sends its busy show through the
      server, as a device's would arrive (it used to build it in the server's session, unseen by the window): steady
      p50 0.0, p95 0.1, max 13 ms.
   4. **The server on its own thread (done 2026-12-15).** `ShowHost` (GhostShow.Server) builds the services and the
      server on a `DedicatedShowThread`, starts it (it ticks itself: `ServerTick.Start`) and stops it, thread and
      all; the window's `WindowHost` sits on one. The UI thread only draws and works the window's copy. The UI tests
      keep the server on the UI thread so they can look at it directly (`ShowHost.On`), except one that runs the
      window against a server on its own thread, as the app does. The Diagnostics line is "Show thread wait" now.
      The UI load test before and after: the show's thread stays under 1 ms once steady (22 ms at worst while the
      show opens); the UI thread's start-up p95 halved (607 to 286 ms), and steady is unchanged (p95 0.2 ms, max
      10 ms). The one long wait left at start-up is the window loading its own copy of a big show. See
      [performance.md](performance.md#working-the-show-over-the-connection).
   5. **The server without a window (done 2026-12-15).** Closing the window leaves the show running, with a tray
      icon: clicking it or Open GhostShow brings a window back (as starting it again does), and Quit GhostShow… (or
      File → Exit, Ctrl+Q) stops the show after the warning, which now says Quit. A window is a `WindowHost` that
      closes on its own; its `LocalThisComputer` attaches on the show's thread and detaches when it closes, so the next
      window starts afresh. An exception on the UI thread is a window's (`WindowCrashGuard`): that window closes, the
      show runs on, and a fresh window opens saying so (unless the last broke within 30 s). `ghostshow-app
      --background` starts with only the tray icon. `ghostshow serve [<show>] [--remote] [--port N]` runs the server
      with no UI at all (a show computer with no screen, on Linux say), sharing the app's single-instance lock (now
      in GhostShow.Server). Tried by hand on an empty settings folder: it starts, serves Remote Access, and a second
      copy refuses; its Ctrl+C stop is `ShowHost.ShutdownAsync`, as the UI tests' Quit. The app, by hand on the same:
      `--background` starts with no window, starting it again opens one, closing that leaves it running, and starting
      again opens a new one. Not tried: clicking the tray icon's menu, and starting GhostShow while `serve` runs (it
      asks `serve` for a window, which can only log that it has none).
   6. **Starting at login (done 2026-12-16),** from a setting on this computer and from the installer: the tray icon
      only, so the show (and Remote Access, if it's on) is there without anyone opening GhostShow. Kept where the
      system looks rather than in GhostShow's settings (`StartAtLogin`): on Windows the user's Run key, value
      `GhostShow`, `"…\ghostshow-app.exe" --background`; on Linux an XDG autostart entry; not offered on macOS or for
      a copy on other settings. The app shows it in Remote Access and on the tray icon (Start When I Log In); the
      installer's finish page has it as a checkbox (ticked when it's already on, so an upgrade keeps it), `/STARTATLOGIN`
      for a silent install, and uninstalling removes it. The installer script compiles (NSIS, with stand-in files);
      the installer itself wasn't built or run here, and nothing was registered on this computer.

   One program rather than two: the window and the server share a process, the window over its in-memory connection.
   A real port or a pipe waits until a window as a program of its own is wanted; after part 3 it's a small change.
8. **The show library** (planned 2026-12-16): GhostShow keeps the shows in its own folder (Documents/GhostShow), and
   every device works with them by name, through the same screens. Each part committed alone with every test passing:
   1. **Home is the library, on every device.** The server lists its shows (name, when last saved, which is open) and
      duplicates one by name; `ShowLibraryViewModel` (shared) shows them over the connection, with Open, Duplicate
      and New. Home is that page everywhere: File → Open… goes there on a device too. The show computer's Home also
      has its folder dialogs (Open a folder, an older show file, Import VenueMagic) and its recent shows kept elsewhere.

      **Done (2026-12-16).** `ShowFiles.SavedShows` lists name, last saved and open; `DuplicateAsync` copies a show
      (saving the open one first, its files copied off the show's thread) and gives the copy's show.json its name.
      Home (`HomeView`, shared) is shown over the open show by File → Open… (`ShellViewModel.IsHomeShown`); Back, a
      section or opening a show leaves it. The questions are laid over the page on every device
      (`QuestionViewModel`, `QuestionView`; keys are the question's while it's there), and with them a device's File
      menu moved into the shared `ConnectedShellViewModel` (New, Save, Rename by name), so the browser's `FileMenu`
      went already. The show computer kept its own New, Save and Save As, and its save-changes dialog, until part 2.
      Tests: `ShowLibraryTests`.
   2. **One File menu.** New, Open…, Save, Save As… and Rename… do the same on every device, by name in the library;
      the show computer keeps Save to Folder…, its other dialogs, Close Show and Exit. The questions they ask (a name,
      whether to lose unsaved changes) are laid over the page on every device rather than in windows, so
      `BrowserShellViewModel` goes (the browser's `FileMenu` went in part 1).

      **Done (2026-12-16).** The window's New, Save, Save As… and Rename… are the shared ones over its connection; its
      old Save As (a folder picker) is Save to Folder…. Save As… by name copies a saved show into the library and opens
      the copy (`ShowFiles.SaveAsByNameAsync`). Leaving a show asks over the page only about one never saved ("Lose this
      show?": Don't save, or Save it first…, which names it and goes on); a saved one is saved first without asking,
      for the window's own folder, recent and import too (`LocalThisComputer.LeaveAsync`). The save-changes dialog
      went; the quit warning stays a window, since quitting is the show computer's own. `ConnectedShellViewModel` is
      a device's model as it is, so the browser page builds one. Tests: `FileMenuTests`.
   3. **Files in and out.** From a device: a sound, a VenueMagic project or a fixture file comes in by upload (the
      browser's file picker, then an HTTP upload with the device's token), and a show goes out as a zip download.

      **Done (2026-12-16),** without fixture files: no device imports one yet, the show computer included, so there's
      nothing to send one to. `POST /api/upload` takes a sound into the open show's `audio` folder (a show never saved
      keeps it in the config folder's `uploads/sounds` until its first save copies it in) or a VenueMagic project
      (`.vmp`, or its folder zipped) into `uploads/imports`, and imports it there (`ShowServer.ImportVenueMagicAsync`,
      moved from the window). `GET /api/show.zip` zips a show (saved first). On a device, File → Import VenueMagic
      Project, Download Show (.zip), Home's Download, and choosing a sound for a clip use the page's own picker and
      launcher (`ConnectedShellViewModel.UseDeviceFiles`). Choosing a sound now gives what the clip stores, made where
      the show's folder is known: since step 7 part 3 the window stored a full path even for a sound inside the show's
      folder, which a Rename would have broken. A page sends a file from memory, so a very large sound needs the
      browser to hold it; not tried in a browser. Tests: `DeviceFilesTests`, and the upload and zip tests in
      `RemoteServerTests`.
9. **Browser polish:**
   - A symbol font (▾ and ⚙ show as boxes).
   - Checking which keyboard shortcuts the browser takes first (Ctrl+W can't be taken back), and whether plain `http://`
     limits the clipboard.
   - Clearing a number box (Length, say) shows a raw `InvalidCastException` and pushes the toolbar around. Seen in the
     browser; the desktop uses the same screen.

   **Done (2026-12-16), not yet seen in a browser** (the WebAssembly tools aren't on the computer it was done on):
   - Symbols: the browser has only Inter, the font the desktop draws with too (falling back to the system's for what
     Inter lacks). Of the symbols the screens use, Inter lacks ▾ ▸ ◂ ⌄ ⚙ ⚡ ❚. Menus' ▾, the expand arrows, the
     workspace's fold chevrons and the track's ⚙ are drawn icons now (Icons.axaml), an effect clip's ⚡ is the toolbar's
     Effects icon drawn on the canvas, Move earlier and later are ← and →, Pause has the menu's Pause icon, and text
     that named a symbol names the thing.
   - Number boxes: a cleared NumericUpDown makes its value null, which no number on the screens can hold. Every box is
     a `NumberBox` now, which keeps its number while empty and shows it again on leaving (`NumberBoxTests`).
   - Shortcuts: they were the desktop window's key bindings, so the page showed them in its menus but only had Ctrl+S.
     They're the shared view's now (`MainView.OnShortcut`), on every device. Browsers never pass Ctrl+N, Ctrl+T,
     Ctrl+W or Ctrl+Tab to a page, so a device's menu doesn't offer Ctrl+N; Close Show and Exit are the show
     computer's. Which other keys a browser keeps (Ctrl+1 to Ctrl+5, say) still needs trying in Chrome, Edge, Firefox
     and Safari.
   - Clipboard: `navigator.clipboard` exists only on https and localhost, so over plain http a text box's copy and
     paste fail in Avalonia's browser code. The page catches that and says why (`ShellView.SayWhyTheClipboardFails`);
     timeline copy and paste don't use the clipboard. Also to try in a browser.
   - Found on the way: the timeline toolbar's Add button came and went with the selected track, so at some widths
     choosing a track wrapped the toolbar and moved the tracks under the pointer (a double-click to rename missed).
     It stays now, disabled where it doesn't apply.

Moving the screens into their own project stays optional. Linking the source works, so do it only if the list in
`GhostShow.Browser.csproj` becomes a problem.

After that, the choice is open: triggers (the biggest gap against VenueMagic), show mode and autostart, the rest of
the importer (cue buttons, Chaos/Flash/Electric Short, audio fades, loop and length, version 381 files), chases and
moving-light effects, VS-style docking.

### Trying it today

1. Build it: `apps/GhostShow.Browser/publish.sh` (about 5 minutes). It needs the WebAssembly tools ("wasm-tools"), which are
   in the private SDK in `~/.dotnet`; the system SDK is Ubuntu's build, owned by root. That's also why it isn't in
   `GhostShow.slnx`.
2. Start the app with `GHOSTSHOW_BROWSER_APP=<repo>/apps/GhostShow.Browser/bin/Release/net11.0-browser/publish/wwwroot`.
3. Switch Remote Access on.
4. On the laptop, pair at `http://<address>:7700/`, then open `http://<address>:7700/app/`.

### Measured

Over this PC's LAN address, in Chromium, 2026-11-02: the full app (AOT) is **15.7 MB** to download, compressed with
gzip, since browsers don't ask for Brotli on plain `http://`; it would be 50.6 MB uncompressed. The fixture library is
0.15 MB, and the page's longest frame while reading it is about 230 ms. A real laptop on Wi-Fi works (see "Where it stands"), but its download time and fader lag haven't been measured.

Chromium on the development PC, against the real app without a window, 2026-10-30:

| | Interpreted | AOT-compiled |
|---|---|---|
| Download (Brotli) | 5.5 MB (19 MB raw) | 10.5 MB (49 MB raw) |
| Start, on this machine | ~1.1 s | about the same |
| Stress timeline, 65,000 handles all in view: scroll / zoom / drag | 28 / 15 / 7 fps | 40 / 29 / 20 fps |
| Same timeline zoomed in to editing scale: scroll / zoom / drag | | 48 / 109 / 55 fps |

## Performance checks

Agreed 2026-11-22. The yardsticks are in [performance.md](performance.md).
- **Each part of step 4, and each later step:** the UI load test (`GHOSTSHOW_UI_LOAD_TEST=timeline`) before and after.
  Part 5 moved work without changing it, its thread or its priority.
- **Step 5:** the measurements above, before going further.
- **Before August 2027:** a run of a few hours with two or three devices connected, the remote server included (the
  soak tests so far cover DMX and playback, for 30 minutes, with no devices), and fader lag from a laptop on Wi-Fi.

## Risks and notes

- **Concurrent edits.** Two people editing the same clip: the last one wins for each property. A refused
  transaction tells the device, which reloads that object. That's simple, and fine for a crew of one to three.
- **iPad Safari limits.**
  - Keeping the screen awake (Wake Lock) needs HTTPS, which a LAN address doesn't have without a certificate.
    For now, set Auto-Lock to Never; a local certificate can come later.
  - Audio previews on the iPad aren't needed (the room has the sound).
- **Wi-Fi drops.** The page reconnects, catches up on missed changes (or takes a fresh snapshot) and shows clearly
  when it's offline. The show never depends on a device being connected.
- **Safety.** Blackout stays one tap away on every screen, operators included. A device that loses its connection
  leaves its live levels where they are (decided), so the desktop shows which levels are held live, and by which
  device, with Release.
- **Security.** Only the private network, the PIN, and revocable tokens. No internet exposure, ever.

## Open questions

None right now. Answered 2026-10-29: live levels hold when a device drops; the desktop stays open;
operators get a simple view and can't edit.
