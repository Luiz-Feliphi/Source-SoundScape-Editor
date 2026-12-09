# Source Engine compatibility of the preview

The preview has three modes, and the UI labels each one.

1. **File**: one wave from the Asset Browser, played as is.
2. **Rule simulation**: the default. This is a reimplementation of `c_soundscape.cpp` scheduling, plus the engine's gain, DSP and soundmixer math, mixed locally with NAudio. It is an approximation. It is **not** native playback.
3. **In game**: "▶ In game" asks a running Source game to play the soundscape itself through its console. That is the only mode where the engine does the mixing. It has not yet been tested against a running game.

## Per game

| | TF2 (`Source2013` profile) | Garry's Mod (`GarrysMod`) | Portal 2 / CS:GO (`engine-source`) |
|---|---|---|---|
| Key set | Read from client.dll | Read from client.dll | From the nillerusr source; not checked in a binary |
| `soundmixer` | Read (0x180224809) | Read (0x1801fd51a) | Read (source) |
| `soundmixers.txt` | `tf2_misc_dir.vpk`. It has 69 rules and 6 mixers, and keeps stale HL2 lines for undefined groups; the engine ignores those, so the preview does too | `sourceengine/scripts` | Not installed here |
| Player class for mix rules | `CTFPlayer` | `CGMOD_Player` | `CBasePlayer` (fallback) |
| `fadetime`, `origin`, `radius` | — | Read; `radius` simulated from the client.dll curve | `fadetime` per the Valve wiki |

## Known differences from in-game sound

- **No map.** There is no occlusion, no automatic room DSP (`dsp 1`) and no `env_soundscape` radius switching. The user picks the soundscape and the listener.
- **Ducking input.** Besides the soundscape, only a file auditioned in the Asset Browser feeds the duckers (as a CHAN_STATIC world sound at 75 dB); a live game's weapons and voices are not there.
- **Output.** Stereo only, without HRTF or surround, and without the `snd_` user convars (volume, `snd_mixahead`).
- **Randomness.** The random sequence is the preview's own. Seeded runs repeat each other, never a game session.
- **DSP.** Every preset processor is ported. Not ported: `dsp_speaker`, timed presets (`duration > 0`). `dsp_water` runs when "Underwater" is on.
