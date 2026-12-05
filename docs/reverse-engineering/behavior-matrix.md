# Matriz de comportamento

Colunas: **Engine** (`c_soundscape.cpp`, fonte da verdade para compatibilidade) · **XBLAH** (paridade de recursos) ·
**Novo** (decisão) · **Conf.** (confiança na linha XBLAH).

| # | Situação | Engine | XBLAH | Novo | Conf. |
|---|---|---|---|---|---|
| 1 | Chaves repetidas (`wave` em `rndwave`) | todas mantidas | mantidas | mantidas, em ordem | C |
| 2 | Vários `wave` em `playlooping` | vale o último | lê o 1º, descarta o resto ao salvar | preserva todos; preview usa o último; aviso | C |
| 3 | `wave` direto em `playrandom` | ignorado | descartado | preservado; aviso "ignorado pela engine" | C |
| 4 | Chave desconhecida em regra | DevMsg, ignorada | preservada (ExtraKeys), movida para o fim | preservada **na posição original** | C |
| 5 | Comentários `//` | ignorados | perdidos | preservados | C |
| 6 | Condicionais `[$X]` | avaliadas | preservadas | preservadas | C |
| 7 | Chave sem aspas | aceita | aceita | aceita; regrava com a mesma convenção | C |
| 8 | `"8 20"` como intervalo | 8 fixo | 8 fixo (ParseNumber de "8 20" falha → padrão) **[H]** | 8 fixo + aviso | P |
| 9 | Intervalo invertido `20,8` | sorteia em [8,20] | troca para 8,20 ao salvar | preserva texto; sorteio igual à engine | C |
| 10 | `a,b,c` | usa a,b | usa a,c | engine + aviso | C |
| 11 | `playlooping` sem `volume` | silêncio | 1.0 | silêncio + aviso | C |
| 12 | Loop WAV sem cue/smpl | toca uma vez | repete do início (só avisa) | engine + aviso | C |
| 13 | Loop WAV com cue | repete de loopStart ao fim | repete do início | engine | C |
| 14 | MP3 em `playlooping` | toca uma vez | repete | engine + aviso | C |
| 15 | 1º disparo random | 0.5×time | 1×time (mín. 0.25 s) | engine | C |
| 16 | Base de agendamento random | início do disparo | fim do disparo | engine | C |
| 17 | Volume de `playsoundscape` | sorteado no intervalo | média do intervalo | engine | C |
| 18 | Recursão de `playsoundscape` | máx. 8, depois aborta | ilimitada com visitados | engine + diagnóstico de ciclo | C |
| 19 | DSP em sub-soundscape | ignorado | n/a no áudio | ignorado; exibido | C |
| 20 | `soundlevel` em playsoundscape | não suportado | ExtraKeys | preservado + aviso | C |
| 21 | Posição não ligada no env_soundscape | som suprimido | filtro "Listen at" | presets de ouvinte: Console, Todas as posições, Só uma posição, Sem posições, Mix plano; posição não ligada é suprimida como na engine | C |
| 22 | `position random` | círculo r=36 em volta do ouvinte | só toca com Listen at=Random | engine: novo ponto a 36 unidades por disparo (ângulo −180..180), com ganho/pan do spatializer portado; overrides numéricos não o cancelam | C |
| 23 | Pitch | sem limite no script | 10..300 | texto preservado; pitch 0 nunca toca; >255 recusado para sons posicionados (EmitSound) e aceito para ambientes; aviso SS019 | C |
| 24 | Troca de soundscape | crossfade 3 s, reaproveita loops iguais | para e reinicia | engine: fade 3 s com reaproveitamento de loops (opção "Follow" troca ao selecionar) | C |
| 25 | `dsp_spatial` | não existe nesta árvore | suportado | preservado; rotulado "não lido pela engine SDK 2013" | C |
| 26 | `dsp_player`, `soundmixer`, `suppress_on_restore`, `ambientpositionoverride` | suportados | só como ExtraKeys | campos de 1ª classe | C |
| 27 | Nome duplicado no arquivo | `FindSoundscapeByName` acha o 1º | aviso "engine keeps one" | aviso (o 1º vence) | C |
| 28 | Manifesto ausente | Error fatal | recriado | "Rebuild soundscape manifest": acrescenta scripts que faltam, preserva ordem/comentários, nunca remove (lista os ausentes). Diagnóstico de manifesto ausente: **não implementado** | C |

## Estado da implementação (2026-12-05)

Testado por: `tests/SoundscapeTool.Tests` (561 testes, incluindo o corpus completo) e `tests/SoundscapeTool.App.Tests`
(15 testes de interface headless; um deles toca no dispositivo real com `SSTOOL_AUDIO_TESTS=1`).

| Recurso do XBLAH | Estado no novo editor |
|---|---|
| Lista/busca/novo/duplicar/excluir soundscape | Implementado |
| Regras loop/random/nested, duplicar, remover, reordenar | Implementado (mais undo/redo global) |
| Presets DSP nomeados (0–28) | Implementado; nomes conferidos com o comentário de `soundscapes_manifest.txt` do corpus |
| Listen at / timeline / mute / solo | Implementado (presets de ouvinte, timeline de 30 s + próximos 10 s) |
| Validação navegável | Implementado (SS000–SS027 + referências de arquivos) |
| Browse sounds | Asset Browser com índice multi-jogo, VPK/GMA, arrastar e soltar |
| Rebuild manifest | Implementado (somente acréscimo) |
| "Used in N maps" (env_soundscape nos BSP) | **Não implementado**: exige ler o lump de entidades dos `.bsp`/`.vpk` de mapas |
| "Open nested" (navegar ao aninhado) | Implementado (botão no painel da regra; segue a ordem de carga da engine) |
| Avisos específicos de jogo (ex.: Black Mesa) | **Não implementado**: sem evidência suficiente das diferenças de cada jogo |
