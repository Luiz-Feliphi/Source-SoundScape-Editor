# Visão geral do XBLAH's Modding Tool

> Fase 1 — investigação. Legenda de confiança usada em todos os documentos:
> **[C]** comprovado (evidência em binário/código/arquivo), **[H]** hipótese, **[P]** parcialmente compreendido.

## Identificação

| Item | Valor | Evidência |
|---|---|---|
| Instalação | `C:\Users\banke\AppData\Local\XBLAHsModdingTool` | listagem de diretório **[C]** |
| Versão | 3.0.17 | `packages\XBLAHsModdingTool-3.0.17-full.nupkg`, `current\sq.version` **[C]** |
| Atualizador | Velopack (`Update.exe`, `Velopack.dll`, `.velopack_lock`) | arquivos presentes **[C]** |
| Executável principal | `current\XBLAH's Modding Tool.exe` (apphost .NET, 172 KB) + `XMT.Desktop.dll` | `XMT.Desktop.runtimeconfig.json`, `hostfxr.dll` **[C]** |
| Runtime | .NET 10 *self-contained* (`coreclr.dll`, `mscordaccore_amd64_amd64_10.0.1226.42308.dll`) | nomes de DLL do runtime **[C]** |
| Total | 1830 arquivos, ~257 MB (259 DLLs, 1088 PNG, 192 VDF) | contagem **[C]** |

## Tecnologias (com evidência técnica, não pela aparência)

| Camada | Tecnologia | Evidência |
|---|---|---|
| UI | **Avalonia UI** (Skia, Fluent, Win32/X11/Native) + `ModernAvalonia.dll` | `Avalonia.*.dll` **[C]** |
| Editor de texto | **AvaloniaEdit** | `AvaloniaEdit.dll` **[C]** |
| Áudio | **NAudio** (Core, Wasapi, WinMM) | DLLs + `using NAudio.Wave` no código descompilado do editor **[C]** |
| MP3 | **NLayer** | `NLayer.dll` **[C]** |
| 3D / viewport | OpenTK, Silk.NET Vulkan, shaderc, `CSharp3D.Avalonia` | DLLs **[C]** (fora do escopo de soundscapes) |
| Outros | Newtonsoft.Json, ZstdSharp, DiscordRPC, WebView2 | DLLs **[C]** |
| Ofuscação | Fluxo de controle achatado (`switch` sobre constantes XOR) e nomes privados aleatórios. Tipos públicos de `XMT.Plugin.Source.dll` mantêm nomes; `XMT.Desktop.dll` está quase todo renomeado | descompilação **[C]** |

## Assemblies próprios relevantes

| Assembly | Papel em soundscapes |
|---|---|
| `XMT.Plugin.Source.dll` | **Modelo e (de)serialização**: `XMT.Source.CS.Files.Sounds.{SoundscapeFile, SoundscapeEntry, SoundscapeRule, SoundscapeWave}`, manifesto, `GarrysModSoundscapes` (empacotamento de soundscapes de mapa), `VPKArchive`, `WaveFile` **[C]** |
| `XMT.Desktop.dll` | **Editor** (`SoundscapeEditorTab`, tipo ofuscado `_EeE1Mv5Icc5VbDUSVBdyfugfe4E`, ~16 mil linhas descompiladas) incluindo o **mecanismo de preview** NAudio **[C]** |
| `XMT.Core.dll` | KeyValues (`XMT.Core.CS.Files.Scripts.KeyValue`), `PackageManager` (sistema de arquivos virtual de jogo), registro da ferramenta `SoundscapeEditor` **[C]** |
| `XMT.Dashboards.Model.dll` | `PackMapSoundscapes` (empacotar soundscapes de um mapa em addon) **[C]** |
| `XMT.Editors.Maps.CompilerEditor.Core.dll` | `FindSoundscapeSounds`, `-incsoundscape` (inclusão de sons no compilador de mapas) **[C]** |

## Arquitetura provável

```
XBLAH's Modding Tool.exe (apphost)
 └─ XMT.Desktop (Avalonia)  ── abas/ferramentas, incl. SoundscapeEditorTab
      ├─ XMT.Core            ── KeyValue, PackageManager (montagem de SearchPaths, VPK, arquivos soltos)
      └─ XMT.Plugin.Source   ── formatos Source: soundscapes, VPK, WAV, BSP, modelos…
           (plugins: GoldSrc, IdTech2, Lambda, Source2)
```

O editor de soundscapes é **uma aba do IDE**, não um módulo independente. Ele lê arquivos através do
`PackageManager` (arquivos soltos e VPKs do jogo/mod montado), e o preview decodifica o áudio em memória (`PackageFile.Data`)
e o toca com NAudio **[C]**.

## Ferramentas de análise utilizadas

| Ferramenta | Situação |
|---|---|
| REA MCP | Disponível. Usado para o inventário de metadados gerenciados de `XMT.Plugin.Source.dll` (1577 tipos; os membros excederam a capacidade e a análise seguiu por tipo) |
| Ghidra MCP | **Indisponível nesta sessão** (não há servidor Ghidra conectado). Não foi necessário: os binários relevantes são IL .NET, analisados com precisão pelo descompilador |
| ilspycmd 9.1 + driver próprio (`ICSharpCode.Decompiler`, async desligado) | Descompilação por tipo. A versão 8.2 falhava ao montar o sistema de tipos de assemblies .NET 10, e o modo projeto aborta num método async malformado |
| Código-fonte da engine (`nillerusr/source-engine`, clone esparso fora do projeto) | Referência de comportamento: `game/client/c_soundscape.cpp`, `game/shared/interval.cpp`, `game/server/soundscape.cpp`, `public/soundflags.h` |

**Regra *clean-room*:** o código descompilado fica apenas no diretório temporário da sessão e **não** entra no repositório.
Estes documentos descrevem comportamento; nenhum trecho de código proprietário foi copiado.

## Limitações

- Não houve análise dinâmica (execução monitorada) nem interação com a UI nesta etapa; o comportamento da UI foi inferido do código e das strings **[P]**.
- O decodificador WAV/MP3 (classe ofuscada `_eZdrFugjli0MvzLXFhS7V1U5PAH`) ainda não foi lido **[P]**.
- Partes do editor (desenho da timeline, validação completa, "Used in maps") foram identificadas por strings, sem leitura linha a linha **[P]**.
