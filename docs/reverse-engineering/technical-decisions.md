# Decisões técnicas (Fase 2)

## 1. Plataforma

| Critério | C++/Qt 6 | **C#/.NET + Avalonia** | C#/WPF | Rust/Tauri |
|---|---|---|---|---|
| Desempenho / memória | ★★★ | ★★ (AOT/trim ajuda) | ★★ | ★★★ (UI web pesa) |
| Inicialização | ★★★ | ★★ (ReadyToRun) | ★★ | ★★ |
| Produtividade | ★ | ★★★ | ★★★ | ★★ |
| Áudio de baixa latência | ★★★ (miniaudio) | ★★★ (NAudio/WASAPI; mixer próprio em `float`) | ★★★ | ★★ (cpal) |
| UI de ferramenta (docking, grid, editor de texto) | ★★★ | ★★★ (AvaloniaEdit, Dock) | ★★★ | ★★ |
| Portabilidade | ★★★ | ★★★ (Win/Linux/macOS) | ✗ (só Windows) | ★★★ |
| Distribuição | instalador + DLLs Qt | single-file / Velopack | idem | pequeno |
| Toolchain nesta máquina | ausente | **.NET 8 SDK presente** | presente | ausente |

**Escolha: C# + Avalonia 11**, com o núcleo em bibliotecas `net8.0` sem dependência de UI.
Justificativa: equilíbrio entre desempenho e produtividade, portabilidade real, ecossistema de áudio maduro e toolchain
disponível (o projeto se mantém compilável desde já). A mesma pilha do XBLAH prova que é adequada ao domínio, mas
**nenhum código dele é reutilizado**.

**Framework alvo:** `net8.0` porque é o único SDK instalado. O .NET 8 saiu de suporte em 10/11/2026. Migrar para
`net10.0` (LTS) é tarefa da Fase 8 assim que o SDK 10 for instalado; o código não usa nada específico do 8.

## 2. Módulos

```
SoundscapeTool.KeyValues      parser/serializer sem perdas (CST): comentários, ordem, duplicatas, condicionais, aspas
SoundscapeTool.Core           modelo de soundscape sobre o CST, regras da engine, validação/diagnósticos, undo/redo
SoundscapeTool.SourceFs       gameinfo.txt, mounts, VPK, descoberta Steam, índice de assets (cache em disco)
SoundscapeTool.Audio          decodificadores (WAV PCM/float/MS-ADPCM/IMA-ADPCM com cue/smpl, MP3 via NLayer),
                              mixer float, reamostragem por pitch, saída (WASAPI via NAudio no Windows)
SoundscapeTool.Preview        agendador fiel ao c_soundscape.cpp (determinístico com semente; relógio injetável)
SoundscapeTool.App            UI Avalonia (MVVM): painéis, propriedades, Asset Browser, timeline, editor de texto
tests/*                       xUnit: corpus de 92 arquivos, parser, recursos, agendador, mixer (offline)
```

Regras de dependência: `KeyValues ← Core ← Preview ← App`; `SourceFs` e `Audio` não conhecem a UI; `Preview`
recebe `IAudioSink` e `IClock` injetáveis, o que permite testar o agendador sem tocar som.

## 3. Modelo de dados

- **Fonte da verdade = árvore KeyValues concreta (CST)**, que guarda *trivia* (espaços, comentários, aspas) por token.
  O modelo de soundscape é uma **visão tipada** sobre o CST: editar uma propriedade altera só o nó correspondente,
  então o editor de texto e o visual ficam sincronizados sem perda e chaves desconhecidas permanecem onde estavam.
- Undo/redo: comandos aplicados ao CST.

## 4. Áudio

- **Um mixer** (32-bit float, 44,1 kHz estéreo) em vez de um dispositivo por som. Cada voz: decodificada para float,
  reamostrada linearmente por `pitch/100` (como a engine: pitch altera velocidade), com loop por cue/smpl e ganho.
