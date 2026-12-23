# Revisão de segurança: lote D-175 (P-119, P-152/P-156, P-90, P-09/P-26)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-170
**SHAs revisados:** #208 em `2a6e09c` e em `ca0f050`. Os outros três ainda não chegaram.

## #208: limpeza (P-09 e P-26)

**Veredito: aprovado** em `ca0f050`. Nenhuma correção exigida. A revisão foi feita em `2a6e09c`; a diferença até `ca0f050` é só o comentário do `BotSeed.cs`, conferida.

| Item | Conclusão | Como foi conferido |
|---|---|---|
| SEC-P09-01 | **Fechado no merge.** `BotSeed.Compute` exige o segredo e recusa menos de 32 bytes | teste do PR; mutação |
| SEC-P09-02 | **Fechado no merge dos dois PRs.** O `01` §9.1 (aqui) e o `04` A3 (PR da revisão) dizem o que o código faz | leitura dos dois textos e do código |
| SEC-P09-03 | **Fechado no merge.** Em Warning sai só `betting`, `reveal` ou `hit`; a intenção fica em Debug, desligado por padrão | teste do PR; mutação. A chamada dentro do `OnBotAct` só foi conferida por leitura: o fallback não é alcançável numa mesa real |
| SEC-T16-06 | **Fechado no merge.** Chave posicional, com `--help` ou como valor de opção pede a rotação e não é ecoada | teste do PR; ferramenta real; mutação |
| SEC-T16-07 | **Fechado no merge.** Espaço, aspas ou BOM nas pontas dão aviso, sem eco | teste do PR; ferramenta real, com os bytes do BOM no pipe; mutação |
| Segredo de teste com 32 zeros | aceito: o HMAC completa a chave com zeros, então as sementes esperadas não mudam. O servidor sorteia o dele no CSPRNG | valor fixo do teste; leitura |
| Bots iguais | relatório do simulador idêntico byte a byte ao da `main` (3.000 mãos, seed 42) | execução nas duas versões |

**SEC-R208-01, Info, aceito:** a chave colada com `--` na frente e com `=` no fim (`--<chave>=`) é recusada sem eco, mas sem o aviso de rotação, porque a ferramenta mede só o que vem depois do `=`. A chave que o `infra/README.md` manda gerar (`openssl rand -base64 48`) nunca termina em `=`.
