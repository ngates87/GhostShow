# Architecture

GhostShow is show control for haunted houses: lighting and audio on timelines now, and later video, props and
remote control. Phase 1 built the foundation (DMX output, fixtures, manual control, configuration, diagnostics);
Phase 2 added timelines, show playback and audio. Timelines, playback and audio are described in
[timeline.md](timeline.md).

## Projects

| Project | Responsibility | Depends on |
|---|---|---|
| `GhostShow.Core` | Engine state and commands, universe model, fixture profiles/patching/validation, storage, diagnostics primitives, timeline model and compiler, players (one per timeline), the playback manager that merges them, and the playback loop | `Microsoft.Extensions.Logging.Abstractions` only |
| `GhostShow.Dmx` | Output service, device interface, simulator, Open DMX / USB Pro / Art-Net drivers, adapter discovery | Core, `System.IO.Ports` |
| `GhostShow.Audio` | Audio output (`AudioService`, implementing Core's `IAudioOutput`): devices, streaming WAV/MP3, mixing, device-loss recovery; ASIO interfaces (`Asio/`: one driver at a time, outputs patched to any of its channels, fed from SoundFlow's mixers) | Core, SoundFlow (MIT), NAudio.Asio (MIT, ASIO on Windows) |
| `GhostShow.Inputs` | Inputs that press show buttons: serial devices (`SerialInputs`, a `SerialInputService` per device: its port, one command per line, retried while missing); Stream Deck, OSC and MIDI later | `System.IO.Ports` |
| `GhostShow.App` | Avalonia desktop UI | Core, Dmx, Audio, Inputs, Web (Dmx, Audio and Inputs are used at startup and on their setup screens) |
| `GhostShow.Web` | The web remote: an ASP.NET Core server inside the app, pairing, the live WebSocket, and the web app (`client/`: Svelte, built with Node and embedded); see [remote.md](remote.md) | Core, ASP.NET Core (shared framework) |
| `GhostShow.Cli` | Running without a UI: timeline playback, soak tests | Core, Dmx, Audio |
| `GhostShow.Tests` | xUnit v3 unit and integration tests for the engine, DMX output, fixtures, storage, timelines, playback, audio and inputs | Core, Dmx, Audio, Inputs |
| `GhostShow.App.Tests` | xUnit v3 tests for the app's view models (add-fixtures wizard, profile browser, paging, save guard, timeline editor, undo/redo); no UI is shown | App, Core |
| `GhostShow.Benchmarks` | BenchmarkDotNet benchmarks for the frame path, patching, timeline evaluation and compiling, show save/load | Core, Dmx |

The spec suggested separate Fixtures, Storage and Diagnostics projects. They are folders in Core instead: each is a
few hundred lines with no dependency of its own, so separate projects would add build plumbing without improving
separation. Dmx and Audio are separate because they are the only code that touches hardware, native libraries and
OS-specific APIs; Core has no hardware or UI dependency and runs anywhere, including in tests. The player in Core
talks to audio through `IAudioOutput`, so playback logic is tested with a fake.

Dependencies only point downward (App/Cli → Dmx, Audio → Core). There are no cycles.

## UI technology: Avalonia

| | Avalonia 12 | WPF | WinUI 3 | .NET MAUI |
|---|---|---|---|---|
| Runs on Linux (the development machine) | yes | no | no | no desktop Linux |
| Runs on Windows and macOS | yes | Windows only | Windows only | yes |
| Responsiveness / startup | good (Skia renderer, compiled bindings) | good | fair | fair |
| Deployment | self-contained folder, no installer needed | Windows only | MSIX / Windows App SDK | heavy |
| Long-term outlook | active, frequent releases | maintenance mode | uncertain | mobile-focused |

Avalonia wins on the deciding requirements: development happens on Linux, and haunt rigs run on whatever PC or Mac
is spare. It is XAML/MVVM like WPF, so the skills transfer. The UI only talks to Core's command interface and
read-only state, so it can be replaced without touching the engine.

## How output works

```
 UI / CLI / later: OSC, web, buttons          PlaybackManager (playback thread, 100 Hz): one ShowPlayer
        │  IShowCommands: SetChannel,                │  per playing timeline, merged by priority → SetTimelineLevels
        │  SetFixtureControl, ClearUniverse, ...     │
        ▼                                            ▼
 ShowEngine ── manual layer + timeline layer per universe, and the fixture patch
        │  TryCopyUniverse: timeline value where the timeline controls a channel, else manual (copied, no queue)
        ▼
 DmxOutputService ── one dedicated thread per universe, its own preallocated frame buffer
        │  IDmxOutputDevice.SendFrame(ReadOnlySpan<byte>)
        ▼
 OpenDmxDevice | UsbProDevice | ArtNetDevice | SimulatorDevice
```

