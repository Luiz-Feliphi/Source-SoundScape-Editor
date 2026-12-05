# Descoberta de arquivos e resolução de caminhos

Legenda: **[C]** comprovado · **[H]** hipótese · **[P]** parcial.

## XBLAH

- Um **`PackageManager`** global mantém uma lista ordenada de **arquivos-contêiner** (`Archives`): `LooseArchive` (pasta),
  `VPKArchive` (`*_dir.vpk`) e `GMAArchive` (addon `.gma` do Garry's Mod). Cada contêiner indexa seus arquivos num
  dicionário por caminho relativo normalizado; `GetFile(rel)` devolve a primeira ocorrência na ordem de montagem **[C]**.
- Os contêineres vêm do `gameinfo.txt` do mod ativo: entradas de `SearchPaths` cuja chave contém `game` ou `mod`.
  São substituídos os tokens `|gameinfo_path|` (pasta do gameinfo) e `|all_source_engine_paths|` (raiz do jogo base);
  sufixos `*` (ex.: `custom/*`) expandem para cada subpasta; `x.vpk` é resolvido como `x_dir.vpk`; numa pasta,
  `*_dir.vpk` tem precedência sobre partes numeradas **[C]**.
- O app ID do mod vem de `FileSystem/SteamAppId` **[C]**. Contêineres do jogo base são **somente leitura** (o manifesto
  distingue arquivos do jogo e do mod por isso) **[C]**.
- Uma wave do soundscape resolve como `"sound/" + valor sem caracteres especiais`, normalizado **[C]**.
- O XBLAH tem ainda um "Browse sounds…" que escolhe um `PackageFile` e grava `Value` = caminho sem o prefixo `sound/` **[C]**.

## Engine (regras a reproduzir) **[C]**

- Waves são lidas de `sound/<valor>` no caminho `GAME` após `PSkipSoundChars` (`TouchSoundFile`).
- O manifesto é lido do caminho `GAME`. Cada `file` é carregado com `LoadKeyValues(TYPE_SOUNDSCAPE)`.
- A ordem de busca do `GAME` segue a ordem de `SearchPaths` no `gameinfo.txt`; o primeiro que contém o arquivo vence.

## Estrutura variável entre jogos

| Jogo | Conteúdo de som |
|---|---|
| HL2 / EP1 / EP2 (SDK 2013, atuais) | `hl2/hl2_sound_misc_dir.vpk`, `hl2/hl2_sound_vo_english_dir.vpk`, pasta `hl2/sound` |
| Garry's Mod | `garrysmod/sound`, `sourceengine/*.vpk` (conteúdo HL2), addons `.gma` e pastas em `addons/*`, conteúdo montado de outros jogos |
| TF2 / CS:S / DoD:S | `tf/tf2_sound_*_dir.vpk`, `cstrike/cstrike_pak_dir.vpk`… |
| Portal 2 | `portal2/pak01_dir.vpk`, `portal2_dlc*/pak01_dir.vpk` |

(A tabela é orientativa **[H]**; o indexador do novo editor **não** deve assumir nomes fixos: deve ler `gameinfo.txt`.)

## Requisitos derivados para o novo editor

1. Parser do `gameinfo.txt` (KeyValues) → lista ordenada de *mounts* (tokens, `*`, `_dir.vpk`).
2. Leitor de VPK v1/v2 (diretório + arquivos `_NNN.vpk` + dados embutidos no `_dir`).
3. Índice persistente por instalação (nome, caminho relativo/absoluto, extensão, tamanho, contêiner, mtime),
   com atualização incremental por mtime/tamanho do contêiner.
4. Resolução de referência com estados: encontrado · ausente · encontrado só em outra instalação · sombreado/duplicado
   (mais de um contêiner) · formato não suportado · caminho inválido.
5. Busca em instalações Steam: `libraryfolders.vdf` + `steamapps/common/*/*/gameinfo.txt`.
