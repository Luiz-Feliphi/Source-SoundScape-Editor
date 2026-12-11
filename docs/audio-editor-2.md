# Audio editor 2.0: Effects Studio, envelope, time and pitch, Spatial Preview

This page describes what the Audio editor additions do, how each was checked, and what they do **not** do.

## Editing

| Operation | What it does | Checked by |
|---|---|---|
| Envelope tool | Click on the waveform to add a volume point (100 % at the middle line, 200 % at the top), drag to move, Ctrl+click to remove. *Play* hears it. *Apply envelope* writes it into the sound as one undo step. | `ClipEditing.ApplyEnvelope` tests, `The_envelope_is_heard_and_applied_as_one_undo_step` |
| Change speed | Resamples: shorter and higher, or longer and lower, like a tape (cubic interpolation, with a low-pass when it speeds up). | `Change_speed_changes_length_and_pitch_together` and the tempo/pitch tests next to it (dominant frequency and length) |
| Change tempo | Changes the length only, with a WSOLA time stretch (40 ms frames, ±12 ms search). | same test |
| Change pitch | Changes the pitch only, keeping the length: time stretch, then resample. | same test |
| Duplicate / Repeat / Join | Copy of the selection after it; the selection several times in a row; two marked sounds joined into one. | `Envelope_and_repeat_edit_the_clip`, view-model commands |

## Effects Studio

Open it from the Audio editor toolbar. It works on the selection, or on the whole sound when nothing is selected.

- **39 effects** in eight groups: volume (amplify, normalize, balance), dynamics (compressor, limiter, gate, expander),
  time-based (echo, delay with ping-pong and tempo sync, reverb), modulation (chorus, flanger, phaser, tremolo, vibrato),
  filters (low/high/band-pass, notch, parametric, graphic EQ), distortion (distortion, saturation, overdrive,
  bitcrusher), restoration (noise reduction, noise gate, de-click, hum removal) and creative effects (widen, narrow,
  reverse reverb, pitch, frequency shift, radio, telephone, lo-fi, underwater, metallic).
- **Reverb presets**: Small Room, Large Room, Hall, Corridor, Tunnel, Industrial Space, Underground Chamber.
- **Presets** for each effect, plus **Reset**; **Before** plays the original and **After** plays the processed audio,
  without changing anything. **Live** re-renders while you move a slider. **Apply** is one undo step.
- **Chain**: *Add to chain* stores the effect with its settings. Entries can be turned off, reordered, edited and
  removed. *Preview chain* and *Apply chain* process them in order, as one undo step.
- **Sources**: drag sounds from the Asset Browser (or WAV/MP3 files from Explorer) anywhere onto the studio window. They
  join the Sources list at the insertion line (the list scrolls when you drag near its edge). The drop zone turns orange
  for a valid drag and red for one it refuses. Refused items, such as a `.txt` or a missing file, are named in the status
  line. Entries reorder by dragging or with ▲/▼, and ✕ removes them. *Load* (or a double-click) puts a sound into the Audio
  editor: from then on, Before plays it and After, Apply and the chain process it. The active entry is shown in orange.
  When the editor is empty, the first drop loads at once. Only the reference is kept: the file is read into memory and is
  never moved, renamed or written. If the editor holds unapplied edits, loading another sound asks first, because it would
  discard them and their undo history.
- **Ctrl+Z / Ctrl+Y** in the studio window undo and redo the last Apply.

### The graphs are measured, not drawn

Every graph runs the effect's own processing:

- filters and EQ: the frequency response of an impulse (FFT);
- echo and delay: the impulse response;
- reverb: the room drawing scales with size and damping, and the decay is measured, with the RT60 marked;
- dynamics: the static curve, measured with a 1 kHz tone at each input level;
- distortion: the transfer shape of a −1…1 ramp;
- stereo effects: a goniometer of the user's audio, before and after;
- restoration: the spectrum before and after.

So when a parameter does nothing, the graph shows it.

### Tests

`tests/SoundscapeTool.Tests/Audio/EffectStudioDspTests.cs` checks that:

- every effect changes a rich stereo test signal and stays finite;
- the low-pass and notch responses are right;
- the echo taps follow the feedback (1, 0.8, 0.4, 0.2 …) and ping-pong alternates sides;
- the reverb tail length follows the decay;
- the compressor static curve follows the ratio above the threshold;
- the limiter keeps the ceiling, and the gate and noise reduction reduce noise;
- the width control changes the side signal.

### Limits (honest list)

- These are **editor effects**. They change the WAV you save. They are not the engine's DSP (`dsp` rooms), which is a
  separate port used by the soundscape preview.
