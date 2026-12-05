# Editor de soundscapes: modelo, parsing e serialização

Legenda: **[C]** comprovado · **[H]** hipótese · **[P]** parcial. Fontes: `XMT.Plugin.Source.dll`
(`XMT.Source.CS.Files.Sounds.*`), descompilado; `c_soundscape.cpp` da engine.

## Modelo de dados do XBLAH **[C]**

```
SoundscapeFile
  Entries : List<SoundscapeEntry>
SoundscapeEntry
  Name, DSP:int (0), DSPSpatial:int (0), DSPVolume:float (1.0)
  Rules : List<SoundscapeRule>
  ExtraKeys : List<KeyValue>          ← chaves desconhecidas do bloco, preservadas
SoundscapeRule
  Rule : LOOPING | RANDOM | SOUNDSCAPE
  Waves : List<SoundscapeWave>
  Volume, Time, Pitch : (Min, Max)    padrões 1,1 · 1,1 · 100,100
  Position:int (-1), PositionRandom:bool
  Attenuation:float (0.8), HasAttenuation, AttenuationAfterSoundlevel
  Soundlevel:string ("")
  Name:string                        ← nome aninhado (playsoundscape)
  ExtraKeys : List<KeyValue>
SoundscapeWave
  Value (texto original), Path (sem prefixos de caracteres de som), RelativePath = "sound/" + Path
```

`Path` remove prefixos de caracteres especiais de som do início do valor: `*?!#><^@)(}$~&+\``
(equivalente ao `PSkipSoundChars` da engine) e normaliza `\` → `/` **[C]**.

## Parsing (`FromKeyValue`) **[C]**

1. O arquivo é lido como KeyValues com uma raiz falsa; **cada filho da raiz com chave não vazia é um soundscape**.
2. No soundscape, `dsp`, `dsp_spatial` e `dsp_volume` são lidos como números. Os blocos `playlooping`, `playrandom` e
   `playsoundscape` viram regras. **Qualquer outra chave do soundscape vai para `ExtraKeys`**. Chaves reconhecidas
   (`dsp`, `dsp_spatial`, `dsp_volume`, `play*`) nunca vão para `ExtraKeys`.
3. `playlooping`: lê `time`, `volume`, `pitch`, `attenuation`, `soundlevel`, `position` e o **primeiro** `wave`.
4. `playrandom`: idem, e as waves vêm **somente** dos filhos de `rndwave`.
5. `playsoundscape`: `name`, `volume` e `positionoverride` (este gravado em `Position`).
6. Chaves de regra fora do conjunto conhecido vão para `ExtraKeys` da regra. Conjuntos conhecidos:
   - LOOPING: `volume pitch position soundlevel attenuation wave rndwave`
   - RANDOM: `time volume pitch position soundlevel attenuation wave rndwave`
   - SOUNDSCAPE: `name volume positionoverride`
7. Números: `ParseNumber` aceita `.5` (prefixa `0`), cultura invariante. Valor vazio ou inválido assume o padrão.
   `ParseRange` divide por `,`, usa o **primeiro e o último** itens e **troca min/max se invertidos**.
8. A comparação de chaves não diferencia maiúsculas e minúsculas.

### Perdas de dados do XBLAH (bugs a **não** reproduzir)

| Caso | XBLAH | Engine |
|---|---|---|
| Vários `wave` em `playlooping` | só o 1º é lido. Os demais estão no conjunto "conhecido", então **são descartados** | só o **último** vale (cada `wave` sobrescreve `pSoundName`) |
| `wave` direto em `playrandom` (sem `rndwave`) | descartado | ignorado ("Unknown command") |
| `rndwave` em `playlooping` | descartado | ignorado |
| `position` e `ambientpositionoverride` em `playsoundscape` | `position` é **descartado** (não está no conjunto); `ambientpositionoverride` vai para ExtraKeys | ambos têm efeito |
| Comentários `//` | perdidos (KeyValue não os guarda) | — |
| Condicionais `[$X360]` | preservadas via `OSFilter` | suportadas |
| Formatação e ordem | regravadas (ordem canônica: dsp… → ExtraKeys → regras) | — |

## Serialização (`ToKeyValue`) **[C]**

- Soundscape: `dsp` sempre; `dsp_spatial` se ≠ 0; `dsp_volume` se ≠ 1; depois as ExtraKeys, depois as regras.
- `playlooping` / `playrandom`: `time` (só random), `volume`, `pitch`, `position` (número ou `random`, omitido se < 0);
  `soundlevel` e `attenuation` na ordem original (`AttenuationAfterSoundlevel`). Looping escreve `wave`; random escreve
  `rndwave { wave … }`, ignorando waves vazias e omitindo o bloco se ficar vazio. Por fim, as ExtraKeys.
