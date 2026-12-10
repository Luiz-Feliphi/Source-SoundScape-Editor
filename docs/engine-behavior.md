# Comportamento da engine e implementação do preview

Legenda: **[C]** comprovado (código da engine ou teste) · **[H]** hipótese · **[P]** parcial.
Fonte principal: `game/client/c_soundscape.cpp` e arquivos relacionados da Source Engine.

## 1. Comportamento da engine (`game/client/c_soundscape.cpp`) **[C]**

| Aspecto | Engine |
|---|---|
| Ativação | `StartNewSoundscape`: loops atuais recebem alvo 0 (fade); `m_loopingSoundId++`; random sounds limpos |
| Crossfade | `soundscape_fadetime` = 3 s (`Approach` linear do volume atual ao alvo). Loops idênticos (mesmo wave, pitch, ambiente ou mesma posição) **são reaproveitados** sem reinício |
| Loop ambiente | `EmitAmbientSound` começando em volume 0 com fade de entrada; sem posição |
| Loop posicionado | `CHAN_STATIC` na posição `localSound[i]`, começa em 0.05. **Suprimido** se o bit `i` de `localBits` não existe ou se `i > 31` |
| Volume do loop | sorteado **uma vez** ao iniciar × masterVolume. Padrão **0** (sem `volume` = não toca) |
| Random: 1º disparo | `agora + 0.5 × RandomInterval(time)` |
| Random: seguintes | `agora + RandomInterval(time)`, medido a partir do **início** do disparo (não do fim) |
| Random: por disparo | wave uniforme; volume, pitch e soundlevel sorteados (pitch e soundlevel truncados para `int`) |
| Random: valores padrão | `randomsound_t::Init()` faz `memset(0)`: **volume 0, pitch 0, soundlevel 0 (`SNDLVL_NONE`)**. `S_StartStaticSound`/`S_StartDynamicSound` ignoram som com pitch 0 ("Ignored, called with pitch 0") → `playrandom` sem `pitch` ou sem `volume` é **mudo** no jogo. Confirmado no corpus: os 690 `playrandom` reais têm `pitch`, `volume` e `time` |
| Random ambiente | sem `position`: `EmitAmbientSound` → `SNDLVL_NONE`, sem espacialização |
| Override de posição | `ambientpositionoverride` torna posicionados os sons sem `position`; `positionoverride` (que também define o ambient override) substitui a posição dos sons com `position` numérica. Em `ProcessPlayRandom`, `position random` deixa o índice em -1: cai no ramo do ambient override e **continua aleatório** (`randomPosition = false` só ocorre no ramo de posição numérica). Coberto por `PositionOverrideAppliesToEverySoundOfTheNestedSoundscape` |
| Random `position random` | ponto num círculo de raio 36 unidades em volta do ouvinte (ângulo aleatório) |
| Aninhamento | `masterVolume *= RandomInterval(volume)` (sorteado, não a média); DSP proibido em sub-soundscapes; recursão > 8 aborta |
| Soundlevel | `SNDLVL_*` por nome; atenuação `a` → `50 + 20/a` dB; ATTN_NORM 0.8 → 75 dB |
| Loop do WAV | só se houver chunk `cue ` (1º cue) ou `smpl` (1º loop): repete de `loopStart` até o **fim** do arquivo. Sem marcador = toca uma vez. MP3 não faz loop |
| Posições | `env_soundscape` `position0..7` → entidades → `localBits`/`localSound`. `soundscape_forced`/debug usa 4 cantos a raio R |
| Limites do `EmitSound` | `CEngineSoundClient::EmitSoundInternal` (`engine/EngineSoundClient.cpp`) **descarta** sons posicionados com volume fora de 0–1, pitch fora de 0–255 ou soundlevel fora de 0–511 (só um `Warning`). Loop posicionado: as atualizações de fade acima de 1 são recusadas → o volume para logo abaixo de 1. Random posicionado: o disparo é perdido. Sons ambientes (`EmitAmbientSound` → `S_StartStaticSound`) não passam por isso: volume limitado a 255/255 |
| Soundlevel 256–511 | `SNDLEVEL_IS_COMPATIBILITY_MODE`: nível − 256 com **atenuação linear do GoldSrc** (`SND_GetGain`: `ganho = clamp(1 − dist × SNDLVL_TO_ATTN(nível)/1000)`). Atenuações pequenas geram isso: `"attenuation" ".07"` → 335 → nível 79 (corpus: `2fort.OutdoorFort`) |
| Mudança de volume em som parado | `S_StartStaticSound`/`S_StartDynamicSound` com `SND_CHANGE_VOL`: se o canal não existe (o wave sem loop já terminou), o som é **reiniciado** ("fall through … go ahead and start it up"). Logo, um `playlooping` com wave sem marcador recomeça a cada atualização **enquanto estiver em fade** e depois termina de vez |
| Reuso com posição diferente | `AddLoopingSound` para o som antigo na hora e o reinicia no mesmo slot, com o volume atual do slot |
| Ganho e pan (2 alto-falantes) | `SND_GetGainFromMult` (`sound_shared.cpp`): convars `snd_refdist` 36, `snd_refdb` 60, perda de folhagem 4 dB/1200 un., compressão acima de 0.5 (expoente 2.5, interpolado sem limite acima de 90 dB), piso `snd_gain_min` 0.01. Pan: `GetSpeakerVol` com 4 alto-falantes virtuais a 45/135/225/315° e curva `1 − (dif/90)^1.5`, traseiros somados ×0.75 nos dianteiros. Som sem atenuação (dist_mult 0) ou `CHAR_OMNI` (`@`, ou wave estéreo sem `)` no mundo) não tem pan (0.9 em cada lado). Sons do jogador local (todos os ambientes) recebem `RemapPlayerOrMusicVols`: cada canal = soma dos dois |

