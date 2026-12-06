# Reprodução / preview de soundscapes

Legenda: **[C]** comprovado · **[H]** hipótese · **[P]** parcial.

## 1. Mecanismo do XBLAH (aba do editor, `XMT.Desktop`)

### Inicialização e arquitetura **[C]**
- Não usa componentes da Source Engine. Usa **NAudio**: cada camada ativa e **cada disparo aleatório** recebem um
  `IWavePlayer` próprio (dispositivo de saída próprio), com `WaveStream` → `ToSampleProvider()` → `VolumeSampleProvider`
  → medidor de pico → `Init()` / `Play()`. **Não há um mixer central**: a mixagem é feita pelo sistema operacional.
- O áudio é lido inteiro para a memória (`PackageFile.Data`, ou seja, arquivo solto ou entrada de VPK) e decodificado:
  PCM e float direto; MS-ADPCM e IMA-ADPCM via ACM no Windows (decodificador próprio fora dele); MP3 via ACM ou NLayer.

### Expansão do soundscape **[C]**
- O soundscape selecionado é "achatado": cada regra `playlooping`/`playrandom` vira uma **camada**, levando a cadeia de
  regras `playsoundscape` acima dela. A recursão evita ciclos com um conjunto de visitados, **sem limite de 8 níveis**.

### Looping **[C]**
- Um `WaveStream` envolvente volta à posição 0 ao chegar ao fim, ou seja, **sempre repete o arquivo inteiro**, mesmo sem
  marcadores. A validação apenas **avisa** que o WAV "has no loop markers, so it plays once and stops".
- Volume: sorteado uma vez em `[min,max]` (fração aleatória guardada na camada) × média `(min+max)/2` de cada
  `playsoundscape` pai, limitado a 0..1.
- Pitch: sorteado em `[min,max]` e limitado a **10..300**. Aplicado **reinterpretando a taxa de amostragem**
  (`rate × pitch/100`), o que muda pitch e velocidade juntos, como na engine.

### Random **[C]**
- Espera entre disparos: uniforme em `[max(time.min,0.25), max(time.max, esse mínimo)]`. O próximo disparo é agendado a
  partir do **fim** do disparo anterior (`max(último fim, 0) + espera`), não a partir do início.
- Wave: escolha uniforme em `rndwave`. Pitch de cada disparo sorteado e limitado a 10..300. Duração do evento = duração do
  arquivo ÷ (pitch/100). Volume sorteado por disparo.
- Uma **timeline de 30 s** ("what the next 30 seconds sound like") é pré-calculada com semente fixa `Random(1234)` e
  realimentada à medida que o tempo avança (janela +31 s).

### Posição, DSP e soundlevel **[C]**
- **Nada de espacialização, DSP, atenuação ou soundlevel no áudio.** Esses valores são apenas editados e validados.
- O seletor **"Listen at"** (`Everywhere`, `Position 0`…`Position 7`, `Random`) funciona como **filtro de audibilidade**:
  - Everywhere → tudo toca;
  - Position N → sons sem posição tocam; sons com posição só tocam se a posição for N; sons `random` não tocam;
  - Random → sons `position random` tocam.
- **Mute** e **Solo** por regra (um único solo por vez). Volumes são reaplicados ao vivo.

## 2. Comportamento da engine (`game/client/c_soundscape.cpp`) **[C]**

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

## 3. Diferenças XBLAH × engine (o que o novo editor deve fazer)

| Item | XBLAH | Engine | Novo editor |
|---|---|---|---|
| Loop sem marcador | repete tudo | toca uma vez | **engine**, com aviso |
| Loop com cue | repete do início | repete de `loopStart` | **engine** |
| Loop sem `volume` | toca a 1.0 | silêncio | **engine** + diagnóstico |
| 1º disparo random | após a espera inteira | após 0.5× a espera | **engine** |
| Base da espera | fim do disparo | início do disparo | **engine** |
| Espera mínima | 0.25 s | nenhuma | **engine** (com proteção contra laço apertado) |
| Volume aninhado | média | sorteio | **engine** |
| Pitch | limitado a 10..300 | sem limite no script (0..255 na prática) | **engine**, limitado a 1..255 |
| `playrandom` sem pitch/volume | pitch 100 / volume 1 | pitch 0 / volume 0 → mudo | **engine** + diagnóstico SS024 |
| Recursão | ilimitada (evita ciclos) | 8 níveis | **engine** + diagnóstico de ciclo |
| DSP/soundlevel/posição | ignorados no áudio | aplicados | modo "aproximado" opcional, rotulado como tal |

## 4. Implementação no novo editor **[C: testes]**

