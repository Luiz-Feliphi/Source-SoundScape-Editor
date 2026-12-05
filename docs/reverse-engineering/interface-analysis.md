# Análise da interface do editor do XBLAH

Fonte: código e strings da aba `SoundscapeEditorTab` (tipo `_EeE1Mv5Icc5VbDUSVBdyfugfe4E`) e nomes de ícones
(`XMT.Desktop.IdeAssets.SoundscapeEditorTab.*`). **Não houve sessão interativa** nesta etapa: tudo aqui é **[C]** quanto à
existência do elemento e **[P]** quanto ao layout exato.

## Organização

| Área | Elementos (nome do recurso → função) |
|---|---|
| Lista de soundscapes (esquerda) | `listHeader`, `searchBox` ("Find a soundscape"), `newSoundscapeButton` ("Add an empty soundscape to this file"), `duplicateSoundscapeButton`, `deleteSoundscapeButton` (confirma se outros nesteiam: "Those rules will nest nothing. Delete it anyway?"), `validateButton`, contagem "N soundscapes" |
| Cabeçalho do soundscape | nome, DSP (combo com 29 presets: "1 · Generic" … "28 · Weirdo 3"), "DSP volume", `usedInButton` ("Used in N maps" / "No map's env_soundscape plays this soundscape") |
| Regras (centro) | `addLoopingButton` ("plays one wave for as long as the soundscape plays"), `addRandomButton` ("fires one of its waves at random intervals"), `addNestedButton` ("plays another soundscape inside this one"), `copyRuleButton` (duplicar), `removeRuleButton`, `openNestedButton` (navega ao aninhado). Estado vazio: "No rules yet…" |
| Propriedades da regra | Volume, Pitch ("100% plays the wave as recorded."), Time ("Seconds between shots. A range picks a new wait after every shot."), Position (Everywhere/0–7/Random, "Where a rule with a random position lands"), "Sound level" (combo até 140 dB), "Use attenuation", lista "RANDOM WAVES", `browseSoundsButton` ("Browse sounds…", "Pick a wave"); "Multiplied by the volume of any soundscape that nests this one." |
| Preview | Play/Stop, `listenAtPicker` (Everywhere/Position 0–7/Random), timeline "what the next 30 seconds sound like", medidor de pico, mute/solo por regra, "previewing another soundscape", "press Preview to audition" |
| Validação | Lista de problemas (Error/Warning) com navegação até soundscape/regra: wave ausente, fora de `sound/`, loop sem marcadores, aninhado inexistente, ciclos ("nests itself"), nome duplicado, regra sem nome, random sem soundlevel/attenuation/position em jogos que o pulam, avisos específicos de jogo ("not read by Black Mesa's client") |
| Arquivo | Filtro `Valve Soundscape Files (*.txt)`, "Edit in Soundscape Editor", manifesto ("The manifest lists every soundscapes_*.txt so the engine loads them. Rebuild it…") |

## Fluxos

- **Criar:** New soundscape → nome `new_soundscape` → adicionar regras → Browse sounds → salvar (KeyValues regravado + manifesto).
- **Editar:** seleção à esquerda → regra → propriedades; edição ao vivo atualiza o preview (volumes reaplicados).
- **Salvar:** serialização canônica (ver `soundscape-editor.md`); comentários do arquivo se perdem.

## O que aproveitar / melhorar

- Aproveitar: listen-at como filtro, timeline de 30 s, validação navegável, "Used in maps", presets DSP nomeados, solo/mute.
- Melhorar: editor de texto sincronizado sem perda (comentários, ordem, formatação), Asset Browser com índice multi-jogo,
  preview fiel à engine com modo explícito, painéis redimensionáveis e restauráveis, undo/redo global.
