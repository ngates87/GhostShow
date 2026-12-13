# Plan: one main view for the desktop and the browser

Status: approved 2026-11-07, with the decisions below. Steps 1-7 are done and were tried in Chromium on 2026-11-20, except Home, which moved to the show library. Restarted 2026-11-20 as the
priority ahead of new features (see "Decided 2026-11-20" in [plan-remote.md](plan-remote.md)): features wait until
step 7 is done, and until then nothing new goes into the frame unless it reaches the browser in the same change.

Goal: the desktop window and the browser page show the same main view, so each feature is built once. Today the outside
of the app (menus, sections, the Buttons panel, Inputs, Audio, key handling) is built twice or exists only on the
desktop, and the browser keeps falling behind.

This is a step on the road in [plan-remote.md](plan-remote.md) ("a server, and the same screens everywhere"). It brings
forward that plan's step 6 (move the other screens) and the end of its step 7 (delete `ShellView.cs`). It does not need
its steps 4 and 5 (a separate server, and the native window over the connection) to come first.

## Where it stands

| Part | Desktop | Browser |
|---|---|---|
| Timeline screen, envelope editor, Timeline properties | shared | shared |
| Lighting section (fixtures, channels, faders, monitor, outputs) | shared | shared |
| Frame: sections, status bar, warnings, Blackout | shared (`MainView`, `ShellViewModel`) | shared |
| Menus (File, Edit, View, Playback) | shared | shared; File has the browser's own New, Open, Save, Rename |
| Buttons panel: tiles, editor, triggers, arming | shared (`ButtonsPanel`; triggers run here) | shared; the triggers' state comes from the show computer |
| Inputs: the show's input devices, input monitor | shared (`InputsView`; the ports are here) | shared; the ports are the show computer's |
| Audio screen | shared (`AudioView`; the sound card is here) | shared; the sound is the show computer's |
| Diagnostics | shared (`DiagnosticsView`; measured here) | shared; the show computer's report |
| Home (recent shows) | full | none (a device always has a show); becomes the show library |
| Keys: Space, trigger keys, learning keys, fields | `MainView` | `MainView` (no triggers, as decided), and Ctrl+S |

The table above is as of step 7 (2026-11-20).

Three things make the shared parts work today:
- **The browser builds the desktop's own files.** `GhostShow.Browser.csproj` links the view models and some views, so a
  fix in them reaches both.
- **A local and a remote version of each service.** Playback (`IPlayback`: `ShowPlayback` / `RemotePlayback`), the fixture
  library, output setup, live levels and the audio device list each come in two versions. A screen only talks to the
  interface.
- **Edits go through `ShowDocument`.** The browser's edits reach the show computer through `RemoteEdits`, and every
  device sees every change.

The parts that drift are the ones that skipped these: `MainViewModel` builds the local services itself, and the
browser's `ShellView` builds its own frame by hand instead of using the desktop's.

## The idea

```text
MainView (shared: menus, sections, pages, Buttons panel, Inputs, Audio, status, keys)
   └── ShellViewModel (shared: everything the frame shows and does)
          └── services, through interfaces
                ├── desktop: the local versions (the show computer itself)
                └── browser: the remote versions (messages to the show computer)

MainWindow (desktop) = a window around MainView, plus what only a window does (closing, native dialogs)
BrowserApp (browser) = the page around MainView, plus the connection
```

This is Avalonia's usual way to build one app for several platforms: one main view, hosted by a window on the desktop
and by a single page in the browser.

### What changes

- **`MainView`:** the content of `MainWindow.axaml` (menu bar, Blackout, warnings, sections and pages, Buttons panel,
  status bar) moves into a `UserControl` that both hosts show.
- **`ShellViewModel`:** the part of `MainViewModel` that isn't about this computer's hardware or disk: sections and pages,
  status messages, warnings, the screens' view models, the refresh tick, the save state. `MainViewModel` becomes the
  desktop's host. It builds the local services and adds what only the show computer does: native file dialogs, importing
  VenueMagic projects, the Remote Access window, shutting down cleanly.
- **Keys:** the key handling in `MainWindow.axaml.cs` moves to `MainView`: Space, trigger keys, learning a key,
  Enter/Esc leaving a field, and the held-key rule. In the browser, keys don't fire triggers (see the decisions below),
  but learning a key works: the key's name is recorded, and the show computer's keyboard fires it.