- Intervalos: `min` se min == max, senão `min,max`. Números arredondados a 4 casas, cultura invariante.
- Gravação em UTF-8 sem BOM, chaves sem aspas no manifesto (`quotedKeys:false`).

## Manifesto **[C]**

- Caminho: `scripts/soundscapes_manifest.txt`, raiz `soundscapes_manifest { "file" "scripts/…" }`.
- `CreateManifest()`: primeiro inclui os arquivos listados nos manifestos **somente leitura** (do jogo base) que ainda
  existem; depois todos os `scripts/*.txt` que são scripts de soundscape. Remove duplicatas, mantendo a ordem.
- É script de soundscape: extensão `txt` e nome `soundscapes` ou `soundscapes_*`, exceto `soundscapes_manifest`.
- A engine carrega **apenas** o que o manifesto lista (`C_SoundscapeSystem::Init`), e a falta do manifesto é um `Error` fatal.

## Regras oficiais (engine) — referência para validação

| Bloco | Chave | Semântica na engine (`c_soundscape.cpp`) |
|---|---|---|
| soundscape | `dsp` | `SetRoomType(int)`; ignorado em sub-soundscapes |
| soundscape | `dsp_player` | `SetPlayerDSP(int)`; ignorado em sub-soundscapes |
| soundscape | `dsp_volume` | define o cvar `dsp_volume`; revertido se o soundscape não o define |
| soundscape | `soundmixer` | define o cvar `snd_soundmixer` |
| soundscape | `dsp_spatial` | **não existe** nesta engine (só XBLAH/outros ramos) → "Unknown command" |
| playlooping | `volume` | intervalo, sorteado uma vez × masterVolume. **Padrão 0: sem `volume`, o loop não toca** |
| playlooping | `pitch` | intervalo, padrão 100 |
| playlooping | `wave` | a **última** ocorrência vale |
| playlooping | `position` | inteiro + `startingPosition` |
| playlooping | `attenuation` | intervalo → `ATTN_TO_SNDLVL(a) = 50 + 20/a` (0 → 0) |
| playlooping | `soundlevel` | `SNDLVL_*` por nome ou intervalo numérico |
| playlooping | `suppress_on_restore` | não reinicia ao carregar save |
| playrandom | `time` | intervalo de espera entre disparos |
| playrandom | `volume`, `pitch`, `soundlevel`, `attenuation` | intervalos **sorteados a cada disparo** |
| playrandom | `rndwave` | lista; sorteio uniforme entre os filhos (qualquer chave, usa o valor) |
| playrandom | `position` | inteiro ou `random` |
| playsoundscape | `name` | soundscape aninhado; recursão máx. 8 |
| playsoundscape | `volume` | multiplica o masterVolume (intervalo sorteado) |
| playsoundscape | `position` | desloca `startingPosition` |
| playsoundscape | `positionoverride` | força posição de todos os sons (e dos ambientes) |
| playsoundscape | `ambientpositionoverride` | força posição dos sons ambientes |
| playsoundscape | `soundlevel` | não suportado ("not supported on sub-soundscapes") |

`fadetime` **não** é chave de script: é o cvar `soundscape_fadetime` (padrão 3 s, crossfade entre soundscapes).
`origin` e `random` **não** são chaves (`random` é um valor de `position`). `ambientposition` não existe; o nome correto é
`ambientpositionoverride`.

### Formato de intervalo (`ReadInterval`) **[C]**

`strtok` por `,`; `start = atof(tok1)`, `range = atof(tok2) - start`. Consequências:
- `"8 20"` → 8 fixo (o espaço **não** separa; atof para no espaço).
- `"20,8"` → range negativo, válido: sorteia em [8, 20].
- `"a,b,c"` → usa `a` e `b` (XBLAH usa `a` e `c`).
- Texto não numérico → 0.

## Estatística do corpus (92 arquivos) **[C]**

`rndwave/wave` 3589 · `playlooping/volume` 1158 · `playlooping/wave` 1155 · `playsoundscape/name` 902 · `dsp` 659 ·
`playsoundscape/positionoverride` 335 · `playrandom/position` 326 · `playlooping/attenuation` 139 ·
`playsoundscape/position` 26 · `dsp_volume` 21 · `playsoundscape/ambientpositionoverride` 12 · `soundmixer` 3 ·
`suppress_on_restore` 1. Há 4467 comentários `//`. `soundscapes_port.txt` usa chaves sem aspas (`name "port.Outside"`).
`soundscapes_example.txt` é sintético: usa intervalos separados por espaço e `wave` direto em `playrandom`.