**State ownership.** `ShowEngine` is the only owner of channel values and the patch. `DmxUniverse` arrays are never
handed out; readers get copies. Every engine method takes one short lock and does no I/O under it.

**Latest value wins, no queue.** Commands overwrite values in place. Each output thread copies the current values
once per frame, so a burst of slider moves costs one frame of work, not one per move, and stale values can't pile
up. Measured: 50,000 updates in a burst produce frames only at the frame rate (`DmxOutputServiceTests`).

**Output threads.** One dedicated thread per universe, at above-normal priority. Dedicated rather than the thread
pool, because Open DMX output blocks for most of every frame (it *is* the frame timing) and frame timing must not
depend on pool load. The target interval is 25 ms (40 frames/s). The thread copies the frame, sends it, then waits
precisely (sleep, then spin for the last 2 ms) until the next frame is due.

**Device interface.** `ConnectAsync`/`DisconnectAsync` are async because finding a device can take a while.
`SendFrame` is synchronous: it runs on the output thread, and for Open DMX the blocking call is the timing. Devices
only connect, send and throw `DmxDeviceException`; status, retries and reporting live in `DmxOutputService` so every
device behaves the same.

**UI refresh.** The UI reads engine values and the last frame each output sent on a 30 Hz timer, independent of
output timing. Only visible screens refresh, and only changed monitor cells are updated.

**Two layers.** Manual commands and the playing timeline write separate layers; output takes the timeline's value
on the channels it controls. Stop releases the timeline layer, so manual levels come back exactly as they were.

**Show vs machine.** `ShowSession` holds the open show (`Project`: universes, fixtures, timelines) and applies it to
the engine. Which hardware drives which universe, where each of the show's audio outputs plays (the patch: a sound card
or ASIO channels, with a trim) and the master volume are per computer, in `MachineSettings`, applied by
`OutputManager` and `AudioService`. Like VenueMagic, the show lists named audio outputs and each audio track picks one;
like input devices, each computer says where each one is. An output that isn't patched, or whose device isn't
connected, plays on Main (with a warning) meanwhile (docs/plan-audio-outputs.md).
A show opened on another machine keeps its patch and uses that machine's hardware; universes with no hardware
assigned go to the simulator.

## User interface

A menu bar (File, Edit, View, Playback) and a slim toolbar (transport, warnings, Blackout) are always there. On
start the last show reopens; with no show open (first start, or after File → Close Show) the window shows **Home**,
which File → Open… also brings up over the open show, on every device: the library (the shows folder, listed by the
server), a new show, and on the show computer its folder dialogs and the shows used elsewhere on it (its recent list,
kept in machine settings). Questions (a name to give, whether to lose a show) are laid over the page on every device
(`QuestionViewModel`). With a show open, the tabs are:

| Tab | Screens |
|---|---|
| Timeline | The timeline tree, open timelines as tabs, the editor |
| Lighting | DMX setup (universes and their hardware), Fixtures, Control, Channels (raw faders), Monitor |
| Audio | The patch panel: the show's audio outputs (Main, and any added) and where each plays on this computer (a sound card or ASIO channels, trim, what uses it, connected or not, test each); master volume; the ASIO driver; the show's sound files |
| Diagnostics | Output and playback timing, audio status, UI responsiveness, memory, recent events |

The editor is the first tab because it's where most of the work happens. Closing a show leaves an empty show
underneath, so outputs keep running (dark) and Blackout always works.

**Timeline editor.** `TimelineEditorViewModel` holds the selection and every editing command; every change is an
`EditHistory` entry (apply and revert closures capturing only the changed values), after which the timeline is
recompiled and swapped into the player, so edits apply while playing. The lanes (`Controls/TimelineCanvas`) are
drawn directly and only the visible part; the playhead is a separate one-line layer, so moving it 30 times a second
doesn't redraw the events.

**Screens stay built.** The tab strips only choose which screen is visible; every screen is created once and then
shown or hidden. A tab control that rebuilds its content on every visit made switching to the 512-channel monitor
take over 200 ms each time; now a repeat visit costs about 20 ms. The monitor and the address map are drawn
directly (one control each) rather than built from hundreds of templated controls, for the same reason.