- **New interfaces, following the existing pattern** (each with a local and a remote version):
  - **Show commands:** Blackout, press a button, stop all, save, new, open, rename. `IShowControl` already lists these
    for the remote server; it moves from `GhostShow.Web` to `GhostShow.Core` (the browser only references Core), and the
    browser gets a remote version that sends the existing messages.
  - **Triggers:** whether they're armed, turning one trigger off, each trigger's state and last fired time, and the
    input monitor's events. All of these live on the show computer, because that's where triggers fire, so the browser
    gets a feed of them and sends arm and off requests.
  - **Inputs:** the show's input devices (names and speeds, the show's), the ports on the show computer and which each
    device is on (the show computer's settings, like its DMX adapters), and each one's status.
  - **Audio setup:** the show computer's audio devices, test tones, and the screen's other settings.
  - **Diagnostics:** the show computer's figures (load, timing, outputs), sent now and then.
- **Deleted:** the hand-built frame, button row and Audio page in `ShellView.cs`. What's left of it is the connection
  handling (the `Hello`, `Changed`, `Status` and similar messages), which moves into the browser's host.
- **Unchanged:** the desktop keeps its direct, in-process path to the show. Running the native window over the
  connection is a separate, later step (step 5 of plan-remote.md).

## Steps

Each step leaves both apps working. After each one: the UI tests, a desktop run, and the browser build (5-6 minutes)
tried in Chromium against the desktop.

1. **`MainView` on the desktop only (done 2026-11-07).** The window's content is `Views/MainView.axaml`, and its key and
   pointer handling moved with it. The view listens on its host (the window), because keys go to the window when no
   control has focus. What stays on the window: closing (save prompt, blackout on exit), bringing it to the front,
   telling the view when the window gains or loses the keyboard, and the shortcut keys (Ctrl+S and so on), which move
   in step 3. No visible change: the UI tests pass, and a rendered window matches.
2. **`ShellViewModel` (done 2026-11-20).** Split the shared part out of `MainViewModel`, behind the existing interfaces plus the show
   commands one (`IShowControl` moves to Core). Again no visible change.
   - `ShellViewModel` is an abstract base class, compiled into both apps. It holds the screens, the sections and pages,
     status and warnings, Blackout and the shared part of the tick. Its services come in a `ShellServices` record:
     playback, fixture library, output setup, live levels, audio devices, and the edit history (null on the desktop).
   - What only a host knows is abstract: the show's name, marking it unsaved, what Blackout does, and picking a sound.
     The host also makes `BottomWorkspace`, because its panes depend on where it runs.
   - `MainViewModel` derives from it, and keeps files and saving, Audio, Inputs, Diagnostics, Remote, the guide and the 30 Hz tick.
   - `IShowControl` is now in `GhostShow.Core.Playback`.
3. **The browser shows `MainView` (done 2026-11-20; tried in Chromium the same day).** The browser's host builds `ShellViewModel` on the remote services. The Timeline and
   Lighting sections come across as they are; the browser's hand-built frame and File button go. Screens with no remote
   version yet show "On the show computer" instead of the screen, and say so.
   - What differs between the hosts is in `ShellViewModel`'s places: `HomePage`, `AudioPage`, `InputsPage`,
     `DiagnosticsPage`, `ButtonsPart`, `GuidePart`, `MenuBarPart` and `StatusPart`. Each host's `App.axaml` has the data
     templates that show them, so `MainView` names no screen that only one host has.
   - The File menu's commands are on `ShellViewModel`: New, Open and Save on both, the show computer's own (Save As,
     Import, Open Recent, Copy Audio, Close, Exit) shown only where `IsShowComputer`, and Rename only in a browser.
     The File menu is hidden from operators (`IsEditor`).
   - The window does what only a window can: Remote Access and About open from the `RemoteAccessRequested` and
     `AboutRequested` events.
   - The browser: `BrowserShellViewModel`, with its status (who, saved) and a column of buttons that press until step 4.
     `ShellView.cs` is now only the connection. The page's title is the show's.
4. **Buttons and triggers in the browser (done 2026-11-20).** The browser shows the desktop's
   `ButtonsPanel` on the shared `ButtonsViewModel`, given an `IRemoteTriggers` (`ShellServices.Triggers`).
   - The triggers run only on the show computer. On a device the panel never fires one: pressing, arming, turning a
     trigger off and resetting one are sent there (`press`, `armTriggers`, `triggerOn`, `resetTrigger`), and how they
     stand comes back in the `triggers` feed (at most 5 times a second, when it changes). A trigger is named by its
     button or timeline and its place in that one's list.
   - Learning: a device's own keys are learned as on the desktop. For a serial command, the device says it's waiting
     (`learning`); while any device is, the show computer sends it the commands that arrive (`input`) instead of setting
     off triggers with them, as it does while learning one itself. The same feed will serve the input monitor (step 5).
   - Operators: the panel can't be edited (`CanEdit`), and `learning` is editor-only on the show computer.
   - On the show computer, the server works through `ShowTriggers` (`IRemoteHost.Triggers`; it was `AppTriggerControl`, over the panel, until plan-remote step 4 part 2).
   - A role changed on the show computer (`device`) changes the page at once: the File menu and the panel's editing.
5. **Inputs in the browser (done 2026-11-20).** The browser shows the desktop's `InputsView`
   and input monitor on the shared `InputsViewModel`.
   - The serial ports are the show computer's, like the DMX hardware: `IInputSetup` (in Core), with `LocalInputSetup` on
     the show computer (the ports, listening, following a USB device, the bindings in its settings; moved out of
     `InputsViewModel` unchanged) and `RemoteInputSetup` in the browser. A device picks from the ports offered, by name.
   - The page watches the inputs from each hello (`watchInputs`): it gets the ports' state (`inputs`) whenever it
     changes, and every input with what came of it (`input`), for its monitor. Both change rarely, so it always watches
     rather than only while the Inputs screen is open.
   - `pickPort`, `enableInput` and `refreshPorts` are editor-only. Adding a device puts it on its port first, then adds
     it to the show, so it's listened to as soon as it's there.
6. **Audio in the browser (done 2026-11-20).** The browser shows the desktop's `AudioView` on
   the shared `AudioViewModel`.
   - The sound card is the show computer's: `IAudioSetup` (in Core), with `LocalAudioSetup` on the show computer (its
     default output and master volume, which are its settings; how its outputs stand; the show's sound files there) and
     `RemoteAudioSetup` in the browser. The desktop's `AudioDeviceList` moved to its own file, which the browser leaves
     out (it has its own).
   - The page watches the sound only while its Audio screen is open (`watchAudio`): reading the sound files' lengths is
     work for the show computer, done once a second while a screen shows them.
   - `chooseAudioDevice` is editor-only; `setVolume` isn't (turning it down is running the show). (Since replaced by
     the patch panel's `patchOutput` and `setTrim`, also editor-only: docs/plan-audio-outputs.md.)
7. **Diagnostics and Home.**
   - **Diagnostics (done 2026-11-20).** The browser shows the desktop's `DiagnosticsView` on
     the shared `DiagnosticsViewModel`. `IDiagnostics` (in Core) gives the show computer's report in words: output
     timing, playback, sound, its UI thread, memory and recent log messages. `LocalDiagnostics` measures it once a
     second while a screen shows it, here or on a device (`watchDiagnostics`, allowed to operators);
     `RemoteDiagnostics` in the browser. The bottom pane's Diagnostics stays the show computer's own for now.
   - **Home: moved to the show library.** Home's recent shows become the show computer's show library (decided
     2026-11-20: GhostShow manages where shows are saved; files come in by upload; no folder browser). That's the show
     library work after plan-remote steps 4, 5 and 7, so Home is done there, not here. A device never shows Home: the
     show computer always has a show open.
   - The placeholder "on the show computer for now" is gone: every section is the real screen in the browser.

Steps 1 and 2 are the riskiest, because `MainViewModel` is about 640 lines that do a lot. The browser gains nothing until
step 3, but each later step is small and visible.

**Rough size:** a few sessions for steps 1-3, then about one session each for 4-7.

## Decisions

Approved 2026-11-07:

1. **Triggers fire only on the show computer** (the one GhostShow is installed on), keyboard included. A browser page
   edits triggers and watches them, and learning a key there records its name, but its keyboard never fires a trigger.
   Clicking a button's tile presses it from any device. A per-device "keys fire triggers" switch was considered and
   turned down. If the show computer ever runs with no window and shows its screens in its own browser, how its
   keyboard reaches the triggers gets decided then.
2. **Operators** (the role that runs a show but can't edit it) can press buttons, arm and disarm triggers, and turn one
   trigger off, but not edit buttons or triggers: those are running the show, not changing it.
3. **The order of steps 4-7:** buttons and triggers first, because they're the newest gap and the trigger work goes on
   from there, then Inputs, Audio, and Diagnostics with Home.
4. **The desktop keeps its direct path** until plan-remote's step 5 is tried: it's what the UI tests run on, and it
   can't break the show computer's own screens. (Step 5 is done: since 2026-12-13 the window works over its
   connection by default, and the direct path is only `GHOSTSHOW_WINDOW=direct`, until step 7.)

## Risks

- **The split can break the desktop quietly.** The UI tests cover the window well (about 230 tests), so steps 1-2 lean on
  them. A screen that works only because it reaches into `MainViewModel` will show up as a compile error, which is
  where it's wanted.
- **Slow browser builds.** Each browser check costs 5-6 minutes, so the steps batch their browser checks.
- **Nothing in the repo tests the browser.** plan-remote's step 3 (browser tests) isn't built. Until it is, each step
  is checked by hand in Chromium, and that's said in its commit.
- **Feeds cost traffic.** The trigger states and Diagnostics change often. They're sent at a low rate (a few times a
  second), and only to a device showing them.
