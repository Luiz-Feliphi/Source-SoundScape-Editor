# Source Engine audio research: the soundscape pipeline

Research basis:

- The 2018 HL2 source tree, cloned to `C:\Users\banke\dev-ref\hl2_src-2018` from `lua9520/source-engine-2018-hl2_src`. It sits outside this repository and none of it is copied into the app.
- The nillerusr tree at `C:\Users\banke\dev-ref\source-engine`.
- The shipped x64 `client.dll` and `engine.dll` of TF2 and Garry's Mod, inspected with string and xref scans.

Behaviour is described here, and the app reimplements it independently. Evidence grades used below:

- **[S]** read in source.
- **[B]** confirmed in a shipped binary.
- **[T]** covered by an automated test of our reimplementation.
- **[—]** not verified.

See also `AUDIO_PREVIEW_AUDIT.md`, `SOURCE_ENGINE_COMPATIBILITY.md`, `AUDIO_PREVIEW_TESTS.md` and `../engine-behavior.md`.

## 1. From the soundscape entity to the client

| Step | Where | Notes |
|---|---|---|
| `env_soundscape` picks the active soundscape by radius and line of sight; the server sends its index | `game/server/soundscape.cpp` | [S] Map geometry; the preview cannot know it, so the user picks the soundscape. |
| The client parses `scripts/soundscapes_manifest.txt` and each listed file | `game/client/c_soundscape.cpp` `C_SoundscapeSystem::Init`, `AddSoundScapeFile` | [S] |
| `StartNewSoundscape` fades out the old loops and applies the root keys | `c_soundscape.cpp` | [S][T] `PreviewEngineTests` |
| Key dispatch: `dsp`, `dsp_player`, `dsp_volume`, `soundmixer`, `fadetime` (GMod), `playlooping`, `playrandom`, `playsoundscape` | `C_SoundscapeSystem::StartNewSoundscape` | [S][B] Per-game key tables are read from client.dll (see `../engine-behavior.md` §4). |

## 2. Rules

- **playlooping** (`ProcessPlayLooping`). Volume, pitch and soundlevel are drawn once. An unpositioned rule plays with `EmitAmbientSound`; a positioned one plays from `SOUND_FROM_WORLD` at the position. Both use `CHAN_STATIC`. A loop needs a cue point or loop flag, or it plays once. [S][T]
- **playrandom** (`ProcessPlayRandom`, `UpdateRandomSounds`). The next time is `now + RandomFloat(time)`. Each shot draws its own wave (`rndwave`), volume, pitch, soundlevel and position. Without `position`, the shot is ambient. With `position "random"` it is a random offset (GMod). [S][T]
- **playsoundscape** (`ProcessPlaySoundscape`). Nesting multiplies volume, and positions are remapped through `positionoverride` and `ambientpositionoverride`. Sub-soundscapes never change the DSP or mixer state. [S][T]
- **fadetime** (GMod only). `atof > 0` sets the fade-in rate of loops added after the key. [B][T]

## 3. Emission and mixing (engine)

- **Ambient sounds.** `EmitAmbientSound` uses `SOUND_FROM_LOCAL_PLAYER`. The source entity becomes the view entity, so the sound's class is the player class. The channel is `CHAN_STATIC` and the level is `SNDLVL_NONE`. Engine files: `engine/EngineSoundClient.cpp`, `snd_dma.cpp` `S_StartStaticSound`. [S]
- **Gain.** `SND_Spatialize` computes the gain with `SND_GetGain` (distance attenuation, falloff and the HRTF-free pan), then multiplies by `MXR_GetVolFromMixGroup`. Engine file: `snd_dma.cpp`. [S][T]
- **Painting.** `MIX_PaintChannels` sends each channel to a dry bus and a room bus by `SND_GetDspMix`. The room bus runs through the `dsp_room` preset and the sum through `dsp_player`. Engine file: `snd_mix.cpp`. [S][T] Covered by the `DspTests` of our port.

## 4. Sound mixers (`MXR_*`, `snd_dma.cpp`)

- **Loading.** `MXR_LoadAllSoundMixers` reads `scripts/soundmixers.txt` with `COM_Parse`. The `GROUPRULES` block holds rows of 11 fields:
  - group, dir substring, class substring, channel name
  - soundlevel min, soundlevel max, priority (50)
  - is ducked (0), causes ducking (0), duck target % (50), threshold % (50)

  Named mixers then follow as `{ group volume }`. The limits are 80 rules, 32 mixers and names of 31 chars. [S][B][T] The installed games' files were parsed: TF2 from `tf2_misc_dir.vpk`, GMod from `sourceengine/scripts`.
- **Selection.** `MXR_SetCurrentSoundMixer(snd_soundmixer)` runs every paint. An unknown name keeps the current mixer. `c_soundscape.cpp` `ProcessSoundMixer` sets `snd_soundmixer`. When the root soundscape omits the key, it reverts to `Default_Mix`. [S][T]
- **Group membership.** `MXR_GetMixGroupFromSoundsource` runs at channel start. A sound joins up to 8 rules in file order. Directory and class match as case-insensitive substrings; channel and soundlevel must fall in range. [S][T]
- **Volume.** The first of the sound's groups that the current mixer sets gives the volume, times the lowest duck gain of the sound's groups. With no mixer, the volume is 1. [S][T]
- **Ducking.** `MXR_UpdateAllDuckerVolumes` updates at 10 Hz:
  - A group that causes ducking and is louder than its threshold ducks every lower-priority ducked group to its target %.
  - The ramps run over `snd_duckerattacktime` (0.5 s) and `snd_duckerreleasetime` (2.5 s).

  [S][T] In the game, every channel feeds the duckers. In the preview, only the soundscape's own sounds do.
- **Who reads `Soundmixer`.** TF2 client.dll 0x180224809 and GMod client.dll 0x1801fd51a. [B] An earlier project doc said neither did; that was wrong and has been corrected.

## 5. Console channel to a running game

- `engine/sys_mainwind.cpp` registers the window class `Valve001`. On `WM_COPYDATA` it calls `Cbuf_AddText(lpData)`; this is how Hammer runs commands in the game. [S]
- The UTF-16 string `Valve001` is present in the TF2 and GMod x64 `engine.dll`. [B]
- The round trip has not been run against a live game: none was running during this work. [—]
- `playsoundscape` and `stopsoundscape` are `FCVAR_CHEAT`; `soundscape_flush` reloads the scripts on the server and the client. [S]

## 6. Not reproduced, and why

- **Map-dependent behaviour.** Occlusion and `dsp 1` automatic room detection need BSP geometry the editor does not have.
- **Spatial DSP.** `dsp_spatial` runs only with `dsp_enhance_stereo 1` (off by default) and its delays come from traces against the map; `dsp_facingaway` defaults to preset 0. HRTF and surround layouts are not reproduced.
- **GMod `radius`** is not the engine's `ch->radius`: GMod's client.dll (x64, `UpdateLoopingSounds` at 0x1801fdc90) forces soundlevel 0 and sets the loop volume each frame to 1 within the radius, 1/(1 + 0.5·(d − r)/r) beyond it, easing to 0.01 past 100 × r. [B][T] This is reimplemented.
- **The engine's random stream.** The preview has its own generator. A seed replays a preview run, not a game run.
