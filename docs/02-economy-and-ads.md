# 02 — Economia e Anúncios Premiados

> Dono: **Game Designer & Economista**. Valores em runtime vêm de `backend/src/Limiar.Server/config/economy.json`. Este documento define os valores iniciais e as regras. Fichas **não têm valor monetário**, não são compráveis nem transferíveis entre usuários na v1.0.

---

## 1. Princípios

1. **Fontes (faucets)** de fichas — e somente estas: bônus de cadastro, bônus de login diário e Rewarded Ads (máx. 3/dia).
2. **Ralo (sink)**: loja de cosméticos. Rake = **0%** na v1.0 (parâmetro `rakePercent` existe, desligado; é a alavanca de ajuste caso haja inflação).
3. Fichas entre jogadores apenas mudam de mão (soma zero). Os bots jogam com a banca da casa (§6).
4. "Dia" = dia civil em **UTC** (`00:00:00Z` a `23:59:59Z`). O cliente nunca informa data/hora.

---

## 2. Salas (faixas de fichas)

| Sala | `tier` | Ante | Buy-in mín. | Buy-in máx. | Saldo exigido para entrar | Assentos |
|---|---|---|---|---|---|---|
| Novato | `rookie` | 10 | 200 (20 antes) | 1.000 (100 antes) | ≥ 200 | 4–6 |
| Intermediária | `mid` | 50 | 1.000 | 5.000 | ≥ 1.000 | 4–6 |
| Alta | `high` | 250 | 5.000 | 25.000 | ≥ 5.000 | 4–6 |

Regras:
- O buy-in sai da carteira (`table_buyin`) e fica em custódia (`table_escrow`). Ao sair, o stack volta (`table_cashout`).
- Um usuário ocupa **no máximo 1 assento** em todo o sistema por vez.
- O lobby sugere a maior sala em que `saldo ≥ 5 × buy-in mínimo`. O jogador pode escolher qualquer sala em que cumpra o saldo exigido.
- Bet mínima = 1 ante. Não há teto de aposta além do stack (no-limit, ver `01` §5.2).

---

## 3. Fontes de fichas

### 3.1 Bônus de cadastro
| Item | Valor |
|---|---|
| Fichas iniciais da conta guest | **2.000** (1 vez por `device_hash`, ver §7) |

### 3.2 Login diário (sequência de 7 dias)

| Dia da sequência | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|
| Fichas | 200 | 250 | 300 | 400 | 500 | 650 | 1.000 |

- Resgate manual (`POST /api/rewards/daily-login/claim`), 1 vez por dia UTC.
- A sequência continua se o último resgate foi no dia UTC anterior. Se pular um dia, volta para o dia 1. Depois do dia 7, recomeça no dia 1.
- Total de uma semana completa: **3.300**.

### 3.3 Rewarded Ads (Google AdMob)

| Item | Valor |
|---|---|
| Vídeos por dia UTC | **3** |
| Recompensa por vídeo | **300** fichas (definida pelo servidor; o `reward_amount` do AdMob é ignorado) |
| Onde | Somente no Lobby/tela de Recompensas. **Proibido durante uma mesa** (o usuário não pode estar sentado) |
| Intervalo mínimo entre vídeos | 30 s |
| Formatos | Apenas Rewarded. Sem banner, sem intersticial, sem rewarded interstitial |

Teto diário de fichas: 1.000 (login, dia 7) + 900 (ads) = **1.900**. Média semanal com engajamento máximo: 3.300 + 6.300 = **9.600**.

### 3.4 Fluxo de verificação do anúncio (SSV obrigatório)

