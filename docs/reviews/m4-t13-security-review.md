# M4-T13 — Jobs anti-colusão/anti-farming e revisão dos rate limits REST

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-19 · **Base:** `main` em `4e3c5ac` · **Decisão:** D-081

## 1. Jobs de `04` A5

`backend/src/Limiar.Server/Security/Jobs/`: um `BackgroundService` dentro da api (`SecurityJobsService`), de hora em hora,
5 min depois do boot. Sem dependência nova (regra de ouro 11): nem broker, nem processo à parte. A api já é instância única
por banco (`InstanceLock`, SEC-M4L-03), então não há duas rodadas ao mesmo tempo.

| Sinal (A5) | Como o job lê | `kind` | Conta da flag |
|---|---|---|---|
| Chip dumping | Fold de A diante da aposta de B (B foi o último a aumentar a rodada), A e B contas, `H_estimado(A) ≥ 0,8`, ≥ 5 em 24 h | `chip_dump_suspect` | A (quem entregou), B no detalhe |
| Soft play | Par de contas que dividiu ≥ 20 mãos em 24 h sem nenhum Bet/Raise/All-in que aumentasse com o outro ainda na mão | `soft_play_suspect` | a de menor id; o par no detalhe |
| Multi-conta | > 3 contas em 7 dias: mesmo `device_hash` (contas criadas) ou mesma rede /24 (/64) (`signup_net_hash`) com `signup_grant` | `guest_farm` | nenhuma (flag de grupo); contas e hash com pepper no detalhe |
| SSV inválido | Contagem em memória do `4201`/`4202`, gravada pelo job (seção 2) | `ssv_invalid` | a do `user_id` do callback no `4202`; nenhuma no `4201` |
| AFK farming de pote | > 30% das mãos da conta em 7 dias terminadas por remoção AFK, com ≥ 10 mãos (P-155) | `afk_farm` | a conta; `role` = `removed` ou `beneficiary` |

- **`H_estimado`**: a fórmula `H` de `01` §9.2 calculada com o que o próprio jogador via no instante do fold (as 3 fechadas
  dele, as compradas e as abertas dos outros). É o "showdown hipotético": quão forte parecia, para ele, a mão que largou.
  Teste com o exemplo numérico em `AntiAbuseRulesTests.H_estimado_…` (10 = L contra abertura 1 → H = 1,0; 1+1−1 → 0,04).
- **Só contas**: bots ficam fora de todas as regras (fichas de bot são da banca). Conta que não é uuid (token de dev/tester)
  também.
- **Atribuição**: o `hand_history.summary` passa a ter `seats: [{seat, userId, bot}]`, tirado do `TableRegistry` no
  `HandStarted` (`HandHistorySink`). O `playerId` dos eventos é opaco e muda a cada mesa; sem isso não há como ligar a mão à
  conta. Mãos gravadas antes deste PR não têm `seats` e são puladas (saem da janela em 7 dias). O resumo continua só no banco
  (04 A1).
- **Deduplicação**: cada flag tem `details.subject` (par, conta+papel, grupo); o mesmo `kind` + `subject` não repete dentro da
  janela da regra (24 h ou 7 dias). Uma rodada por hora não gera 24 flags do mesmo par.
- **Nenhum ban automático**: o job só faz `INSERT` em `security_flags`. O `grants.sql` dá à api `SELECT, INSERT` nela e nada
  de `UPDATE`/`DELETE`; `users.status` segue sem grant de `UPDATE`. `SecurityJobsPgTests` confere que todas as contas seguem
  `active` depois de cada regra disparar.
- **Memória (03 §7)**: as mãos são lidas em streaming (`SequentialAccess`) e reduzidas a `HandFacts` (contas, folds com força,
  pares que se enfrentaram, AFK); o JSON não fica na memória. Medir em staging (P-157).

## 2. P-112: sinal "SSV inválido" (D-081)

Decisão: **nem log, nem gravação no pedido**. O endpoint do SSV conta a recusa num `SsvSignalCollector` em memória e o job
grava as contagens a cada hora.

- `4201` (malformado, `key_id` desconhecido, assinatura inválida): a regra de A4 (assinatura antes de qualquer acesso ao
  banco) continua literal: o pedido não abre conexão. Vira uma flag por janela, sem conta, com a contagem por motivo.
- `4202` (assinatura válida sem crédito): poderia gravar no pedido, mas um callback assinado capturado pode ser repetido à
  vontade e o SSV não tem rate limit (A4); uma linha por repetição seria um jeito de encher o banco. Vira uma flag por
  (usuário do callback, motivo) por janela, com a contagem.
- Memória limitada: ≤ 256 pares (usuário, motivo) por janela; o resto vira uma flag `overflow` só com a contagem.
- `KeysUnavailable` (503, a busca das chaves do Google falhou) é falha nossa e não conta.
- Se a gravação falhar, a janela volta para o coletor e vai na rodada seguinte.
- Ler os logs foi descartado: o job rodaria dentro da api sem acesso ao coletor de logs, e o formato do log viraria contrato.

A redação de A5 ("toda assinatura inválida ou nonce desconhecido") pede uma flag por evento; a agregação por hora é um desvio
pequeno, registrado na P-155 para entrar no `04` depois da M4-T20 (a T20 é a única task do lote que edita o `04`).

## 3. Revisão dos rate limits REST (`04` A4)

Conferido contra o código em `4e3c5ac`. `UseRateLimiter` roda depois de `UseAuthentication`/`UseAuthorization` (`Program.cs`),
então pedido sem JWT leva `401` e não consome balde. Toda recusa é `429` com o corpo `RATE_LIMITED` (`OnRejected` em
`AuthEndpoints`, registrado sempre).

| Rota | A4 | Código | OK |
|---|---|---|---|
| `/api/auth/*` | 10/min/IP | política `auth`, chave = IP (IPv6 /64) do `GuestAuthService.IpKeys`; o IP real vem do `X-Forwarded-For` só do proxy conhecido (`ForwardedHeaders__KnownProxies__0`) | sim |
| `/api/rewards/*`, `/api/shop/*`, `/api/cosmetics/equip` | 30/min por `sub`, balde único | política `user-api` (`ShopEndpoints.AddUserRateLimit`, sempre registrada) | sim |
| `/api/ads/session` | 30/min por `sub`, balde próprio | política `ads-user` | sim |
| `/api/ads/admob/ssv` | sem limite; assinatura antes do banco | `AllowAnonymous`, sem política; recarga de chave desconhecida ≤ 1×/min (`AdMobKeyCache.MinRefreshInterval`); a recusa agora só conta em memória limitada (seção 2) | sim |
| `/api/rooms`, `/api/me`, `/api/wallet` | sem limite (só leitura) | sem política | sim |
| `/admin/*`, `/health`, `/dev/token` | fora de A4 | `/admin` só rede interna; `/dev/token` só em Development com a flag (404 fora) | sim |

Sem finding novo. O limite do hub (comandos por conexão) não é REST e continua na P-03.

## 4. Pendências

- **P-155** — redação de A5 a formalizar no `04` depois da M4-T20: sujeito e amostra mínima do AFK farming, `device_hash` como
  "contas criadas", SSV agregado por hora, folds automáticos contando no chip dumping (marcados em `autoFolds`).
- **P-156** — a fila de revisão manual não tem ferramenta: `security_flags` sem estado de revisão (`reviewed_at`, desfecho) e
  sem rota; hoje a revisão é por `psql` como `limiar_owner`. Proposta: roteiro no runbook do release (M4-T16).
- **P-157** — medir em staging o custo de uma rodada (memória e tempo da leitura de 7 dias de `hand_history`).
