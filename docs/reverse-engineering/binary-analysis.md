# Análise binária

Legenda: **[C]** comprovado · **[H]** hipótese · **[P]** parcial.

## Formato dos executáveis

- `XBLAH's Modding Tool.exe`: apphost do .NET (PE x64) que carrega `XMT.Desktop.dll` via `hostfxr`/`hostpolicy` **[C]**.
- Todos os `XMT.*.dll` são assemblies **IL gerenciado** (metadados CLI v4.0.30319), x64 **[C]**.
  Por isso a ferramenta certa é um descompilador .NET, não um desassemblador nativo: Ghidra (indisponível nesta sessão) não traria ganho.
- `XMT.Plugin.Source.dll`: 3,8 MB, MVID `305cae73-c50a-488e-8cca-b80238fffbcf`, SHA-256 `bbe03ca4…a930b`; 1577 TypeDefs, 12283 métodos (inventário REA) **[C]**.
- `XMT.Desktop.dll`: 13,8 MB, 2983 tipos (1632 de nível superior descompilados), praticamente todos com nomes ofuscados **[C]**.

## Proteção / ofuscação

- **Achatamento de fluxo de controle**: cada método vira `while(true){ switch((num ^ K) % N) … }` com constantes opacas **[C]**.
- **Renomeação** de campos privados, tipos aninhados e quase todos os tipos de `XMT.Desktop` (ex.: `_EeE1Mv5Icc5VbDUSVBdyfugfe4E` = aba do editor de soundscapes) **[C]**.
- Literais de string **não** são cifrados, o que permitiu mapear a UI pelos textos **[C]**.
- Um método async de `XMT.Desktop` (`_JrOiDU7WTgzl3T2FuptR6g1e0ab._fEql33r2tj3dXF3WarIMeG6Vj3y`) quebra a reconstrução async/await do ILSpy. Solução adotada: descompilar tipo a tipo com `AsyncAwait = false` **[C]**.

## Bibliotecas de áudio e uso real

| API | Onde | Para quê |
|---|---|---|
| `NAudio.Wave.WaveFileReader` | decodificador `_eZdrFugjli0MvzLXFhS7V1U5PAH` | leitura de WAV **[C]** |
| `WaveFormatConversionStream.CreatePcmStream` | idem | MS-ADPCM e IMA/DVI-ADPCM → PCM no Windows (ACM) **[C]** |
| `Mp3FileReaderBase` + `AcmMp3FrameDecompressor` / decompressor próprio (NLayer) | idem | MP3: ACM no Windows, NLayer fora dele **[C]** |
| `MediaFoundationEncoder.EncodeToMp3` | idem | conversão WAV → MP3 (outras ferramentas) **[C]** |
| `IWavePlayer`, `VolumeSampleProvider`, `WaveStream` | aba do editor | preview: **um dispositivo de saída por camada e por disparo** **[C]** |

Detecção de formato: os 4 primeiros bytes `RIFF` indicam WAV; qualquer outra coisa é aberta como MP3 **[C]**.
WAV com outras codificações gera o erro "This WAV's encoding (X) can't be played." **[C]**

## Strings relevantes (amostra)

- Arquivos: `scripts/soundscapes_manifest.txt`, `soundscapes_`, `soundscapes_*.txt`, filtro `Valve Soundscape Files (*.txt)|*.txt` **[C]**
- Validação: `has no wave, so it plays nothing.`, `which isn't in sound/.`, `which has no loop markers, so it plays once and stops.`, `which no soundscape file defines.`, `nests itself:`, `is defined twice in this file; the engine keeps one of them.`, `has no sound level, attenuation or position, and this game skips every shot of a random rule like that.` **[C]**
- Compilador de mapas: `-incsoundscape`, `scripts/soundscapes_`, `Attempting to update soundscape` **[C]**

## Comunicação com jogos

- Nenhuma IPC/socket com o jogo foi observada no editor de soundscapes. O preview é **local** (NAudio) **[C]**, e a única ponte com a engine é o arquivo salvo (mais o manifesto) **[H: não há preview "in game"]**.
- O editor lê BSPs do mod para descobrir quais mapas usam cada soundscape (`env_soundscape`) ("Still reading the maps…", "Used in N maps") **[C, strings]** / **[P, implementação não lida]**.