```
App (Lobby)                  Backend                         AdMob
   │ POST /api/ads/session ─────►│ valida: não sentado, slot<3,     │
   │                             │ intervalo≥30s → cria nonce (TTL 30min)
   │◄──── { nonce, slot } ───────│                                  │
   │ load RewardedAd com SSV(userId=<uuid interno>, customData=nonce) │
   │ show() ────────────────────────────────────────────────────────►│
   │                             │◄── GET /api/ads/admob/ssv?...&signature=…
   │                             │ 1. verifica assinatura ECDSA (chaves públicas do Google, cache 24h)
   │                             │ 2. transaction_id inédito (UNIQUE)
   │                             │ 3. nonce existe, não usado, não expirado, do mesmo user_id
   │                             │ 4. dia UTC ainda tem slot livre (UNIQUE no log)
   │                             │ 5. credita 300 no ledger (idempotency_key = transaction_id)
   │                             │──► 200 OK
   │ GET /api/rewards/status (poll 1s, até 10s) ►│ → saldo atualizado
```

- O callback `onUserEarnedReward` do SDK **não credita nada**: só dispara o polling.
- Falha de SSV não credita e não consome slot. O nonce expira sozinho.

---

## 4. Loja de cosméticos (ralo)

Tipos: `table_theme` (feltro e cor da mesa, visível só para quem equipou), `card_back` (verso das **suas** cartas fechadas, visível para toda a mesa), `avatar` (visível para toda a mesa).

| Raridade | Preço base |
|---|---|
| Grátis (padrão) | 0 |
| Comum | 2.500 |
| Rara | 6.000 |
| Épica | 15.000 |
| Lendária | 35.000 |

### Catálogo inicial (v1.0 — 18 itens)

| SKU | Tipo | Nome | Raridade | Preço |
|---|---|---|---|---|
| `theme_graphite` | table_theme | Grafite | Grátis | 0 |
| `theme_night_neon` | table_theme | Néon Noturno | Rara | 6.000 |
| `theme_copper` | table_theme | Cobre & Carvão | Épica | 15.000 |
| `theme_aurora` | table_theme | Aurora Austral | Lendária | 35.000 |
| `back_plain` | card_back | Liso | Grátis | 0 |
| `back_diamonds` | card_back | Losangos | Comum | 2.500 |
| `back_waves` | card_back | Ondas | Comum | 2.500 |
| `back_constellation` | card_back | Constelação | Rara | 6.000 |
| `back_stained_glass` | card_back | Vitral | Épica | 15.000 |
| `back_matte_gold` | card_back | Ouro Fosco | Lendária | 35.000 |
| `avatar_fox` | avatar | Raposa | Grátis | 0 |
| `avatar_owl` | avatar | Coruja | Grátis | 0 |
| `avatar_cat` | avatar | Gato de Óculos | Comum | 2.500 |
| `avatar_robot` | avatar | Autômato | Comum | 2.500 |
| `avatar_wolf` | avatar | Lobo | Rara | 6.000 |
| `avatar_dragon` | avatar | Dragão de Papel | Épica | 15.000 |
| `avatar_astronaut` | avatar | Astronauta | Épica | 15.000 |
| `avatar_phoenix` | avatar | Fênix | Lendária | 35.000 |

Regras:
- A compra é atômica numa transação: débito no ledger (`shop_purchase`) + insert em `user_cosmetics`. Item já possuído → `409 ALREADY_OWNED`, sem débito.
- Só é possível comprar com fichas da **carteira** (nunca do stack em mesa).
- Itens não são revendáveis nem reembolsáveis.
- Toda arte é original. Nenhum asset de terceiros sem licença registrada em `mobile/assets/LICENSES.md`.

---

## 5. Métricas de saúde econômica (painel do Economista)

| Métrica | Alvo inicial | Ação se fora do alvo |
|---|---|---|
| Faucet médio por DAU/dia | 800–1.400 | Ajustar login/ads |
| Sink (loja) / Faucet, janela de 7 dias | ≥ 35% | Novos itens ou `rakePercent` 1–3% |
| % de DAU com saldo + escrow < 200 | ≤ 15% | Revisar o bônus do dia 1 |
| Resultado líquido da casa (bots) por sala, 7 dias | entre −5% e +5% do volume que os bots apostaram | Ajustar `bots.json` |
| Mediana de saldo, coorte D7 | Acompanhar | Detectar inflação |