- Ganho e pan **portados da engine** (`SND_GetGainFromMult`, 4 alto-falantes virtuais mixados em estéreo, modo de compatibilidade GoldSrc para soundlevel ≥ 256; ver `audio-playback.md` §4). Sem DSP de sala, oclusão ou Doppler: isso é dito na interface.
- Saída: NAudio `WasapiOut` (Windows) atrás de `IAudioOutput`; renderização offline para testes.

## 5. Licença

**GNU AGPL v3 ou posterior** (`AGPL-3.0-or-later`) para o projeto. Dependências (licenças compatíveis com a AGPL): Avalonia (MIT), AvaloniaEdit (MIT), NAudio (MIT), NLayer (MIT),
CommunityToolkit.Mvvm (MIT), xUnit (Apache-2.0). Nenhum recurso gráfico, texto ou código do XBLAH é incluído.
Os ícones são geometrias simples desenhadas para o projeto (`SoundscapeApp.axaml`). Créditos completos em `THIRD-PARTY-NOTICES.md`.

## 6. Interface (Fase 6) — como foi implementada

- **MVVM com CommunityToolkit.Mvvm.** As view models (`src/SoundscapeTool.App/ViewModels`) não referenciam controles.
  Tudo o que precisa da janela (seletores de arquivo, perguntas, área de transferência, rolar o editor de texto) passa
  por `IDialogs`, que a janela implementa e os testes substituem por um falso.
- **Uma fonte da verdade:** o CST KeyValues do documento. O painel de propriedades escreve via `EditHistory.Edit`
  (passos agrupados por campo). O editor de texto (AvaloniaEdit) aplica o texto após 500 ms sem digitar, via
  `EditHistory.ReplaceText`. Depois de undo/redo/texto, os wrappers são recriados e a seleção é restaurada pelo nome
  do soundscape e pelo índice da regra.
- **Localizar nós no texto:** `KvDocument.OffsetOf(node)` calcula a posição do nó na saída atual, porque as posições
  dos tokens só valem até a primeira edição.
- **Nada bloqueia a interface:** indexação, busca no Asset Browser e decodificação para o preview rodam em threads de
  trabalho. O áudio roda na thread do mixer, e a interface só lê `Snapshot()` a cada 50 ms.
- **Áudio separado da interface:** a interface fala com `PreviewEngine` por comandos enfileirados. Mute, solo, ganho,
  variante forçada e escala de pitch são controles só do preview e nunca alteram o arquivo.
- **Layout:** painéis redimensionáveis por `GridSplitter`, que podem ser ocultados (a trilha colapsa e o tamanho é
  lembrado) e restaurados ("Reset layout"). Os tamanhos ficam em `settings.json`.

## 7. Testes e distribuição (Fases 7–8)

- **Testes:** `tests/SoundscapeTool.Tests` (561, incluindo ida e volta de todo o corpus) e
  `tests/SoundscapeTool.App.Tests` (headless Avalonia: abre a janela real, edita, desfaz, sincroniza texto, salva,
  navega por diagnósticos, reconstrói o manifesto, percorre todas as regras do corpus no editor, usa o Garry's Mod
  instalado quando existe e, com `SSTOOL_AUDIO_TESTS=1`, toca no dispositivo real).
- **Build:** `build/publish.ps1` roda os testes, publica `win-x64` self-contained em arquivo único comprimido
  (~44 MB) e gera o zip portátil (`portable.txt` ⇒ configurações em `data/` ao lado do exe; verificado) e, se o
  Inno Setup 6 estiver instalado, o instalador por usuário (`build/installer.iss`; **não compilado nesta máquina**,
  porque o Inno Setup não está instalado).
- **Configurações:** `%AppData%\SoundscapeTool` e `%LocalAppData%\SoundscapeTool\cache`, ou a pasta indicada por
  `SOUNDSCAPETOOL_HOME`, ou `data/` no modo portátil.
- **Trimming/AOT:** não usados. As bindings por reflexão em templates e o carregamento de XAML tornariam o trimming
  arriscado. O ganho de tamanho não foi medido.