- Effects with a tail (reverb, echo, delay) are cut at the end of the selection; select some silence after the sound if
  you want the tail.
- One track only: there is no multi-track mixing. There is no pencil (sample drawing) tool.
- Noise reduction learns the noise from the quietest 10 % of the audio. With no quiet part it reduces little.
- Undo restores the audio but not the envelope points that were applied.
- The effect chain is not saved in `.ssp` files; the envelope is. The Sources list is not saved either: it lasts while the
  app runs, across closing and reopening the studio.
- Sources are processed one at a time, the one loaded in the editor. There is no batch "apply the chain to every source".

## Spatial Preview

Open it with **Spatial map** in the Soundscape Preview bar. It switches the preview's listener setup to *Spatial map*.

- Top-down map in Source axes: +X right, +Y up, yaw 0 faces +X.
- The listener (with a facing cone) moves with **W/A/S/D**, turns with **Q/E** or **Ctrl+wheel**, and can be dragged.
- **Shift+click** faces a point. The wheel zooms; right-drag pans.
- `position0`–`position7` are speakers you drag. Unticking one makes it unavailable to the engine, like a map that does
  not set that position, so its sounds do not play.
- The panel lists, for each position, the rules of the selected soundscape that play there. Their `soundlevel` can be
  edited (with undo).
- Sounds placed at a world point (`origin`, Garry's Mod) are shown as diamonds.

### Walls and DSP

- **Wall**: drag a wall. **Room**: drag a rectangle, which makes four walls and a roof. Esc ends the tool. Ends snap to 16 units.
- With the tool off, click a wall to select it. Drag it, drag an end to shorten it (that opens a doorway), or press Delete.
- Outside every roof the listener is under the open sky.
- The walls are traced by the code that traces a loaded `.bsp`: occlusion (−2.7 dB per hidden point) and the `dsp 1` room detector.
- **Automatic room (dsp 1)** plays with `dsp_room 1`, so the reverb comes from the walls. It does not change the script.
- **Soundscape's own dsp outdoors**: under a roof the walls make the reverb; under the open sky the soundscape's `dsp` plays,
  when it sets one (a timed preset is measured instead). Walking in and out crossfades.
- **Detailed rooms (not engine)** goes beyond the engine, as an approximation: every change of room is heard at once, sizes have no
  steps, a doorway does not distort the room, and the surface also changes how long and how loud the reverb is. Off, it is exactly
  the engine: a room is measured again only after 48 units and a 40 % change of size, and the surface changes only the highs.
  A map loaded with "Map…" is always the engine's.
- **Surface** takes its `audioreflectivity` from the active game's `surfaceproperties` scripts.
- A map loaded with "Map…" replaces the drawn walls. The walls and these settings are kept in the settings for the next time.

What is exact, and what is not:

- **Exact (ported engine code):**
  - the distance gain (`SND_GetGainFromMult`, including the compression curve and the `snd_gain_min` fade-out);
  - the left/right panning (`SpatializeChannel`);
  - the sound-level-to-distance mapping.

  The preview plays with these same functions. The rings are the distances where that gain reaches −6, −20, −40
  (`snd_gain_min`) and −60 dB, found by bisection on the ported function. A test checks that the gain at each ring
  matches.
- **Not simulated:**
  - your map's own walls (draw them, or load the map with "Map…"); sound does not bend around corners, as in the engine;
  - height (the map is flat; the listener's Z is kept);
  - Doppler;
  - the real `env_soundscape` position targets of your map. Positions are wherever you place them.

  Test in game for the final result.

## Opening files

- **Classified per file:** command-line arguments (Explorer double-click, *Open with*, the `.ssp` file association) and
  files dropped on the window go through `LaunchArguments.Classify`:
  - `.txt` opens as a script;
  - `.wav` and `.mp3` open in the Audio editor;
  - `.ssp` replaces the session.

  Missing files, folders and other extensions are **reported in a dialog**, never silently skipped.
- **Paths arrive whole:** each argument is one path, as the shell split it. Paths with spaces and accents arrive whole.
  Relative paths resolve against the folder of the launch that received them.
- **Single instance:** a second launch while the editor is open sends its arguments to the running window over a named
  pipe, as a JSON array with its working folder, and exits. Nothing is joined into a command line. If the running window
  does not answer within 1.5 s, the new launch starts on its own.
- **`.ssp` envelope field:** the envelope is stored in an optional `Envelope` field of the audio state. Files written by
  1.0.x have no such field and still load (tested), and older versions ignore the field. Opening a `.ssp` never rewrites
  it; only *Save progress* and the autosave (a separate file) write.