**Como medir (D-086).** As cinco métricas e a auditoria de conservação são consultas SQL em `docs/qa/economy-queries.sql` (M1..M5, A1..A3), rodadas sobre o banco de staging. Definições que valem para o painel:
- **DAU** = contas com ao menos um lançamento em `chip_ledger` no dia UTC. Quem abre o app sem resgatar nem sentar não conta (o painel superestima a métrica de faucet por DAU até existir tabela de sessões).
- **Faucet** = `signup_grant` + `daily_login` + `ad_reward`. **Sink** = `shop_purchase` (a compra é um **ralo**: sem ela a conservação em banco falha). `admin_adjust` não é faucet de §1: fica fora das métricas e entra só na auditoria.
- **Patrimônio** (métrica 3) = `wallets.balance` + `table_escrow.stack` no momento da consulta; rodar no fechamento do dia UTC.
- **Resultado da casa** (métrica 4) = Σ `house_ledger.delta` na janela + stack dos bots ainda em mesa; **volume** = antes + apostas dos assentos de bot em `hand_history.summary`.
- **Conservação em banco**: `Σ carteiras + Σ escrow + Σ bancas = Σ(signup_grant, daily_login, ad_reward, admin_adjust) − Σ shop_purchase`. Diferença ≠ 0 é bug crítico (`AGENTS.md` regra 6).

---

## 6. Banca da casa (bots)

- Os bots fazem buy-in a partir da conta de sistema `house` (tabela `house_accounts`, uma linha por sala). Essa conta pode ficar negativa e **não** é carteira de usuário.
- Buy-in do bot: valor uniforme entre o mínimo e o máximo da sala, arredondado ao ante.
- Bot com stack < 30% do buy-in inicial ao fim da mão: faz recompra até o buy-in inicial (lançado como `bot_rebuy` contra a `house`).
- Quando o bot sai da mesa, o stack dele volta para a `house` (`bot_cashout`).
- A invariante de conservação inclui a `house` (ver `04`).

---

## 7. Anti-abuso

| Vetor | Regra | Onde é aplicada |
|---|---|---|
| Resgatar login 2× no mesmo dia | `UNIQUE (user_id, reward_date, kind, slot)` em `daily_rewards_log` | Banco |
| 4º anúncio no dia | `slot ∈ {1,2,3}` + UNIQUE acima | Banco + API |
| Replay do callback SSV | `UNIQUE (ad_transaction_id)` + `idempotency_key` no ledger | Banco |
| SSV forjado | Assinatura ECDSA verificada com as chaves públicas do Google | API |
| Anúncio assistido durante a partida | `POST /api/ads/session` recusa se `table_escrow` existe (`409 SEATED`) | API |
| Fraude de fuso horário | Data calculada pelo servidor: `(now() AT TIME ZONE 'UTC')::date` | Banco/API |
| Farm de contas guest (bônus de cadastro) | Bônus 1× por `device_hash` (SHA-256 de ID do dispositivo + sal do servidor); máx. 3 contas guest por IP/24h | API |
| Repasse de fichas entre contas (chip dumping) | Não há transferência direta. O Matchmaker não senta na mesma mesa duas contas com mesmo `device_hash` ou mesmo IP /24. Heurística de colusão em `04` | Matchmaker + jobs |
| Corrida na compra | Transação `SERIALIZABLE` ou `UPDATE wallets SET balance = balance − $p WHERE user_id=$u AND balance ≥ $p` (checa linhas afetadas) | Banco |
| Saldo negativo | `CHECK (balance >= 0)` | Banco |

**Reset diário**: não há job. Os limites dependem de `reward_date = data UTC atual`, então "resetar" é simplesmente começar uma data nova. `GET /api/rewards/status` devolve `nextResetUtc` (próxima meia-noite UTC) para o contador do app.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000 | Versão inicial | Game Designer & Economista |
| 2026-12-19 | D-086 | M4-T12: nomes das salas alinhados ao app e à ficha da loja (Novato / Intermediária / Alta; P-67); §5 ganha as definições e o ponteiro para `docs/qa/economy-queries.sql`, com o shop como ralo na conservação (P-103). Nenhum número mudou; `economy.json` confirmado como final de v1.0 | Game Designer & Economista |