## 2. Implementação neste editor **[C: testes]**

| Peça | Onde | Fidelidade |
|---|---|---|
| Decodificação | `SoundscapeTool.Audio/Decoding` (`WavDecoder`, `AudioDecoder`; MP3 via NLayer) | PCM 8/16/24/32, float, MS-ADPCM, IMA-ADPCM, MP3. `EngineSupported` = o que a engine lê (PCM 8/16, MS-ADPCM, MP3). Loop point do 1º `cue ` ou do 1º loop tipo 0 do `smpl`. Verificado com **todos** os waves do corpus encontrados nas instalações reais: 647 (Garry's Mod) e 814 (TF2), **0 falhas** |
| Mixagem | `Mixing/Mixer` | estéreo float, blocos de 512 quadros, reamostragem linear (`taxa do arquivo / taxa de saída × pitch/100`), loop de `LoopStart` ao fim, rampa de ganho por bloco |
| Saída | `Output/AudioOutput` (NAudio) | WASAPI compartilhado na taxa do dispositivo (testado: 48 kHz), fallback WinMM 44.1 kHz |
| Agendador | `SoundscapeTool.Preview/PreviewEngine` | porta linha a linha de `StartNewSoundscape`, `StartSubSoundscape`, `ProcessPlayLooping/Random/Soundscape`, `AddLoopingSound`, `UpdateLoopingSounds`, `UpdateRandomSounds`, `PlayRandomSound`, `GenerateRandomSoundPosition`, mesma ordem de sorteios, relógio = áudio produzido |
| Ganho/pan | `EngineSpatializer` | `SND_GetGainFromMult`, modo de compatibilidade, `SpatializeChannel`/`GetSpeakerVol` para 2 alto-falantes, `RemapPlayerOrMusicVols`, tipo de wave por caracteres (`@`, `)`, `#`) |
| Ouvinte | `ListenerSetup` | "playsoundscape (raio R)" = exatamente o comando de console (cantos 0–3, só 0–2 habilitados); "todas as posições a N unidades", "só a posição N", "sem posições", "em todo lugar, sem espacialização" (**não** é engine) |
| Snapshot do script | `PreviewProgram` | cópia imutável feita na thread da UI (comentários removidos, condicionais `[$X360]` avaliadas como PC) — a thread de áudio nunca lê o documento editável |
| Cache | `ClipCache` | thread-safe, guarda também falhas, orçamento de memória (768 MB) com descarte dos mais antigos |
| Controles só de preview | `PreviewControls` | mute, solo, ganho por camada, variante forçada de `rndwave`, escala global de pitch, "disparar agora". Não existem na engine e são marcados assim na UI |

**Estado de DSP [C: testes `PreviewEngineTests`]** — `DspState` replica `StartNewSoundscape`/`ProcessDSP*`: `dsp` → `dsp_room` e
`dsp_player` ficam como estão se o próximo soundscape não os define (são convars); `dsp_volume` (padrão 1.0) e
`soundmixer` (`snd_soundmixer`, padrão `Default_Mix`) **voltam ao padrão** (`Revert`) se o soundscape raiz não os
escreve; sub-soundscapes (`playsoundscape`) nunca os alteram; `dsp_volume` não numérico vira 0 (`GetFloat`). Mostrado
na UI como "GAME STATE". Fontes: `c_soundscape.cpp` (`StartNewSoundscape`, `ProcessDSP`, `ProcessDSPPlayer`,
`ProcessSoundMixer`, `ProcessDSPVolume`), `EngineSoundClient.cpp` (`SetRoomType`, `SetPlayerDSP`).
**Áudio do DSP [C: testes `DspTests`; não validado de ouvido contra o jogo]** — `SoundscapeTool.Audio/Dsp`:
- `DspPresetFile` lê o `scripts/dsp_presets.txt` **do jogo ativo** (como `DSP_LoadPresetFile`): cabeçalho
  `{ id tipo mixMin mixMax duração fade dbMin dbMixDrop }` e processadores `{ TIPO p0…p15 }`. Ids ≥ nº de presets ou iguais ao atual são ignorados (`DSP_SetPreset`).
- Processadores portados de `snd_dsp.cpp`: **FLT** (IIR de 1ª ordem em 1–4 seções, LP/HP/BP, coeficientes quantizados a 12 bits),
  **DLY** (os 7 tipos, `DLY_SetNormalizingGain`, 4 taps), **RVA** (atrasos paralelos, `RVA_ConstructDelays`, filtro de saída, taps),
  **DFR** (difusor all-pass em série), **AMP** (ganho e clipping; a automodulação não). Atrasos e cortes convertidos para a taxa do dispositivo.
- `DspChannel` = um `dsp_t` estéreo→mono: média L/R → preset → L=R, com **crossfade** entre presets (200 ms na sala, 100 ms no jogador, ou o
  `fade` do preset anterior; negativo = exponencial). Um preset novo só entra quando o crossfade anterior terminou (`CheckNewDspPresets`).
- `DspBus` = `MIX_PaintChannels`: cada som vai para o barramento seco (×(1−dspmix)) e para o da sala (×min(dspmix·dsp_volume,1)); a sala passa pelo
  efeito, soma-se ao seco, e o `dsp_player` processa a soma. `dspmix` = `SND_GetDspMix` (distância 0..1440, `mix_min/max` do preset, `db_min`/`db_mixdrop`;
  som ambiente = 12 unidades, nível 0). Cada som guarda a faixa de mix que o preset tinha **quando começou**; um preset trocado no mesmo tick vale só para os próximos.
- `dsp 1` (sala automática) precisa da geometria do mapa: sem ela o preset automático é 0 e a sala fica seca (como a engine sem detecção).

**LFO, EFO e MDY** (`DspModulators.cs`): LFO é o oscilador de tabela (512 amostras + 1 zerada, passo em ponto fixo de 20 bits); como processador de cadeia
ignora a entrada e emite a onda unipolar, que é o zumbido dos presets "shock muffle" (35–37). EFO é o seguidor de envelope com gate
(histerese de 1000, rampas de ataque e decaimento, decaimento exponencial opcional; sem limiar a saída é o envelope). MDY é o atraso cujo tempo salta para um
valor aleatório menor e desliza por crossfade (só nos tipos PLAIN e DLINEAR; os demais tocam sem o deslize). Rampas e constante de tempo do envelope
seguem a taxa do dispositivo. Divergência da engine: após o fim de um LFO one-shot a engine lê além da tabela; aqui mantém-se o último valor.

**PTC, CRS, ENV e modulações [C: testes `DspTests`]** — **PTC** (fatias de `timeslice` ms alongadas/encurtadas por repetição ou corte com crossfade linear e
relidas a `pitch`×; uma fatia de latência), **CRS** (LFO varre a derivação de um atraso linear de até 100 ms × profundidade, glide de 5 ms, `mix`),
**ENV** (ADSR one-shot; rampas de no máximo 1 passo de 1/16384 por amostra que terminam no tempo, mesmo sem chegar ao alvo — um ataque de 10 ms
chega a ~0,027; sustain plano termina na primeira amostra; depois do release, silêncio), `fmoddly` do RVA (cada atraso vira MDY: profundidade
`moddly` ms, troca a cada `modrate` passagens, glide ≤ 20 ms) e automodulação do AMP (a cada 1/rate s, glide até ganho×(1−depth) ou ganho,
aleatório ou alternado). **`dsp_water`**: opção "Underwater" do preview; o preset (14) roda sobre a mixagem inteira antes do `dsp_player`.
**Com mapa (.bsp) carregado em "Map…":** oclusão, atrasos do `dsp_spatial` e sala automática do `dsp 1`. **`dsp_facingaway`**: caixa no preview
(padrão 0); waves estéreo `<` fazem crossfade frente/trás pelo `dspface` (frente do mundo = +X). **Ainda não portado:** `dsp_speaker`, presets de duração limitada (`duration > 0`), saída surround, bypass `#` (CHAR_DRYMIX).

**Soundmixer [C: testes `SoundMixerTests`; não comparado de ouvido com o jogo]** — `SoundMixers.cs` reimplementa os `MXR_*` de
`snd_dma.cpp`: lê o `scripts/soundmixers.txt` do jogo ativo (`GROUPRULES` com 11 colunas, depois `mixer { grupo volume }`; limites 80/32/31),
põe cada som em até 8 grupos por substring de diretório/classe, canal e faixa de nível (som ambiente = classe do jogador, `CHAN_STATIC`, nível 0;
posicionado = `CWorld`), aplica o volume do **primeiro** grupo que o mixer define (`MXR_GetVolFromMixGroup`) e o ducking a 10 Hz
(ataque 0,5 s, liberação 2,5 s). Nome de mixer desconhecido mantém o anterior, como `MXR_SetCurrentSoundMixer`. A classe do jogador vem
da pasta do jogo (`tf` → `CTFPlayer`, `garrysmod` → `CGMOD_Player`…). O ducking só vê os sons do soundscape (no jogo, tiros e falas também duckam).

Não simulado (rotulado na UI): oclusão pela geometria do
mapa, volume do usuário, HRTF/surround. Sons de mesmo nome emitidos do mesmo lugar em `CHAN_STATIC` são canais
separados no preview; na engine, `S_AlterChannel` afeta só o primeiro encontrado (caso raro, não reproduzido).

## 3. Modos de preview (rotulados na UI)

1. **Arquivo** — um wave isolado (Asset Browser).
2. **Simulação de regras** — agendador fiel ao `c_soundscape.cpp` (tempos, sorteios, loops por cue, aninhamento,
   masterVolume, crossfade de 3 s), mixado localmente. Posições são colocadas em volta do ouvinte, com opção de
   atenuação aproximada por distância. **Sem DSP de sala.** A UI informa isso.
3. **In game** — gerar o arquivo e o manifesto e usar comandos da engine por console. Comandos verificados no código:
   `soundscape_flush` (recarrega servidor e cliente), `cl_soundscape_flush`, `playsoundscape <nome> [raio]` (força o
   soundscape; posições viram 4 cantos a raio R do jogador), `stopsoundscape`, `cl_soundscape_printdebuginfo`, todos com
   `FCVAR_CHEAT` (exigem `sv_cheats 1`). Botão **▶ In game**: envia `sv_cheats 1; cl_soundscape_flush; playsoundscape <nome>` (não `soundscape_flush`: o servidor responde com um `cl_soundscape_flush` num frame seguinte que desfaz o soundscape forçado; verificado no Garry's Mod) por
   `WM_COPYDATA` à janela `Valve001` (o caminho do Hammer: `sys_mainwind.cpp` → `Cbuf_AddText`; a classe existe nos engine.dll de TF2 e GMod).
   **Não testado contra um jogo rodando.**

## 4. Perfis de engine (`EngineProfile`) **[B: client.dll lido; testes em `EngineProfileTests`]**

O código vazado de 2013 não é o que todo jogo roda. As listas de chaves abaixo foram lidas das tabelas de strings
que cada `client.dll` compara em `C_SoundscapeSystem` (objdump + pefile, x64). O perfil é escolhido pela pasta do
jogo ativo (`garrysmod` → Garry's Mod; `portal2`/`csgo`/`left4dead*`/`swarm` → engine source; resto → Source 2013),
ou à mão no preview ("Engine"). Validador, editor e simulação seguem o mesmo perfil.

| Escopo | TF2 x64 (`Source2013`) | Garry's Mod x64 (`GarrysMod`) |
|---|---|---|
| soundscape | dsp, dsp_player, dsp_volume, playlooping/random/soundscape (0x180224680) | + **fadetime** (0x1801fd320) |
| playlooping | volume, pitch, wave, position, attenuation, soundlevel, suppress_on_restore (0x180223810) | + **origin**, **radius**, `position "random"` (0x1801fbd00) |
| playrandom | + time, rndwave, position random (0x180223c10) | + **origin** (0x1801fc350) |
| playsoundscape | volume, position, positionoverride, ambientpositionoverride, name, soundlevel (0x1802240d0) | + **ambientoriginoverride** (0x1801fc9f0) |

- **Os dois leem `Soundmixer`** (correção: a versão anterior dizia o contrário). Varredura de referências LEA no client.dll x64:
  TF2 0x180224809 e GMod 0x1801fd51a, no mesmo tratador que `dsp_player`/`playlooping`/`dsp_volume`. Nenhum lê `dsp_spatial`.
- `positionoverride`, `ambientpositionoverride` e `ambientoriginoverride` são chaves de **playsoundscape**, não do
  soundscape.
- **fadetime (GMod)**: só no soundscape raiz; se `atof > 0`, os loops adicionados *depois* da chave entram com
  taxa `1/fadetime`. Os loops antigos saem com a taxa de `soundscape_fadetime` (3 s se ≤ 0). É transição de
  soundscape, não fade do arquivo de áudio.
- **fadetime (Portal 2, perfil `engine-source`)**: segundo a wiki da Valve (testado lá em Portal 2), não em binário.
  Mesma regra de 0 → `soundscape_fadetime` → 3 s; o preview usa fade linear a `1/fadetime`. Em jogos sem a chave
  (TF2, CS:S) um `volume` acima de 1 alonga o fade-out (a aproximação linear leva mais tempo até 0).
- **Curva do fade (GMod, 0x1801fdc90)**: `t += frametime·taxa`; volume = `início + (alvo − início)·f`, com
  `f = sin(t·π/2)` subindo e `1 − cos(t·π/2)` descendo; em `t ≥ 1` vira o alvo. As funções sin/cos foram
  confirmadas chamando-as na própria DLL. TF2 usa a aproximação linear do código 2013 (inferido: nenhuma curva no
  update do TF2).
- **origin / ambientoriginoverride (GMod)**: `"x,y,z"` lido com strtok em vírgulas (vazios pulados), até 3 `atof`,
  faltantes = 0. Precedência no loop: `position random` → origin próprio ou origem ambiente → ambiente → índice.
  No random, `ambientoriginoverride` cancela `position random`. A origem ambiente substitui a herdada.
- No preview, pontos do mapa são colocados relativos a um ouvinte com posição e yaw editáveis ("Listener at").

**`radius` (GMod) [B: client.dll x64, UpdateLoopingSounds 0x1801fdc90; C: `EngineProfileTests`]:** soundlevel 0 e, a cada frame, o volume vira
1 dentro do raio, 1/(1 + 0,5·(d − r)/r) fora, e além de 100×r tende a 0,01 a 1/s (d = jogador → loop; loop ambiente: → origem do mapa).
A chave `volume` é sobrescrita. **Não verificado:** comportamento
de Portal 2, CS:GO e L4D; preview executado pela engine real (ver modo 3, ainda não comprovado).

## Audio editor (loop points)

The **Audio editor** tab cuts a long recording into separate sounds and saves them under the game's `sound/` folder.
It is an original feature of this tool built on what the engine's WAVE loader reads:

- A WAVE loops only if it has a `cue ` chunk or a `smpl` chunk with a loop; the engine starts the loop at that sample and plays to the **end of the file** (the loop end is ignored). MP3 files never loop.
- When a sound is marked as a loop, `WaveWriter` writes both chunks (cue point = loop start, one forward `smpl` loop ending at the last frame) so `WavDecoder`, and the engine, find it. A `playlooping` rule then repeats it from the loop start.
- Adding a selection asks "Is this a loop?" (GoldWave-style); the loop starts at the beginning of the sound unless moved with **Loop starts here**.
- Output is 16-bit PCM, optionally mixed to mono. Names and folders are validated (no `..`, no path separators in names), existing files are only replaced after confirmation, and files are written through a temporary file.
- Waveform: wheel scrolls, Ctrl+wheel zooms at the pointer, middle button pans; a 256-frame min/max table keeps long files fast.

Not verified by ear or in-game: the saved loops were checked by re-decoding the written files, not by playing them in a Source game.