**View models, no logic in views.** Each screen has a view model (CommunityToolkit.Mvvm). Views only bind, apart
from the address map's and timeline's input events, the Timeline screen's keyboard shortcuts and scrolling, and the
Channels screen measuring how many faders fit. View models talk to the
engine through `IShowCommands` and to the show through `ShowSession`, and never touch hardware.

**Fixtures screen.** The left column has a heat map of the universe (one square per address; collisions red) above
the fixture list. The centre is in one of three steps (`SetupStep`):

1. *Overview*: the selected fixture's settings, and the address map. Click a block to select a fixture, drag it to
   re-address.
2. *Choose type* (Add fixtures…, or Change type…): the profile browser, by manufacturer or by category, then a mode.
3. *Place*: the address map outlines every opening big enough for the chosen type. Each click on one adds a
   fixture there; quick-add places N back to back; Undo removes the last; Done returns to the overview.

The address map (`Controls/PatchMap`) is drawn directly rather than built from 512 controls, so pointer previews
stay cheap. The gap arithmetic it shows (used channels, free ranges, collisions, openings) is `UniverseUsage` in
Core, where it is unit tested.

**Saving show changes.** Edits to a saved show auto-save on the show computer after a short idle delay. Saves are
serialized; if another edit arrives while a snapshot is being written, the show remains dirty and another save writes
the latest state. Save / Ctrl+S still saves immediately. A new show or an older single-file show needs its first folder
chosen on the show computer. New and Open still go through `UnsavedChangesGuard` when a show has unsaved changes, and
so does Quit; closing the window doesn't, as the show (unsaved changes and all) runs on without it. Machine settings (hardware assignments) are saved as soon as they change.

## Editing the show

Every change to the show is meant to go through `Core/Editing/ShowDocument` as a `Transaction` of edit
operations: set a property, or insert, remove or move a list item. Each operation addresses its target by a path
from the project down (`timelines/<id>/tracks/<id>/events/<id>/start`; list items by ID, or by index where they
have none, like envelope handles).

Applying an operation gives back the one that undoes it, so undo needs no hand-written code. Each timeline keeps
its own history, and the rest of the show (the buttons and the timeline tree) shares one. Every change raises
`Changed` with a version number and the operations as applied. Operations encode to JSON in the show files' format,
so the web remote (see [plan-remote.md](plan-remote.md)) can send them, and a copy of the show that replays them
stays identical.

The timeline editor edits through it. Its code changes the model directly, as before, inside
`ShowDocument.Record`. The document then:
1. compares the objects the edit names with how they were;
2. puts them back;
3. applies the differences as operations.

The objects end up the same instances (a selected handle stays selected), on the copies kept in step too: in a list
whose items have no ID (handles, universes), what was added or taken away travels alone, so an undo arriving over
the connection doesn't replace the items that stay. Each edit names what it touches, either an
object and everything in it, or only an object's own properties and lists, because comparing a whole big timeline
takes tens of milliseconds and a clip or envelope well under one. The timeline tree and the show buttons go through it
too, on the show's own history. Undo takes back the latest of that and the open timeline's. The Fixtures and DMX setup screens edit through it too, each with Undo and Redo on the show's history
(`ShowHistoryViewModel`), so Undo there never takes back a timeline edit you can't see. They follow the show however it
changes (`FixtureSetupViewModel.Sync`, `OutputsViewModel.Sync`), and `ShowSession` re-applies the patch by itself
after a fixture or universe edit. Custom fixture types aren't part of the show: they're files on the show computer.

## Playback on the show computer

`Core/Playback/ShowPlayback` is playback as the show computer runs it.
- **Loading:** it decides which timelines are loaded into the `PlaybackManager`, together with the timelines their
  event tracks run.
- **Keeping them current:** it compiles loaded timelines again whenever the show changes (an edit from any device, a
  patch change, a newly measured sound), and stops and forgets deleted ones.
- **The transport:** play, pause, seek, run a copy, stop; for each timeline, by its ID.
- **Problems:** it keeps each timeline's problems from its last compile.

The desktop's `PlaybackViewModel` is only the screen side (labels, the Playing list, the transport buttons) and asks
`ShowPlayback` for everything. This split is what lets the same screens run elsewhere, on a laptop: there, a remote
version of these calls goes over the network to the show computer's `ShowPlayback` (see
[plan-remote.md](plan-remote.md)).

## Connection and failure behaviour

