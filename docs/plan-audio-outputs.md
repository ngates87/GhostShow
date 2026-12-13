# Plan: audio outputs and the patch panel

Asked for on 2026-12-12, ahead of the shared-view plan, because the user's new interfaces only show up through ASIO.
Afterwards, work goes back to plan-remote step 5.

## The problem

Until now an audio track named a device ("Speakers (Realtek)", "ASIO: Dante 3+4") and the show file kept that name.
That tied the show to one computer's hardware, and changing interfaces meant editing every track.

## The model

Like VenueMagic's named audio outputs (manual pp. 278-281), and like GhostShow's own input devices (the show lists
them, each computer says which port each one is on):

- **The show** lists its audio outputs by name ("Lobby", "Graveyard"), each with an ID of its own, so renaming one
  changes nothing else. **Main** isn't listed: it's always there, can't be renamed, and is the output of every track
  that doesn't pick another.
- **A track** picks one of the show's outputs (`TimelineTrack.AudioOutput`, null for Main). Its Side (Stereo / Left /
  Right) stays on the track, as in VenueMagic.
- **Each computer** patches each output to where it plays, in its own settings (`AudioSettings.Patches`, by output ID),
  so a rehearsal laptop and the show PC each have their own patch:
  - a sound card by name (the whole device, stereo), or
  - ASIO channels on the computer's ASIO driver: a left and a right channel picked separately, or one channel (mono).
  Main's patch is the old default output (`AudioSettings.DeviceName`; null is the system's default).
- **Trim:** each output has a level (0-100 %) in the patch, Main too, to balance zones against each other without
  touching tracks. A sound's level is its clip × track × fades × trim × master volume.
- **One destination per output.** Two outputs may share a destination (they mix there); one output can't feed two
  devices, as separate devices run on separate clocks and drift apart.
- **Not patched, or not connected:** its sounds play on Main, as routed tracks always have, and it's a warning (⚠).
- **Removing an output** leaves its tracks pointing at it, playing on Main; undo brings it back.
- **Changing a patch** applies at once, even while playing: sounds on that output restart where they should be, on
  the new destination.

## Older shows (show version 10)

Each device name a track used becomes an output of that name, and the track points at it. The output's ID is made from
the name, so opening the same old show twice, or another show that used the same device, gives the same output. On a
computer with no patch for such an output yet, while it still has the device's name, it's patched to that device:
the show plays as it did on any computer that has the device. Renamed, it's an ordinary output.

## Where it shows

- **Audio screen:** the patch panel replaces the default-output card and the track-outputs list. A row per output
  (Main first): name, where it's patched (sound cards, or the ASIO driver with its left and right channel), trim, what
  uses it, how it stands, a test tone, and remove. "Add output" adds one. The ASIO card picks the driver as before.
  Master volume and the show's sounds stay.
- **Track properties:** the Output dropdown lists Main and the show's outputs.
- **Over the connection:** the outputs are part of the show (edited like inputs); the patch is the show computer's
  (`patchOutput`, `setTrim`, editors only), and `testSound` names an output.

## Steps

All done 2026-12-12.

1. Core: outputs in the show, tracks pointing at them, the conversion of older shows (`LegacyAudioDevices`); patches
   in machine settings. The ASIO destination format (`AsioDestination`) is in Core, so the browser can read it.
2. Audio: sounds go by output, through the patch, with trims; ASIO destinations with any left and right channel.
   Repatching bumps the generation, so the player restarts sounds where they belong; a trim alone applies at once.
3. Server and connection: the Audio screen's state per output, patching, trims, carrying older shows over (the CLI's
   `play` does the same, and applies the patch).
4. Screens: the patch panel (`AudioViewModel`, `AudioOutputRow`) and the track dropdown (`AudioOutputChoice`), on the
   desktop and in the browser.
5. Docs and tests: `AsioTests` (any two channels, mono, trims, repatching), `AudioServiceTests`, the storage tests
   (conversion, carry-over, saved patch), `ShowServerTests` (the panel's rows and warnings), `RemoteServerTests`
   (`patchOutput`, `setTrim`, `testSound` by output), `RemoteAudioTests` and `TimelineEditorTests` (the screens).

## Not tested

No ASIO interface was connected while this was built: the driver side runs on a stand-in (`FakeAsio`), and NAudio's
real path only as far as "not installed". The first run on real hardware should check: the driver opens at its own
rate, channel names show in the Left and Right lists, a test tone reaches the channels picked, and unplugging the
interface moves sounds to Main and back.
