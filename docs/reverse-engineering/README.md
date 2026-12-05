# Engenharia reversa — índice

| Documento | Conteúdo |
|---|---|
| [application-overview.md](application-overview.md) | Identificação, tecnologias, assemblies, arquitetura, ferramentas usadas |
| [binary-analysis.md](binary-analysis.md) | Formato, ofuscação, bibliotecas de áudio, strings, comunicação com jogos |
| [soundscape-editor.md](soundscape-editor.md) | Modelo, parsing, serialização, manifesto, regras oficiais, intervalos, corpus |
| [audio-playback.md](audio-playback.md) | Preview do XBLAH × engine e os modos do novo editor |
| [file-discovery.md](file-discovery.md) | Mounts, VPK/GMA, gameinfo, resolução de waves |
| [interface-analysis.md](interface-analysis.md) | Painéis, controles, fluxos e validações do XBLAH |
| [behavior-matrix.md](behavior-matrix.md) | 28 casos: engine × XBLAH × novo editor |
| [technical-decisions.md](technical-decisions.md) | Plataforma, módulos, modelo de dados, áudio, licença |

Legenda de confiança: **[C]** comprovado · **[H]** hipótese · **[P]** parcial.

## Limitações gerais da investigação

- Sem análise dinâmica nem sessão interativa no XBLAH até aqui: o layout exato da UI e a reprodução real ainda não foram observados.
- O Ghidra MCP não estava conectado; não fez falta, porque os binários relevantes são .NET.
- O código descompilado **não** é versionado (regra clean-room): pode ser regenerado com ilspycmd 9.1.
