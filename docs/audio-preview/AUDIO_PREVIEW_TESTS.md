# Audio preview tests

Run them with `dotnet test SoundscapeTool.sln -c Release`.

Last run, 2026-12-08:

- `SoundscapeTool.Tests`: 679 passed, 0 failed.
- `SoundscapeTool.App.Tests`: 93 passed, 0 failed.

The headless suite used to fail intermittently: per-test isolation reset the font manager while a render queued by a still-open window was pending. It now runs with `AvaloniaTestIsolation(PerAssembly)`. Before the change 4 of 5 runs failed; after it 5 of 5 passed.

## New in this pass

| Test | What it pins down |
|---|---|
| `SoundMixerTests.The_file_is_read_like_MXR_LoadAllSoundMixers` | 11-column GROUPRULES rows, defaults, channel names, percentages; unknown groups in a mixer are skipped with a warning |
| `SoundMixerTests.A_sound_joins_every_group_whose_row_matches_in_file_order` | dir/class substring, channel and soundlevel range; ambient sounds = player class at level 0, positioned = `CWorld` |
| `SoundMixerTests.The_first_group_the_mixer_sets_decides_the_volume_and_unknown_names_keep_the_previous_mixer` | `MXR_GetVolFromMixGroup` order; `MXR_SetCurrentSoundMixer` keeps the old mixer on a bad name |
| `SoundMixerTests.Ducking_steps_every_tenth_of_a_second_with_attack_and_release_times` | 10 Hz gate, 0.5 s attack to the target %, 2.5 s release |
| `SoundMixerTests.Installed_games_soundmixers_parse_with_a_default_mix` | The installed TF2 (VPK) and Garry's Mod files parse. Passes trivially when neither game is installed |
| `SoundMixerTests.The_preview_applies_the_soundscape_mixer_to_the_sounds_it_plays` | A `soundmixer` key changes a loop's gain and raises `SoundMixerChanged` |
| `PreviewSeedTests.The_same_seed_replays_the_same_shots_whatever_the_engine_was_built_with` | The same seed gives the same shot times, waves and parameters; a different seed gives a different run |
| `EngineProfileTests.Every_profile_writes_snd_soundmixer` | All profiles track `soundmixer` (correction) |
| `DspTests.ENV_ramps_move_one_step_per_sample_and_end_in_silence` | ADSR peak after a long attack, a 10 ms attack stops at ~0.027 (engine quirk), never rises after the peak, silence after release |
| `DspTests.PTC_shifts_the_pitch_and_keeps_the_length` (×2) | Zero-crossing ratio ≈ pitch for 2.0 and 0.5 |
| `DspTests.PTC_at_unity_is_the_input_one_slice_later` | One timeslice of latency, then the input unchanged |
| `DspTests.CRS_sweeps_a_short_delay_and_mix_zero_is_dry` | mix 0 is exact dry; mix 1 stays bounded and differs from the input |
| `DspTests.AMP_self_modulation_alternates_between_full_and_reduced_gain` | 10 Hz alternation between gain and gain × (1 − depth) |
| `DspTests.RVA_with_moddly_modulates_its_delays` | `moddly > 0` changes the reverb output |
| `DspTests.Dsp_water_runs_over_the_whole_mix_only_while_underwater` | The water preset is heard only with Underwater on |
| `DspTests.Every_engine_processor_type_is_ported` | No processor type of the engine is reported as unported |
| `EngineProfileTests.Garrys_mod_radius_curve_matches_its_client_dll` | 1 within r, 1/(1 + 0.5·(d − r)/r) beyond, easing to 0.01 past 100 r |
| `EngineProfileTests.Garrys_mod_radius_replaces_the_loop_volume_by_the_distance` | GMod loop at 300 units with radius 100 plays at 0.5 whatever its volume key; TF2 ignores radius |
| `SoundMixerTests.An_auditioned_file_feeds_the_duckers_like_a_game_sound` | A "weapons/…" file playing in the Asset Browser ducks the soundscape's wind group to 60 % |
| `RuleEditorTests.The_engine_profile_decides_which_keys_the_editor_offers` | The editor offers the "Sound mixer" group for TF2 and GMod |

## Not covered by any automated test

- **Listening.** No listening comparison or recorded A/B with the game was performed for any feature.
- **The "In game" button.** `GameConsole` needs a running game window and has no test. It is not proven to work.
- **Perceptual checks of the DSP.** The tests check sample-level properties, not how the result sounds.
