# Rule editor

How the soundscape rule editor reads the format, and what each of its tools does to the file.

## What the corpus uses

`CorpusCensusTests` counts every key in the 92 example files (906 soundscapes, 2750 rules).
Run it with `dotnet test --filter CorpusCensus` to see the full table.

| Rule | Keys found (count) |
|------|--------------------|
| `playlooping` | volume 1158, wave 1155, pitch 1126, position 303, soundlevel 265, attenuation 139, suppress_on_restore 1 |
| `playrandom` | volume 690, time 690, pitch 701, rndwave 687, soundlevel 365, position 326, attenuation 11, **wave 6** |
| `playsoundscape` | name 902, volume 567, positionoverride 335, position 26, ambientpositionoverride 12, soundlevel 7 |
| soundscape level | dsp 659, dsp_volume 21, file 19 (manifest only) |

- Every key is one the editor already has a control for, except the 6 bare `wave` keys inside `playrandom`. The engine only reads `rndwave` there, so those keys are kept as they are, and the validator warns about them (`RandomMisplacedWave`).
- No game uses a key the others do not. A per-game "compatibility profile" would have nothing to switch, so there is none.
- Values outside the usual numbers do occur, for example `attenuation "attn_idle"`. The parser keeps them as text.

## Properties panel

- The properties are grouped as **Audio** (wave, volume, pitch; the name for a nested rule), **Timing** (time), **Spatial** (position, soundlevel, attenuation, the position overrides) and **Behaviour** (suppress_on_restore).
- Each group is a collapsible section with a **Copy** button.
- A group only appears when the rule type reads its keys. The editor shows no control for a key the engine ignores.
- **Waves** (`playrandom` only) comes first:
  - add, remove, move up and down, play, locate in the Asset Browser, open in the Audio editor
  - copy the paths, paste them into another rndwave list
  - drop files from the Asset Browser
  - moving an entry also moves the comment written above it
- **Advanced** lists the keys the panel has no control for. They are saved unchanged. **Edit the raw KeyValues** opens the side-by-side view with the rule selected in the text.
- A wave field has **Edit** next to it, which opens that file in the Audio editor. It needs a game selected, to find the file.

## Rule list

| Action | What it writes |
|--------|----------------|
| Copy rule | Nothing. Keeps a copy of the whole rule (comments, unknown keys), and puts its text on the clipboard. |
| Paste rule | Inserts that copy after the selected rule. Never replaces one. |
| Copy all / Copy (group) / Copy value | Nothing. Remembers the values, never `wave`, `rndwave` or `name`. |
| Paste (properties) | Sets only the keys the selected rule reads. The status bar names the keys that were refused. |
| Compare | Lists the differences between the copied rule and the selected one, and offers to copy the compatible values across. |
| Save as preset… | Writes the rule to `rule-presets.txt` in the settings folder. |
| A preset in **Add rule** | Inserts a new rule after the selected one. |

- Every change is one undo step.
- The six built-in presets use the most common values from the corpus. For example, `SNDLVL_140dB` with `position random` is the usual distant random sound, and `time 10,20` / `5,15` are the usual intervals.
- Each rule row shows its number of waves and a badge with its problem count.

## Filter

The filter box hides rules. It never changes the file. Every word must match:

- `loop`, `random`, `nested`: rule type
- `muted`, `soloed`: preview state
- `missing`: a wave the selected game does not have
- `problems` / `warnings`, `errors`: diagnostics inside the rule
- `has:<key>`: the rule sets that key, for example `has:soundlevel`
- any other word: text of a wave, the nested name, or the summary

## Problems

- Each diagnostic names its rule, for example `› rule 3 (playsoundscape)`.
- With no game selected, wave references cannot be checked. One **Info** line per file says so, so an unchecked file is not shown as clean.

## Layout

**View › Focus mode** (F11) hides the side and bottom panels, and brings them back the way they were.