| Situation | What GhostShow does |
|---|---|
| GhostShow started a second time | Only one copy runs per user (two would fight over the DMX interfaces and sound cards). The second start brings the running window to the front and quits (`SingleInstance`). The lock goes when the process ends, even after a crash |
| Device missing or busy at start | Output status Faulted, logged once, retried every 2 s; the rest of the app works normally |
| Device unplugged mid-show | Next send fails → Faulted, logged, device closed, reconnect every 2 s. USB adapters are found again by serial number, even on a different USB socket |
| Device comes back | Reconnects, logs it, output resumes with current values |
| Output thread bug | Logged as critical, status Faulted; the app keeps running |
| Controlled stop (quitting the app, ending a CLI run, changing an output) | Sends all-zero frames for 0.5 s (blackout), disconnects, releases the device. Quit waits for this before the window closes. `StopAsync` gives up after 3 s and logs it if a driver hangs |
| Crash, power loss, unplugging | Nothing can be sent. Fixtures follow their own DMX-loss setting (see below) |
| Audio device missing or unplugged | Reported on the Audio screen and in Diagnostics, retried every 3 s; when it's back, sounds that should be playing restart at the right place. An output whose device is missing plays on Main meanwhile (and is listed under the toolbar's ⚠). Lighting is unaffected |
| Serial input device missing, in use or unplugged | Said on the Inputs screen and under the toolbar's ⚠, retried every 3 s; commands are read again as soon as it's back, also when a USB device comes back on another port (found by its serial number). A port a DMX adapter is on is never opened for input |
| Missing sound file, unpatched fixture, other timeline problems | That event is skipped and listed on the Timeline screen; the rest of the show plays |
| Playback update throws (a bug) | Logged once, counted in Diagnostics; playback carries on with the next update |

### Blackout and safety policy

GhostShow blacks out on every controlled stop. It cannot guarantee darkness, or that effects stop, when it isn't
running. What fixtures do then depends on the interface:

- **Open DMX** (bare FTDI): has no memory. When GhostShow stops sending, the DMX line goes idle and every fixture
  sees DMX loss.
- **Enttec Pro-compatible**: keeps repeating the last frame it received until it loses power. A GhostShow crash
  leaves the last look on stage.
- **Art-Net nodes**: typically hold the last frame for a while, then follow their own loss setting.

**Operational rule:** set every fixture's DMX-loss behaviour deliberately (most offer hold-last or blackout), and for
anything that is a hazard when left on (fog, motors, pneumatics), use the fixture's own fail-safe. Don't rely on
software for life safety. Per-channel "safe values" other than zero are a planned extension, not in Phase 1.

## Extension points for later phases

- **OSC, web server, physical buttons:** call `IShowCommands`, exactly as the UI does. None of them touch hardware.
- **More sources of levels** (several timelines at once, cue stacks, HTP/LTP merging): belong inside `ShowEngine`,
  which is the single place values are combined. Today there are two layers, and the timeline's wins where it
  controls a channel.
- **Triggers** (a button, a sensor, OSC starting a timeline): call `ShowPlayer` transport methods, which are
  thread-safe, exactly as the toolbar does.
- **Universe numbers** start at 1, as on consoles and in sACN. Art-Net's wire addressing starts at 0: the CLI's
  `--ip` sends universe 1 as Art-Net universe 0, and Art-Net assignments in machine settings name their Art-Net
  universe explicitly. Shows saved before version 3, and machine settings before
  version 2, numbered from 0; loading them shifts every universe reference up by one.
- **More universes:** already universe-aware throughout (model, engine, outputs, settings, UI pickers). Phase 1 is
  tested with one; nothing assumes only one.
- **More output protocols:** implement `IDmxOutputDevice`, add a config record and a case in `OutputManager.CreateDevice`.
- **Show format:** a show is a folder (version 5): `show.json` (`Project`) plus a file per timeline under
  `timelines/`, whose folders are the timeline tree (`ShowFolderStore`; see [timeline.md](timeline.md)). Loaders
  migrate older versions (version 1 output assignments move to machine settings; before 3, universes are renumbered
  from 1; before 4, the prototype's scenes become timelines; before 5, a single file is read and then saved as a
  folder) and refuse newer ones with a clear message. Timeline files carry their own format version.

## The Phase 0 prototype

Before Phase 1 there was a timeline/audio prototype (scenes of keyframed channel tracks and audio clips, rendered to
frames and played with ffplay). Phase 2 replaced it: the timeline model, compiler, player and SoundFlow audio
superseded it, and shows that stored scenes are converted to timelines when opened (`LegacyScenes`), so nothing
made with it is lost.