| Peça | Onde | Fidelidade |
|---|---|---|
| Decodificação | `SoundscapeTool.Audio/Decoding` (`WavDecoder`, `AudioDecoder`; MP3 via NLayer) | PCM 8/16/24/32, float, MS-ADPCM, IMA-ADPCM, MP3. `EngineSupported` = o que a engine lê (PCM 8/16, MS-ADPCM, MP3). Loop point do 1º `cue ` ou do 1º loop tipo 0 do `smpl`. Verificado com **todos** os waves do corpus encontrados nas instalações reais: 647 (Garry's Mod) e 814 (TF2), **0 falhas** |
| Mixagem | `Mixing/Mixer` | estéreo float, blocos de 512 quadros, reamostragem linear (`taxa do arquivo / taxa de saída × pitch/100`), loop de `LoopStart` ao fim, rampa de ganho por bloco |
| Saída | `Output/AudioOutput` (NAudio) | WASAPI compartilhado na taxa do dispositivo (testado: 48 kHz), fallback WinMM 44.1 kHz |
| Agendador | `SoundscapeTool.Preview/PreviewEngine` | porta linha a linha de `StartNewSoundscape`, `StartSubSoundscape`, `ProcessPlayLooping/Random/Soundscape`, `AddLoopingSound`, `UpdateLoopingSounds`, `UpdateRandomSounds`, `PlayRandomSound`, `GenerateRandomSoundPosition`, mesma ordem de sorteios, relógio = áudio produzido |
| Ganho/pan | `EngineSpatializer` | `SND_GetGainFromMult`, modo de compatibilidade, `SpatializeChannel`/`GetSpeakerVol` para 2 alto-falantes, `RemapPlayerOrMusicVols`, tipo de wave por caracteres (`@`, `)`, `#`) |
| Ouvinte | `ListenerSetup` | "playsoundscape (raio R)" = exatamente o comando de console (cantos 0–3, só 0–2 habilitados); "todas as posições a N unidades", "só a posição N", "sem posições", "em todo lugar, sem espacialização" (estilo XBLAH, **não** é engine) |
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

**Ainda não portado** (passam o sinal sem alteração e a UI lista): **PTC, CRS, ENV** —
modulação do RVA (`fmoddly`) e do AMP; presets de duração limitada (`duration > 0`); `dsp_water`, `dsp_facingaway`, `dsp_speaker`, `dsp_spatial`; configurações
de saída surround; bypass `#` (CHAR_DRYMIX); **grupos do `soundmixer`** (só o valor de `snd_soundmixer` é rastreado).

Não simulado (rotulado na UI): grupos de `soundmixer`, oclusão pela geometria do
mapa, volume do usuário, HRTF/surround. Sons de mesmo nome emitidos do mesmo lugar em `CHAN_STATIC` são canais
separados no preview; na engine, `S_AlterChannel` afeta só o primeiro encontrado (caso raro, não reproduzido).

## 5. Modos de preview do novo editor (rotulados na UI)

1. **Arquivo** — um wave isolado (Asset Browser).
2. **Simulação de regras** — agendador fiel ao `c_soundscape.cpp` (tempos, sorteios, loops por cue, aninhamento,
   masterVolume, crossfade de 3 s), mixado localmente. Posições são tratadas como no "Listen at" do XBLAH, com opção de
   atenuação aproximada por distância. **Sem DSP de sala.** A UI informa isso.
3. **In game** — gerar o arquivo e o manifesto e usar comandos da engine por console. Comandos verificados no código:
   `soundscape_flush` (recarrega servidor e cliente), `cl_soundscape_flush`, `playsoundscape <nome> [raio]` (força o
   soundscape; posições viram 4 cantos a raio R do jogador), `stopsoundscape`, `cl_soundscape_printdebuginfo`, todos com
   `FCVAR_CHEAT` (exigem `sv_cheats 1`). O canal de envio de comandos ao jogo (ex.: `-hijack`, RCON) é avaliado na Fase 2,
   ainda **não** comprovado.

## Audio editor (loop points)

The **Audio editor** tab cuts a long recording into separate sounds and saves them under the game's `sound/` folder.
It is an original feature of this tool (not something observed in XBLAH's editor), built on what the engine's WAVE loader reads:

- A WAVE loops only if it has a `cue ` chunk or a `smpl` chunk with a loop; the engine starts the loop at that sample and plays to the **end of the file** (the loop end is ignored). MP3 files never loop.
- When a sound is marked as a loop, `WaveWriter` writes both chunks (cue point = loop start, one forward `smpl` loop ending at the last frame) so `WavDecoder`, and the engine, find it. A `playlooping` rule then repeats it from the loop start.
- Adding a selection asks "Is this a loop?" (GoldWave-style); the loop starts at the beginning of the sound unless moved with **Loop starts here**.
- Output is 16-bit PCM, optionally mixed to mono. Names and folders are validated (no `..`, no path separators in names), existing files are only replaced after confirmation, and files are written through a temporary file.
- Waveform: wheel scrolls, Ctrl+wheel zooms at the pointer, middle button pans; a 256-frame min/max table keeps long files fast.

Not verified by ear or in-game: the saved loops were checked by re-decoding the written files, not by playing them in a Source game.
