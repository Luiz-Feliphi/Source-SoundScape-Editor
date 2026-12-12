# Audio preview audit

Status meanings:

- **Correct**: the behaviour matches the engine source, and an automated test covers our reimplementation.
- **Partial**: some parts are implemented and others are not.
- **Missing**: not implemented.
- **Unverified**: implemented but not checked.

Not one row has been compared by ear or by recording against the running game. "Correct" means correct against the source code, not measured in game.

| Area | Engine reference | Status | Evidence / gap |
|---|---|---|---|
| Manifest and script loading | `C_SoundscapeSystem::Init` | Correct | `ManifestTests`, `PreviewEngineTests` |
| Root key dispatch per game | client.dll key tables | Correct | `EngineProfileTests` (TF2, GMod, engine-source) |
| playlooping start, volume/pitch/level draw | `ProcessPlayLooping` | Correct | `PreviewEngineTests` |
| Loop by cue / loop flag, one-shot otherwise | wave loader | Correct | `PreviewTests` |
| playrandom timing and rndwave pick | `UpdateRandomSounds` | Correct | `PreviewEngineTests` |
| Nested playsoundscape, volume, position overrides | `ProcessPlaySoundscape` | Correct | `PreviewEngineTests` |
| Transition fade (soundscape_fadetime 3 s, GMod fadetime) | `StartNewSoundscape` | Correct | `EngineProfileTests` |
| dsp / dsp_player / dsp_volume state | `ProcessDSP*` | Correct | `PreviewEngineTests` |
| DSP presets FLT DLY RVA DFR AMP LFO EFO MDY | `snd_dsp.cpp` | Correct (unverified by ear) | `DspTests` |
| DSP processors PTC CRS ENV, RVA fmoddly, AMP self-modulation | `snd_dsp.cpp` | Correct (unverified by ear) | `DspTests` (ENV ramps, PTC pitch ratio and unity latency, CRS, AMP alternation, RVA mod) |
| dsp 1 automatic room | `DAS_CheckNewRoomDSP` | Correct (unverified by ear) | `MapAcousticsTests`; needs a map loaded with "Map…" (surface reflectivity from `surfaceproperties`) |
| dsp_water | `MIX_PaintChannels` | Correct | "Underwater" preview option; `DspTests.Dsp_water_runs_over_the_whole_mix_only_while_underwater` |
| dsp_spatial | `SND_SetSpatialDelays` | Correct (unverified by ear) | `MapAcousticsTests`; wall distances traced in the loaded map |
| dsp_facingaway and stereo `<` waves | `MIX_ScaleChannelVolume`, `SND_GetFacingDirection`, `SW_Mix16StereoDirectional` | Correct (unverified by ear) | `MixerTests.StereoDirectionalWaveCrossfadesFrontAndRearTakes`; "dsp_facingaway" box in the preview (game default 0); world forward is +X |
| soundmixer selection and revert | `ProcessSoundMixer`, `MXR_SetCurrentSoundMixer` | Correct | `SoundMixerTests` (new) |
| Mix group volume | `MXR_GetVolFromMixGroup` in `SND_Spatialize` | Correct | `SoundMixerTests` (new) |
| Ducking | `MXR_UpdateAllDuckerVolumes` | Partial | Soundscape sounds and a file auditioned in the Asset Browser feed the duckers (the file as a CHAN_STATIC world sound at 75 dB — its real channel is unknown); weapons/voices of a live game do not exist in the editor |
| Distance gain / soundlevel attenuation | `SND_GetGain` | Correct | `EngineSpatializerTests` |
| Pan / spatialisation | `SND_Spatialize` (stereo) | Partial | Stereo only; no HRTF/surround |
| GMod `radius` | GMod client.dll `UpdateLoopingSounds` (0x1801fdc90) | Correct (from the binary) | `EngineProfileTests.Garrys_mod_radius_*`; GMod does not use the engine `ch->radius` for it |
| Occlusion | `SND_GetGainObscured` | Correct (unverified by ear) | `MapAcousticsTests`; active when a map is loaded with "Map…" (listener starts at `info_player_start` + 64) |
| Deterministic seed | — (preview feature) | Correct | `PreviewSeedTests` (new); UI "Seed" box |
| Event log | — | Correct | SoundMixerChanged added; `PreviewEngineTests` |
| UI test stability | Avalonia headless | Correct | Per-assembly isolation: 5/5 clean runs (it was 1/5 before) |
| Native engine preview | `WM_COPYDATA` → `Cbuf_AddText` | Unverified | "▶ In game" button; no game was running to test it |
| Runtime comparison with the game | — | Missing | Not performed |

## Changes in this pass

1. `SoundscapeTool.Preview/SoundMixers.cs`: the parser for `soundmixers.txt`, plus group matching, mixer volume and ducking.
2. `PreviewEngine`:
   - Mixer groups are applied to loop and shot gains.
   - The `SoundMixerChanged` event.
   - The player class is chosen per game.
   - `Seed` gives replayable runs.
3. The app:
   - Reads `scripts/soundmixers.txt` from the active game, VPKs included.
   - Shows the mix group per sound.
   - Adds the "Seed" box and the "▶ In game" / "■" buttons (`Services/GameConsole.cs`).
4. Corrected docs and tests: TF2 and GMod do read `Soundmixer`. The `Source2013` and `GarrysMod` profiles now include the key.
