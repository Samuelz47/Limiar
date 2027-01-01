# 02 — Economia e Anúncios Premiados

> Dono: **Game Designer & Economista**. Valores em runtime vêm de `backend/src/Limiar.Server/config/economy.json`. Este documento define os valores iniciais e as regras. Fichas podem ser **compradas com dinheiro real** só pela cobrança da App Store e do Google Play (D-184, §8). Elas **não têm valor monetário de volta**: não há saque, troca por prêmio, presente nem transferência direta entre usuários.

---

## 1. Princípios

1. **Fontes** de fichas — e somente estas: três grátis (*faucets*: bônus de cadastro, bônus de login diário e Rewarded Ads, máx. 3/dia) e uma paga (compra na loja do aparelho, §8). Tudo o que a compra dá também se alcança jogando de graça: nenhuma sala, item ou regra é exclusiva de quem paga.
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
| Fichas iniciais da conta guest | **2.000** (1 vez por `device_hash` e por perfil da loja, ver §7 e §7.1) |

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

### 3.5 Vídeo visto e ainda não confirmado (P-197, D-225)

**Aceito na v1.0.** O app consulta o servidor por até 10 s; sem confirmação, mostra "as fichas entram quando o servidor confirmar" e libera o botão. Um novo toque enquanto o primeiro callback não chegou pode devolver a **mesma sessão** (mesmo nonce, se criada há menos de 15 min; o intervalo de 30 s conta do último **crédito**). Aí o jogador vê dois vídeos e recebe um crédito. O outro callback é recusado (`NonceUsed`).

- **Exemplo:** vídeo 1 às 12:00:00, callback atrasado. Às 12:00:20 o jogador toca de novo e vê o vídeo 2. Entram **300** fichas, não 600, e conta **1** dos 3 vídeos do dia: ainda dá para ganhar mais 600 (2 vídeos).
- Motivo: perde-se cerca de meio minuto num caso raro, nunca ficha nem vaga do dia. Recusar a reabertura prenderia quem fechou o anúncio ou ficou sem anúncio disponível, e um nonce novo faria o mesmo atraso gastar duas vagas do limite.
- O callback recusado entra na contagem `ssv_invalid` (`04` A5), que **nunca** suspende ninguém.
- **Testes:** `Thirty_seconds_between_videos_and_the_open_session_is_reused` e o caso de `NonceUsed` em `AdsStoreTests`.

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

### Catálogo (v1.0 — 20 itens)

| SKU | Tipo | Nome | Raridade | Preço |
|---|---|---|---|---|
| `theme_graphite` | table_theme | Grafite | Grátis | 0 |
| `theme_jade` | table_theme | Jade | Comum | 2.500 |
| `theme_spring` | table_theme | Nascente | Rara | 6.000 |
| `theme_night_neon` | table_theme | Néon Noturno | Rara | 6.000 |
| `theme_copper` | table_theme | Cobre & Carvão | Épica | 15.000 |
| `theme_aurora` | table_theme | Aurora Austral | Lendária | 35.000 |
| `back_plain` | card_back | Liso | Grátis | 0 |
| `back_diamonds` | card_back | Losangos | Comum | 2.500 |
| `back_waves` | card_back | Maré | Comum | 2.500 |
| `back_constellation` | card_back | Constelação | Rara | 6.000 |
| `back_eclipse` | card_back | Eclipse | Rara | 6.000 |
| `back_stained_glass` | card_back | Vitral | Épica | 15.000 |
| `back_portal` | card_back | Portal | Épica | 15.000 |
| `back_matte_gold` | card_back | Ouro Fosco | Lendária | 35.000 |
| `avatar_fox` | avatar | Raposa | Grátis | 0 |
| `avatar_owl` | avatar | Coruja | Grátis | 0 |
| `avatar_cat` | avatar | Gato de Óculos | Comum | 2.500 |
| `avatar_robot` | avatar | Autômato | Comum | 2.500 |
| `avatar_wolf` | avatar | Lobo | Rara | 6.000 |
| `avatar_astronaut` | avatar | Astronauta | Épica | 15.000 |

Regras:
- A compra é atômica numa transação: débito no ledger (`shop_purchase`) + insert em `user_cosmetics`. Item já possuído → `409 ALREADY_OWNED`, sem débito.
- Só é possível comprar com fichas da **carteira** (nunca do stack em mesa).
- **Fora de venda (D-300):** `avatar_dragon` e `avatar_phoenix`. Ficam no banco com `active = false`: a loja não os lista nem vende, e a posse de quem comprou não muda. O app os mostra como o Ivo (`05` §2.2).
- Itens não são revendáveis nem reembolsáveis.
- Toda arte é original. Nenhum asset de terceiros sem licença registrada em `mobile/assets/LICENSES.md`.

---

## 5. Métricas de saúde econômica (painel do Economista)

| Métrica | Alvo inicial | Ação se fora do alvo |
|---|---|---|
| Faucet médio por DAU/dia (só fontes grátis) | 800–1.400 | Ajustar login/ads |
| Sink (loja) / (Faucet + compras líquidas), janela de 7 dias | ≥ 35% | Novos itens ou `rakePercent` 1–3% |
| % de DAU com saldo + escrow < 200 | ≤ 15% | Revisar o bônus do dia 1 |
| Resultado líquido da casa (bots) por sala, 7 dias | entre −5% e +5% do volume que os bots apostaram | Ajustar `bots.json` |
| Mediana de saldo, coorte D7 | Acompanhar | Detectar inflação |
| Compras líquidas / Faucet, janela de 7 dias (D-190) | ≤ 50% | Rever os pacotes de §8.1 |
| Compras reembolsadas / compras, 30 dias (D-190) | ≤ 5% | Investigar abuso ou defeito de entrega |
| Gasto do maior comprador e nº de contas acima de R$ 500 em 30 dias (D-190) | Acompanhar | Sem teto de gasto (§8.2), é onde aparecem fraude e gasto fora de controle: olhar a conta à mão |

**Como medir (D-086).** As cinco métricas e a auditoria de conservação são consultas SQL em `docs/qa/economy-queries.sql` (M1..M5, A1..A3), rodadas sobre o banco de staging. Definições que valem para o painel:
- **DAU** = contas com ao menos um lançamento em `chip_ledger` no dia UTC. Quem abre o app sem resgatar nem sentar não conta (o painel superestima a métrica de faucet por DAU até existir tabela de sessões).
- **Faucet** = `signup_grant` + `daily_login` + `ad_reward` (a compra não entra: é fonte paga). **Compras líquidas** = `chip_purchase` + `purchase_refund_reversed` − o que `purchase_refund` debitou. **Sink** = `shop_purchase` (a compra é um **ralo**: sem ela a conservação em banco falha). `admin_adjust` não é faucet de §1: fica fora das métricas e entra só na auditoria.
- **Patrimônio** (métrica 3) = `wallets.balance` + `table_escrow.stack` no momento da consulta; rodar no fechamento do dia UTC.
- **Resultado da casa** (métrica 4) = Σ `house_ledger.delta` na janela + stack dos bots ainda em mesa; **volume** = antes + apostas dos assentos de bot em `hand_history.summary`.
- **Conservação em banco**: `Σ carteiras + Σ escrow + Σ bancas = Σ(signup_grant, daily_login, ad_reward, admin_adjust comum, chip_purchase, purchase_refund_reversed) − Σ shop_purchase − Σ purchase_refund − Σ account_deleted` (débitos em valor absoluto). A dívida de §8.6 fica **fora** da conta: só o que foi de fato debitado entra. O `admin_adjust` **de mesa** (`ref_id` = mesa com operação em `wallet_operations`) também fica fora: devolve ficha perdida ou retira ficha paga a mais, não cria ficha nova (quadro D9 do ajuste manual; P-507, #225). Diferença ≠ 0 é bug crítico (`AGENTS.md` regra 6).
- **Exemplo da compra nas métricas:** 100 DAU ganham 1.000 por dia: faucet de 700.000 na semana. Entram 20 pacotes de 5.000 e 5 de 35.000 (275.000), e um de 5.000 é reembolsado e debitado inteiro: compras líquidas de 270.000. Compras/faucet = 38,6% (dentro). Se a loja queimou 350.000, o ralo é 350.000 / 970.000 = 36,1% (dentro).
- As consultas de `docs/qa/economy-queries.sql` e o quadro D9 de `docs/qa/ajuste-manual-diagnostico.sql` ainda não conhecem a compra: mudam junto da M4-T39, e até lá a conservação acusaria diferença falsa.

---

## 6. Banca da casa (bots)

- Os bots fazem buy-in a partir da conta de sistema `house` (tabela `house_accounts`, uma linha por sala). Essa conta pode ficar negativa e **não** é carteira de usuário.
- Buy-in do bot: valor uniforme entre o mínimo e o máximo da sala, arredondado ao ante.
- Bot com stack < 30% do buy-in inicial ao fim da mão: faz recompra até o buy-in inicial (lançado como `bot_rebuy` contra a `house`).
- Quando o bot sai da mesa, o stack dele volta para a `house` (`bot_cashout`).
- A invariante de conservação inclui a `house` (ver `04`).
- **Partida privada (D-334, desligada; `03` §3.12):** bot entra com 200 fixos da banca da Novato e **não recompra**; quebrado, é trocado por outro de 200 entre mãos. São no máximo 4 bots por partida (2 + `MaxBotReplacements`, padrão 2, de 0 a 4), então a banca arrisca no máximo 800 por partida no padrão e 1.200 no teto. Ex.: 4 bots entram (−800), três quebram e o último sai com 200 (+200): a banca perde 600. O resultado diário é medido à parte e avisa o PO acima de um limite (alerta 4815).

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
| Repasse na partida privada (`03` §3.12) | Entrada e recompra de no máximo 200; nunca o mesmo aparelho, mesma rede pode (D-317); registro por par e por dia por 180 dias; sinais só para revisão. Ficha comprada vale na hora, e cada conta **perde no máximo 1.200 em 24 h** somando todas as salas (decisão do PO, 2027-01-01). Ex.: 6 entradas de 200 perdidas, a 7ª é recusada até a primeira completar 24 h da saída | Transação da entrada + jobs |
| Contas repetidas e dívida na partida privada | Só joga conta salva no Google ou na Apple e sem dívida de fichas. O convidado espera na sala e pode salvar a conta ali | Transação da entrada |
| Corrida na compra | Transação `SERIALIZABLE` ou `UPDATE wallets SET balance = balance − $p WHERE user_id=$u AND balance ≥ $p` (checa linhas afetadas) | Banco |
| Saldo negativo | `CHECK (balance >= 0)` | Banco |
| Recibo falso, repetido ou de outra conta; reembolso depois de gastar; repasse de ficha comprada | §8.5 a §8.7 | API + banco + jobs |

**Reset diário**: não há job. Os limites dependem de `reward_date = data UTC atual`, então "resetar" é simplesmente começar uma data nova. `GET /api/rewards/status` devolve `nextResetUtc` (próxima meia-noite UTC) para o contador do app.

### 7.1 Reinstalar no Android (P-89, D-225)

**Aceito na v1.0.** Reinstalar no Android gera outro `deviceId`. O que protege o bônus:

| Situação ao reinstalar | Resultado |
|---|---|
| Conta salva no perfil da loja (o app tenta a loja antes de criar convidado) | Volta a mesma conta, sem bônus novo |
| Perfil que já usou o bônus, conta excluída há menos de 12 meses | Conta nova com 0 |
| Convidado sem perfil da loja | Conta nova com 2.000; a anterior fica **inacessível**, com o saldo que tinha |

No último caso o jogador troca a conta por outra de 2.000: não soma. Só ganha quem tinha menos que isso ou quem perde antes as fichas para outra conta, o que os sinais de `04` A5 vigiam. Quem usa vários perfis de jogos fica, sim, com uma conta de 2.000 por perfil novo. O limite continua em 3 contas por IP em 24 h (§7), no máximo **6.000** fichas de bônus por IP por dia; trocar de rede contorna o limite por IP. Motivo: fichas não voltam a ser dinheiro, e fechar a brecha pediria outro identificador de aparelho (dependência e dado pessoal novos).

**Limite que também se aceita na compra (SEC-R257-01):** como o aparelho vira outro, o convidado novo sem perfil da loja não herda a dívida, a suspensão por reembolso nem a trava do comprador novo (§8.7). As fichas e a dívida da conta anterior ficam nela, inacessíveis.

- **Testes:** `DoD_signup_bonus_once_per_device_hash`, ACC-09 (`ACC_09_no_second_bonus_with_a_used_device_or_a_used_profile`) e o 4º convidado por IP (`429 GUEST_LIMIT`).

### 7.2 Atendimento e vínculo de conta (P-639, D-225)

**O atendimento nunca desfaz, move nem cria vínculo com perfil da loja**, nem à mão no banco, nem entrega o acesso de uma conta a quem escreve. Também não passa fichas ou itens para outra conta. Motivo: um e-mail não prova quem é o dono (nome e saldo aparecem na mesa, e captura de tela se copia), então qualquer exceção seria um caminho para tomar a conta de outra pessoa.

Quem salvou no perfil errado:
- continua usando a conta no próprio aparelho; o dono daquele perfil também consegue abri-la;
- a única forma de desfazer é `Perfil → Excluir conta`, que apaga fichas e itens (`03` §3.8.6). Quem tem compra pede o reembolso **antes**, nos termos de §8.6;
- a conta nova no mesmo aparelho ou perfil nasce sem bônus enquanto durar a marca de 12 meses (`03` §3.8.8).

Vale para a v1.0; um botão de desvincular só entra com spec nova e revisão do Security. **Teste:** não há rota de desvincular (`03` §3.8.3); a regra é de processo e vai para o roteiro de atendimento.

---

## 8. Compra de fichas com dinheiro real (D-184, D-190)

Limites da decisão do PO: só pela cobrança da App Store e do Google Play; **sem saque**, sem troca por prêmio, sem presente entre contas, sem item aleatório. O que as lojas e a lei pedem está em `docs/release/politica-das-lojas.md` §7. IDs `IAP-xx`: testes propostos (§8.9).

### 8.1 Pacotes e preços (aprovados pelo PO em 2026-12-24)

| SKU | Fichas | Preço (BRL) | Fichas por R$ 1 | Referência |
|---|---|---|---|---|
| `chips_5k` | 5.000 | **R$ 4,90** | 1.020 | entrada mínima da sala Alta |
| `chips_15k` | 15.000 | **R$ 12,90** | 1.163 | um item Épico |
| `chips_35k` | 35.000 | **R$ 24,90** | 1.406 | um item Lendário |
| `chips_80k` | 80.000 | **R$ 49,90** | 1.603 | três buy-ins máximos da Alta (75.000), com sobra |

**Lógica dos preços:** cada pacote compra algo que o jogador já conhece, e o menor vale uns 4 dias de jogo grátis no máximo (5.000 ÷ 1.371 por dia). Quanto maior o pacote, mais fichas por real: o de 80.000 rende 57% mais que o de 5.000.

**O que sobra para o PO, antes de imposto**, com os programas de taxa reduzida (15% no total nas duas lojas hoje; `politica-das-lojas.md` §7.6): R$ 4,17 · R$ 10,97 · R$ 21,17 · R$ 42,42.

Regras:
- O mesmo preço nas duas lojas. Se a loja não tiver o valor exato, usa-se o ponto mais próximo, com OK do PO. O app mostra **o preço que a loja devolve**, nunca um texto fixo.
- A quantidade faz parte do SKU e não muda. Outra quantidade = outro SKU. Assim, compra iniciada antes de uma mudança entrega o que foi prometido. (IAP-01)
- Uma unidade por compra. Produto **consumível**. Ficha comprada não vence.
- Ficha comprada e ficha grátis são iguais: mesma carteira, mesmas salas, mesmos itens.

### 8.2 Sem limite de gasto

Decisão do PO (2026-12-24): **não há teto de gasto** por dia nem por mês. O app é só para adultos, e jogos do mesmo tipo vendem no Brasil pacotes mais caros que o nosso maior (`politica-das-lojas.md` §7.5).

- Ex.: quem é cliente há mais de 7 dias e compra `chips_80k` quatro vezes no mesmo dia (R$ 199,60) recebe 320.000 fichas, sem recusa.
- O que ainda impede uma compra nova: estar sentado (§8.4), idade não confirmada (§8.3), dívida de fichas (§8.6), suspensão por reembolsos ou trava do comprador novo (§8.7), ou venda desligada (§8.9).
- **Pago é entregue.** Pagamento válido que se completa depois de um desses impedimentos é creditado mesmo assim; o impedimento só vale para abrir compra nova. Ex.: a compra ficou pendente na segunda, a conta foi suspensa na terça e o pagamento caiu na quarta: credita. Vale também para **conta suspensa** pelo anti-abuso: não abre compra nova, mas o que já pagou é creditado e fica parado na carteira. Só **conta excluída** nunca recebe: a compra é recusada na loja, para o dinheiro voltar. (IAP-13, IAP-12)
- **Exceção no Google Play** (decisão do PO, 2026-12-25, D-211): cada pedido de compra feito no jogo credita **um** pagamento só. Um 2º pagamento com o mesmo pedido não credita, não é consumido, avisa o PO, e o Google devolve o dinheiro em até 3 dias. O app normal faz um pedido novo a cada compra; isto pega app adulterado, que faria um pedido e pagaria várias vezes para fugir das travas. (IAP-48)
  - Ex.: um pedido de `chips_80k` pago 3 vezes (R$ 149,70) → 80.000 fichas, não 240.000; R$ 99,80 voltam pelo Google.
  - Não é 2º pagamento: o mesmo recibo reenviado, nem um 1º pagamento que nunca creditou (pendente, cancelado). Ex.: o cartão falhou e o jogador pagou de novo os R$ 49,90 → 80.000 fichas.
  - Na App Store nada muda: os dois pagamentos creditam, porque lá o dinheiro não volta sozinho.

### 8.3 Idade

- O app é só para **maiores de 18 anos** (mesma faixa dos Termos e das lojas).
- **A cada abertura**, antes de criar conta e antes de qualquer anúncio, o app lê o **sinal de idade da loja** (Play Age Signals no Android, Declared Age Range no iOS). Regra aprovada pelo PO (P-568, D-205); telas, limite de tempo e leitura do sinal no `05` §4.9.

| Sinal | Jogar | Comprar fichas | Ex. |
|---|---|---|---|
| **Menor de 18** | Não: tela de bloqueio, sem conta nova e sem anúncio (se a resposta chegar depois de entrar, o jogo fecha na hora) | Não | `16-17` → bloqueio |
| **18 ou mais** | Sim | Sim, se nada mais impedir (§8.2) | `18+` → joga e compra |
| **Sem sinal** (não compartilhado, sem resposta, erro, API ausente) | Sim, com as fontes grátis | Não | Loja sem resposta → joga; na compra: "Não foi possível confirmar sua idade pela loja. A compra fica indisponível." |

- Perguntar "você tem 18 anos?" não substitui o sinal. (IAP-06)
- Um menor sem sinal joga: é o risco que o PO aceitou na opção B (`politica-das-lojas.md` §7.4.4).
- **Conta que já existe num aparelho com sinal de menor:** fica parada: o bloqueio não gera débito nem crédito. Fichas em mesa seguem a regra de desconexão, e pagamento ou reembolso já em curso na loja termina no servidor (§8.5 e §8.6). O app não avisa o servidor e não apaga nada sozinho, porque a loja pode estar errada; a tela mostra como contestar e como pedir a exclusão.
- O app manda ao servidor só **liberada ou não**, e só ao abrir uma compra; nunca a faixa de idade nem a resposta da loja. No aparelho, a faixa fica só na memória.
- O sinal chega pelo app e um app adulterado pode mentir: ele cumpre o dever de idade, não protege dinheiro. A proteção das fichas é o recibo (§8.5).

### 8.4 Onde e como vender (sem pressão)

- **Só na Loja, na aba Fichas, por toque do jogador, e nunca sentado.** Com `table_escrow` ou assento em memória, o servidor recusa (`409 SEATED`), como no anúncio. Ex.: o jogador zera na mesa; a oferta de recompra usa só a carteira e **não** mostra compra. (IAP-07)
- Proibido: janela automática ao perder ou ficar sem fichas, notificação de venda, contagem regressiva, oferta relâmpago, "primeira compra em dobro", preço riscado, selo "mais vendido", e qualquer texto que sugira ganhar dinheiro ou recuperar perda.
- Sem saldo para uma sala ou item, o app mostra **primeiro** as fontes grátis (login, vídeo) e pode ter um link simples para a Loja.
- Relação com as salas: a compra não muda o saldo exigido nem a sugestão do lobby. Ex.: conta nova com 2.000 compra 5.000 e fica com 7.000. Pode entrar na Alta (≥ 5.000), mas o lobby sugere a Intermediária (7.000 ≥ 5 × 1.000; a Alta pediria 25.000). (IAP-08) De graça, no engajamento máximo, a mesma conta passa de 5.000 no 3º dia: 2.000 + 1.100 + 1.150 + 1.200 = 5.450.
- **Conta convidada pode comprar**, com aviso antes: a compra fica nesta conta e, sem vínculo com Google Play Games ou Game Center (M4-T33), perder a conta perde as fichas. A loja não restaura consumível.

### 8.5 Entrega

1. O app pede ao servidor para comprar o SKU; o servidor confere sessão, assento, idade, dívida, suspensão e chave de venda, e devolve um identificador da compra preso à **conta**.
2. O app abre a cobrança da loja levando esse identificador, que é o da **compra**, nunca o `userId`.
3. O servidor valida o recibo **com a Apple ou o Google**, nunca pela palavra do app: app certo, produto da tabela, pago (não pendente), quantidade 1, ambiente de produção, conta certa. "Conta certa" sai do campo assinado pela loja e tem de bater com a compra aberta no servidor.
4. Crédito no ledger e registro da compra **na mesma transação**, com registro único por transação da loja. Só depois a compra é consumida/finalizada na loja.

| Caso | Resultado | Teste |
|---|---|---|
| Mesmo recibo enviado 5×, ou resposta perdida e repetida | 1 crédito de 5.000; as outras respostas dizem "já creditada" | IAP-09 |
| Recibo falso, de outro app, ou de teste/sandbox em produção | 0 fichas e registro do evento (exceção só na revisão da loja, abaixo) | IAP-10 |
| Recibo da conta A enviado pela conta B | As fichas vão para **A**, nunca para B. A resposta a B não revela a conta nem o saldo de A | IAP-11 |
| Recibo válido sem conta reconhecível (ou conta excluída) | 0 fichas. No Google, a compra **não** é consumida e o reembolso é automático depois de 3 dias; na Apple, o jogador pede o reembolso, e a compra pode ser finalizada para não prender o pacote (`03` §3.9.6) | IAP-12 |
| Quantidade diferente de 1 no recibo | 0 fichas e registro do evento. No Google, a compra não é consumida; na Apple, é finalizada (`03` §3.9.6) | IAP-27 |
| Pagamento pendente | 0 fichas até a loja confirmar; depois, 1 crédito, mesmo com o app fechado ou a compra já suspensa (§8.2) | IAP-13 |
| Pagamento confirmado com o jogador já sentado | Credita na carteira; o stack da mesa não muda | IAP-14 |

**Compra de teste na revisão da Apple.** O revisor testa a compra no [mesmo sandbox dos testes](https://developer.apple.com/help/app-review/before-submitting-for-review/configure-in-app-purchases), com o app de produção (`politica-das-lojas.md` §7.3). Regra:
- Por padrão, sandbox em produção credita 0.
- Uma chave no servidor libera o sandbox, ligada **só durante a revisão** e desligada em seguida. Ligada, há um teto total de **200.000 fichas por dia UTC**, somando todas as contas. Cabe um de cada pacote (135.000) e sobra para repetir.
- O crédito sai marcado como teste e não entra em receita nem nas métricas de compra de §5; na conservação ele entra, porque a ficha existe.
- Ex.: chave ligada e 190.000 já creditadas; uma compra de teste de 15.000 daria 205.000: credita 0. (IAP-26)

### 8.6 Reembolso e estorno

"Reembolso" aqui é qualquer devolução do dinheiro: pedido do jogador, decisão da loja, devolução feita pelo PO ou contestação no cartão. **Dinheiro devolvido = fichas devolvidas.** O saldo nunca fica negativo.

| Caso | Devolve o dinheiro? | Fichas |
|---|---|---|
| Pedido a nós **em até 7 dias** da compra | **Sempre**, mesmo com ficha gasta | Retiradas; o que faltar vira dívida (§8.6.2) |
| Pedido a nós **depois de 7 dias** | Só se as fichas do pacote **não foram gastas** (§8.6.1) | Retiradas |
| Ficha paga e **não entregue** por falha nossa | Entrega ou devolve, sempre, sem prazo | — |
| Devolução decidida pela **loja ou pelo cartão** | Não depende de nós | Retiradas; o que faltar vira dívida |

Decisão do PO em 2026-12-24, depois de a pesquisa não achar base segura para recusar nos 7 dias (`politica-das-lojas.md` §7.5).

**Como contar os 7 dias:** o dia da entrega das fichas não conta, e o prazo vai até 23:59 do 7º dia seguinte, no horário de Brasília. Vale a data do pedido, não a da resposta. Ex.: fichas entregues em 01/03 às 10h → pedido aceito até 08/03 às 23:59; pedido feito em 08/03 e lido em 10/03 também vale. (IAP-30)

**Ex. nos 7 dias (IAP-30):** compra de 5.000, gastou 3.800 e pede no 3º dia: recebe os R$ 4,90; debita 1.200 e ficam 3.800 de dívida. Sentado, também é aceito: a cobrança do que está na mesa espera o cash-out.

#### 8.6.1 Depois de 7 dias: fichas não gastas

Ficha comprada e ficha grátis se misturam na mesma carteira, então "não gastas" é uma conta, não uma marca na ficha. As fichas de um pacote de `N` estão **não gastas** quando valem as duas condições:

1. O jogador está **fora da mesa** e tem pelo menos `N` na carteira agora.
2. **Desde o crédito da compra, o saldo dele nunca ficou abaixo de `N`**, contando como dele o buy-in e a recompra que ainda estão em mesa.

Consequências: gasta-se primeiro o que já havia antes; vale o resultado de cada passagem pela mesa, não o sobe e desce dentro dela; e ficha ganha depois não "desgasta" o pacote. A conta sai só do `chip_ledger`.

Exemplos com o pacote de 5.000, todos com pedido no 10º dia (IAP-29):

| Antes | Depois da compra | O que houve | Menor saldo contado | Reembolso |
|---|---|---|---|---|
| 0 | 5.000 | Nada | 5.000 | **Sim**: fica com 0 |
| 3.000 | 8.000 | Comprou item de 2.500 | 5.500 | **Sim**: fica com 500 e com o item |
| 2.000 | 7.000 | Comprou item de 2.500 | 4.500 | **Não**: 500 do pacote foram gastos |
| 0 | 5.000 | Buy-in de 1.000, voltou com 1.000 | 5.000 | **Sim** |
| 0 | 5.000 | Buy-in de 1.000, voltou com 800; depois ganhou 300 no vídeo (5.100) | 4.800 | **Não**, mesmo com 5.100 agora |
| 0 | 5.000 | Buy-in de 1.000, ainda sentado | — | **Espera** sair da mesa |
| 0 | 10.000 (dois pacotes de 5.000) | Perdeu 3.000 | 7.000 | **Um** pacote sim (fica com 2.000); o outro, não |

- **Todo reembolso feito por nós começa no servidor** (nos 7 dias ou depois): um comando do PO confere a regra, retira as fichas, cria a dívida se houver e marca a compra "reembolso em curso". **Só então** o PO devolve o dinheiro. Assim ninguém gasta no intervalo. Outro comando desfaz, se a devolução falhar. Enquanto está "em curso", o aviso ou a consulta à loja que ainda diga "paga" não devolve as fichas, e o que diga "reembolsada" não debita de novo. (IAP-32)
- Ex.: carteira 5.000 → comando → carteira 0 → o PO devolve R$ 4,90 → chega o aviso do Google → nada muda.
- **Dinheiro devolvido fora da loja** (Pix, por exemplo): a loja vai dizer "paga" para sempre. Por isso a compra guarda **por onde o dinheiro voltou**. "Reembolsada por nós, fora da loja" é um estado **final**: nenhum aviso, consulta ou `REFUND_REVERSED` devolve as fichas; só o comando de desfazer. Se depois a loja também reembolsar, não há segundo débito, e o PO é avisado, porque pagou duas vezes. (IAP-32)
- Ex.: a Apple negou; o PO devolveu R$ 4,90 por Pix e as 5.000 fichas saíram. A consulta do dia seguinte diz "paga" → carteira segue 0. Um mês depois, a Apple também reembolsa → carteira segue 0 e o PO recebe o aviso.
- **"Em curso" há mais de 48 h:** avisa o PO uma vez, pelo canal do monitor e sem dado pessoal. Ou o dinheiro não foi devolvido, ou faltou concluir. (IAP-32)
- **Vários pedidos juntos:** uma compra por vez, da mais antiga para a mais nova.

#### 8.6.2 Como as fichas são retiradas (dívida aprovada pelo PO em 2026-12-24)

1. **O aviso da loja é só um gatilho.** Antes de mexer em ficha, o servidor confere se o aviso é autêntico (assinatura da Apple; identidade de quem envia, no Google) **e** consulta o estado da transação na loja. Vale o que a consulta diz, salvo compra em curso ou reembolsada por nós fora da loja (§8.6.1). Sem resposta, nada muda e ele tenta de novo. O comando do PO (§8.6.1) é a única outra porta.
2. Confirmado o reembolso de `N` fichas, o servidor debita `min(N, saldo da carteira)` (`purchase_refund`). O que faltar vira **dívida de fichas** da conta, guardada à parte, fora da carteira.
3. **Enquanto há dívida, todo crédito do servidor abate primeiro.** O crédito entra inteiro no ledger e, na mesma transação, sai `min(dívida, saldo)` como `purchase_refund`. Vale para login, vídeo, volta da mesa, devolução de buy-in e crash recovery.
4. O stack na mesa **não é tocado** durante o jogo: a cobrança acontece no cash-out. Os adversários não perdem o que já ganharam.
5. Com dívida, não há compra nova (`409 CHIP_DEBT`): o jogador pagaria e não receberia as fichas. Se um pagamento antigo pendente cair nesse meio-tempo, credita e abate como qualquer crédito, com aviso na tela.
6. Itens já comprados com fichas ficam com o jogador; a dívida cobre o valor deles.
7. **Cada mudança acontece uma vez só porque a compra tem um estado** (creditada, reembolsada, anulada), mudado na mesma transação do débito e da dívida. A chave do ledger não basta: com saldo 0 não há lançamento, e um aviso repetido dobraria a dívida.
8. O app mostra o motivo e quanto falta. Não há juros, prazo, cobrança em dinheiro nem suspensão por dever fichas.

**Exemplo completo (IAP-15).** Compra de 5.000; o jogador tem 1.000 na carteira e 3.000 na mesa quando chega o reembolso:

| Evento | Crédito | Abate | Carteira | Dívida |
|---|---|---|---|---|
| Reembolso de 5.000 | — | 1.000 | 0 | 4.000 |
| Sai da mesa com 3.500 | 3.500 | 3.500 | 0 | 500 |
| Vídeo | 300 | 300 | 0 | 200 |
| Login (dia 2) | 250 | 200 | 50 | 0 |

Soma dos débitos: 1.000 + 3.500 + 300 + 200 = 5.000, igual ao pacote.

| Outro caso | Resultado | Teste |
|---|---|---|
| Saldo cobre tudo: 7.000, reembolso de 5.000 | Carteira 2.000, dívida 0 | IAP-16 |
| Mesmo aviso de reembolso 3× (loja repete, ou aviso + consulta), também com **saldo 0** | 1 efeito só. Ex.: saldo 0, reembolso de 5.000 avisado 3× → dívida 5.000, não 15.000 | IAP-17 |
| Reembolso chega **antes** do crédito | A compra fica anulada e não credita, salvo se a loja desfizer o reembolso | IAP-18 |
| A Apple desfaz o reembolso (`REFUND_REVERSED`) | Zera a dívida restante daquela compra e devolve só o que já foi debitado. Ex.: debitou 1.000 + 500, dívida 3.500 → dívida 0 e crédito de 1.500 | IAP-19 |
| Reembolso desfeito de compra que **nunca creditou** (IAP-18 e depois `REFUND_REVERSED`) | O jogador pagou: credita os 5.000 | IAP-24 |
| Reembolso → desfeito → reembolso de novo | Cada volta vale uma vez. Ex.: carteira 5.000 → 0 → 5.000 → 0 | IAP-24 |
| Avisos fora de ordem (o "desfeito" chega antes do reembolso) | Vale o estado consultado na loja: se ela diz "paga", nada é debitado | IAP-24 |
| Aviso falso, de reembolso ou de reembolso desfeito | 0 fichas, dívida igual, registro do evento | IAP-25 |
| Dois reembolsos de compras diferentes, 5.000 e 15.000, com saldo 0 | Dívida 20.000; abate da mais antiga para a mais nova | IAP-20 |
| Reembolso de conta excluída | Só muda o estado da compra; nada a debitar. A dívida que a conta tinha acaba com ela; a suspensão de compra continua no aparelho | IAP-21 |

**O dinheiro nunca espera a ficha.** A devolução não depende de quitar a dívida, e a dívida nunca vira cobrança em dinheiro.

**Quanto dói:** quem gastou tudo e foi reembolsado em 5.000 leva uns 4 dias de fontes grátis para zerar; em 35.000, uns 26 dias; em 80.000, uns 58.

**Política de reembolso** (texto para os Termos e o FAQ):
- **App Store:** o pedido é à Apple, que decide e devolve; nós não conseguimos devolver por lá. Se a Apple negar um pedido feito nos 7 dias e o jogador nos procurar, vale a mesma regra, porque o vendedor é o PO: devolver por outro meio (Pix, por exemplo), sempre pelo comando do servidor.
- **Google Play:** até 48 h da compra, o caminho mais rápido é o Google. Quem pedir a nós é atendido pelas regras acima.
- Os Termos **não podem** dizer que ficha gasta perde o direito nos 7 dias.
- O PO não faz reembolso parcial: não há regra de fichas para ele na v1.0. E devolve sempre com a opção de **revogar** a compra: sem ela, a lista de compras anuladas do Google não mostra a devolução, e as fichas ficariam com o jogador.

#### 8.6.3 Crédito manual feito na conta errada (decisão do PO em 2026-12-27)

Quando o PO credita uma compra à mão e erra a conta, um comando a troca (`03` §3.9.9): a conta certa recebe o pacote inteiro, e a errada devolve o que tem. **O que a errada já gastou vira dívida dela**, abatida como em §8.6.2; enquanto dever, ela não compra. Assim, uma compra rende um pacote só. (IAP-55)

- Ex.: 5.000 fichas foram para A por engano; A gastou 3.800 e tem 1.200. Saem as 1.200, A fica com 0 e dívida de 3.800; B recebe 5.000.
- **Não conta como reembolso repetido** (§8.7): A não pediu nada, e o dinheiro não voltou.
- Só vale para crédito manual. Ficha que o app entregou a quem comprou nunca muda de conta.

### 8.7 Abuso

| Vetor | Regra | Exemplo |
|---|---|---|
| Comprar, gastar e pedir o dinheiro de volta em série | **3 reembolsos em 180 dias** na conta ou no aparelho → compra nova suspensa até revisão manual e flag `refund_abuse`. O jogo continua liberado. 1 ou 2 reembolsos não geram punição, e o reembolso com o pacote inteiro devolvido na hora, sem dívida, não conta | Reembolsos em 02/01, 10/02 e 05/03 → compra suspensa em 05/03 (IAP-22) |
| Comprar em A, perder de propósito para B e pedir reembolso em A | A fica com a dívida; e o sinal novo abaixo marca o par | A compra 35.000, entrega 30.000 a B e é reembolsada com 5.000 na carteira: debita 5.000, dívida de 30.000 |
| Vender fichas por fora (B paga A em dinheiro) | Proibido nos Termos; mesmo sinal | — |
| Comprar muito logo na chegada, antes de qualquer sinal | **Trava do comprador novo** (abaixo) | — |
| Conta nova para fugir da dívida | O bônus de cadastro é 1× por aparelho (§3.1), e a suspensão vale para o aparelho. No iPhone isso costuma segurar o jogador comum, porque o identificador tende a sobreviver à reinstalação. **No Android não segura:** reinstalar troca o `deviceId`, e o convidado novo, sem perfil da loja, nasce sem a dívida, sem a suspensão e com a trava do comprador novo zerada, sem app adulterado (SEC-R257-01, §7.1). A conta salva na loja volta com a dívida e a suspensão dela. Quem usa app adulterado escapa nos dois (ver "O que resta"). Excluir a conta e criar outra não apaga a suspensão: a compra de conta excluída guarda a marca do aparelho por 180 dias (`03` §3.8.7) | No mesmo aparelho, sem reinstalar no Android, a conta nova nasce com 0 |

**Sinal pedido ao Security (`04` A5): `purchase_transfer_suspect`.** Conta A comprou nos últimos 7 dias e, desde a compra, perdeu para **um mesmo humano B** um líquido ≥ 5.000 fichas **e** ≥ 50% do que comprou. Não depende de haver reembolso. O líquido do par é, em cada mão, a perda de A dividida entre os ganhadores na proporção do ganho de cada um, menos o caminho inverso. "Desde a compra" = desde a mais antiga dentro da janela. Bot entra na divisão dos ganhos, mas nunca é B. (IAP-23)
- **Segundo gatilho:** quando A é reembolsada, a conta é refeita sobre todas as mãos de A desde a compra que ainda existam (até 30 dias). Sem ele, bastaria esperar o 8º dia. Ex.: A compra 15.000 no dia 1, entrega 12.000 a B no dia 10 e é reembolsada no dia 12: 80% → flag.
- **No reembolso, havendo B, a revisão não espera o job de 1 h:** a flag de B sai em até 10 min, junto com um aviso ao PO, mesmo com dívida abaixo de 35.000, e segue o procedimento da P-509. As fichas repassadas são o que resta a proteger. A devolução do dinheiro a A **não espera** a revisão. No exemplo acima, o aviso sai no dia 12, em até 10 min depois do reembolso.
- Ex.: A comprou 15.000. Numa mão, A perde 6.000; B ganha 4.000 e C ganha 2.000 → 4.000 vão para o par A→B. Noutra, A perde 5.000 só para B, e em outra B perde 1.000 para A: líquido 8.000 ≥ 5.000 e 53% ≥ 50% → flag. Com 7.000 (47%) não marca.
- Como toda flag da v1.0, só gera revisão manual: ninguém perde ficha nem conta automaticamente. As fichas que já estão com B ficam lá até a revisão.

**O que resta, sem teto de gasto.** O golpe "compra em A, passa para B, pede reembolso e abandona A" fica possível e **sem limite de tamanho por aparelho**. Ex.: A compra dez pacotes de 80.000 num dia (R$ 499,00), perde 800.000 para B e só depois pede os dez reembolsos. Se a loja devolver tudo, B fica com 800.000 fichas que ninguém pagou, e A, com uma dívida que nunca será quitada.

| Defesa | O que faz nesse caso | O que não faz |
|---|---|---|
| Dívida (§8.6) | A não joga mais com ficha grátis até quitar | Não segura quem abandona a conta |
| 3 reembolsos em 180 dias | Impede **novas** compras na conta e no aparelho | Chega tarde: as dez compras são anteriores ao 1º reembolso |
| `purchase_transfer_suspect` | Marca A e B na rodada seguinte do job (até 1 h) | Só avisa; as fichas de B dependem da revisão |
| Pagar de verdade, a métrica de reembolso (§5) e a chave de desligar (§8.9) | Cada tentativa exige dinheiro real; reembolso acima de 5% chama atenção, e a venda pode parar na hora | Depende de alguém olhar |
| Aviso de dívida grande (abaixo) | O PO sabe na hora, com o repasse ainda recente e B revisável | Não desfaz nada sozinho |
| As lojas | Podem negar reembolso repetido | Não controlamos nem conhecemos o critério |

**Aviso de dívida grande.** Quando um reembolso faz a dívida total da conta chegar a **35.000 fichas ou mais**, o servidor avisa o PO na hora, pelo canal do monitor, sem esperar a fila de revisão. Um aviso por vez que a dívida cruza o valor, sem nome nem dado pessoal. Ex.: saldo 0 e dez reembolsos de 80.000 → avisa no 1º (dívida 80.000) e não repete nos outros nove; um reembolso de 5.000 sem saldo não avisa. (IAP-28)

**"Por aparelho" não é barreira contra fraude.** O `device_hash` vem de um identificador que o próprio app informa: um app adulterado troca de "aparelho" à vontade.

**Conclusão:** as três regras bastam para **descobrir** o golpe e parar a repetição, **não para impedir a primeira vez**. O dano é de inflação e jogo justo: ficha não vira dinheiro pelo jogo, e o valor reembolsado volta para quem pagou. Mas fichas assim podem ser vendidas por fora.

**Trava do comprador novo** (antifraude, não de gasto; aprovada pelo PO em 2026-12-24). Nos **7 dias (168 h) depois da 1ª compra creditada da conta**, no máximo **3 compras a cada 24 h**. (IAP-31)
- Conta quem já foi creditado e quem está com a cobrança aberta ou pendente, somando a conta **e** as outras contas do mesmo aparelho. A cobrança aberta e não paga deixa de contar em 30 min.
- A recusa vem antes da cobrança e diz a hora em que libera. Compra reembolsada continua contando.
- Passados os 7 dias da conta, não há trava, mesmo em aparelho novo: cliente antigo não é afetado.
- Ex.: 1ª compra na segunda às 10h, outras às 11h e às 12h. A 4ª, às 15h, é recusada e libera na terça às 10h. Na segunda seguinte, às 10h, a trava acaba. Se a conta B, nova e no mesmo aparelho, tentar comprar na segunda às 15h, também é recusada.
- **O que ela faz com o golpe do exemplo:** cai de 800.000 para 240.000 fichas nas primeiras 24 h. Em 7 dias ainda caberiam 21 pacotes (1.680.000 fichas, R$ 1.047,90 pagos de verdade), mas os alertas já teriam disparado. Quem espera os 7 dias ou troca de conta e de aparelho escapa: a trava encarece o golpe comum, não o impede.

### 8.8 Textos obrigatórios

Na tela de compra, antes do botão: quantidade e preço da loja; "Fichas são virtuais: não valem dinheiro, não podem ser sacadas nem trocadas por prêmio."; "Somente para maiores de 18 anos."; como pedir reembolso, e que as fichas são retiradas; o suporte; o nome do vendedor, que pelos contratos das lojas é o PO; e o botão "Termos e dados do vendedor", que abre os Termos (§5), onde ficam o CPF ou CNPJ e o endereço (Decreto 7.962 art. 2º; decisão do PO, D-265). O CPF e o endereço não aparecem na tela nem entram no app. A redação final é da M4-T37 e da M4-T40.

### 8.9 Pedidos à M4-T39 (servidor), M4-T40 (app) e ao Security

- **`03` §5:** motivos novos no `ledger_reason`: `chip_purchase`, `purchase_refund`, `purchase_refund_reversed`. Tabelas para a compra (conta, SKU, fichas, preço, loja, transação `UNIQUE`, estado, datas) e para a dívida **por compra**, com `CHECK (debt >= 0)`.
- **Chaves propostas,** sempre com o **id interno** da compra (número curto), nunca o número da transação da loja, que não pode ficar no ledger (`03` §3.8.7): crédito `iap:{compra}`; débito do reembolso `iapref:{compra}:{n}`; reversão `iaprev:{compra}:{n}` (`n` = número da ocorrência, para o caso de reembolsar, desfazer e reembolsar); abate `debt:{chave do crédito}:{compra}` (um crédito pode abater duas dívidas). O `ref_id` segue a mesma regra. Nenhuma chave pode passar de `varchar(100)`: a de estorno já chega a 86 antes do `debt:`, e estourar derrubaria o cash-out inteiro.
- **Unicidade:** um registro por loja e número da transação (`UNIQUE`, que sobrevive à exclusão da conta, `03` §3.8.7) e o estado da compra (§8.6.2 regra 7), não só a chave do ledger.
- **`ref_id` do abate nunca é o id da mesa.** A INV-02-LEDGER soma por `ref_id`; um abate de cash-out com o id da mesa acusaria violação falsa.
- **Ordem das travas:** chave → escrow → carteira → linhas de dívida da conta, da mais antiga para a mais nova, sempre lidas **depois** de travar a carteira. O reembolso segue a mesma ordem. O `03` §5 regra 5 ganha a dívida no fim. Abate e reembolso invalidam o saldo em cache (regra 8).
- Reembolso por **duas vias**: aviso da loja e consulta periódica. A lista do Google só mostra os últimos 30 dias: consultar ao menos 1× por dia. As duas passam pela regra 1 de §8.6.2.
- **Auditoria:** dívida > 0 implica saldo = 0. A única exceção é o `admin_adjust` feito à mão, que hoje não abate: a M4-T39 faz o `ajuste-manual.sql` abater na mesma transação e, até lá, o roteiro precisa avisar.
- Se a validação na loja estiver fora do ar, a compra fica pendente e é repetida; nunca credita sem validar nem some. O Google devolve o dinheiro se a compra não for confirmada em 3 dias.
- **`economy.json` (a M4-T39 muda o arquivo e o schema):**
```json
"chipStore": {
  "packs": [
    { "sku": "chips_5k",  "chips": 5000,  "priceCentsBrl": 490 },
    { "sku": "chips_15k", "chips": 15000, "priceCentsBrl": 1290 },
    { "sku": "chips_35k", "chips": 35000, "priceCentsBrl": 2490 },
    { "sku": "chips_80k", "chips": 80000, "priceCentsBrl": 4990 }
  ],
  "refundAbuse": { "count": 3, "windowDays": 180 },
  "newBuyerGuard": { "accountDays": 7, "maxPurchases": 3, "perHours": 24, "openIntentMinutes": 30 },
  "refundNoQuestionsDays": 7,
  "largeDebtAlertChips": 35000,
  "sandboxReviewDailyChips": 200000
}
```
- **Comandos do PO para reembolso (§8.6.1):** iniciar (com o id da compra), concluir (dizendo se o dinheiro voltou pela loja ou por fora) e desfazer.
  - **Iniciar** recusa só o que está fora da regra: depois de 7 dias, com ficha gasta (mostra o menor saldo contado). Mostra também, **para informar e não para recusar**: quanto vai faltar (dívida), quantos reembolsos a conta e o aparelho têm em 180 dias, e se há `purchase_transfer_suspect` com um B.
  - **Acesso (decisão do Security):** linha de comando na VPS, com `docker compose exec`, conectada como `limiar_app`. **Não é rota HTTP**, nem em `/admin`, porque desfazer credita ficha. Ensaio por padrão; só grava com confirmação; e registra operador, motivo e id da compra na mesma transação, como o ajuste manual.
- **Resposta à Apple no pedido de reembolso (`CONSUMPTION_REQUEST`): depois da v1.0.** O servidor poderia informar o consumo e pedir a recusa, mas isso exige consentimento livre e próprio do jogador, muda os rótulos de privacidade e é só um dos fatores da Apple. Para poucas vendas, não compensa. Na v1.0, o servidor registra o aviso e não responde, como a Apple manda fazer sem consentimento (`politica-das-lojas.md` §7.3).
- **Status da conta:** o `03` §3.8 manda a compra recusar conta que não esteja `active`. Isso vale para **abrir** a compra; o crédito de um pagamento já feito só é recusado em conta excluída (§8.2). A M4-T39 ajusta a frase do `03`.
- **Chave de desligar:** a venda precisa poder ser desligada no servidor sem publicar app. Desligada, não abre compra nova, mas credita e reembolsa as que já existem. No lançamento a venda sai **ligada** (decisão do PO, P-567), e a chave é testada antes: com ela desligada, a loja não abre compra, um pagamento pendente credita e um reembolso debita. (IAP-33)
- **M4-T40:** a tela de §8.4 e §8.8; conferir se o aparelho do revisor da loja devolve o sinal de idade (sem ele, a compra não abre e a revisão pode falhar); arte nova (ícone dos 4 pacotes) só com decisão do PO (regra de ouro 13). Sem arte, texto e o ícone de ficha que já existe bastam.
- **Security e QA:** o sinal de §8.7 no `04` A5; os `IAP-01` e `IAP-06..33` no `04` B2; as consultas de §5.

| ID | O que prova |
|---|---|
| IAP-01 | SKU → quantidade fixa; SKU desconhecido não credita |
| IAP-02 a IAP-05 | Não usados: eram do teto de gasto, retirado pelo PO antes do merge |
| IAP-06 | Só o sinal `18+` abre a compra (a abertura do app: MOB-08 a MOB-12, `04` B5) |
| IAP-07, IAP-08 | Sentado não compra; sugestão do lobby não muda de regra |
| IAP-09 a IAP-14 | Entrega (tabela de §8.5) |
| IAP-15 a IAP-21 | Reembolso e dívida (§8.6), com a conservação de §5 verde em cada passo |
| IAP-22, IAP-23 | Abuso de reembolso e repasse (os dois gatilhos; no reembolso, aviso em até 10 min) |
| IAP-24, IAP-25 | Reembolso desfeito, repetido e fora de ordem; aviso falso |
| IAP-26, IAP-27 | Sandbox na revisão da loja; quantidade diferente de 1 |
| IAP-28 | Aviso de dívida grande: uma vez ao cruzar o valor |
| IAP-29 | Fichas não gastas, depois de 7 dias: os sete casos de §8.6.1 |
| IAP-30 | Pedido nos 7 dias: contagem do prazo, ficha gasta e jogador sentado |
| IAP-31 | Trava do comprador novo: 3 por 24 h, simultâneas, por conta e por aparelho, fim em 168 h |
| IAP-32 | Comando do PO: debita antes de devolver, não duplica com o aviso da loja, desfaz; devolução fora da loja é final e a segunda devolução avisa; aviso de "em curso" há mais de 48 h |
| IAP-33 | Chave de desligar a venda: não abre compra; pendente credita; reembolso debita |
| IAP-48 | Google: 2º pagamento do mesmo pedido não credita (§8.2, D-211). Os IAP-34 a IAP-47 são do servidor: `03` §3.9.15 |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000 | Versão inicial | Game Designer & Economista |
| 2026-12-19 | D-086 | M4-T12: nomes das salas alinhados ao app e à ficha da loja (Novato / Intermediária / Alta; P-67); §5 ganha as definições e o ponteiro para `docs/qa/economy-queries.sql`, com o shop como ralo na conservação (P-103). Nenhum número mudou; `economy.json` confirmado como final de v1.0 | Game Designer & Economista |
| 2026-12-24 | D-190 | M4-T38, compra de fichas com dinheiro real (D-184): cabeçalho e §1 (quarta fonte, paga), §5 (métricas, conservação) e §8 nova (quatro pacotes aprovados pelo PO, sem teto de gasto, idade, entrega, conservação sem o ajuste de mesa (P-507), reembolso com dívida de fichas, repasse, textos, testes IAP-01 e IAP-06..IAP-33 propostos; correções da revisão do Security, SEC-R220-01 a 07 e pedidos à M4-T39). Decisões do PO: reembolso sempre nos 7 dias e, depois, só com fichas não gastas; dívida de fichas; trava do comprador novo | Game Designer & Economista |
| 2026-12-25 | D-211 | §8.2: exceção ao "pago é entregue" no Google Play: o 2º pagamento do mesmo pedido de compra não credita e o Google devolve o dinheiro (IAP-48). Nenhum preço mudou | Backend & Engine Dev (decisão do PO) |
| 2026-12-25 | D-213 | M4-T43 (P-568, P-596): §8.3 com a regra dos 18 anos na abertura (menor não entra; sem sinal joga e não compra) e o que acontece com conta que já existe; §8.7: o aviso de repasse no reembolso sai em até 10 min, como o código faz (D-210). Nenhum número da economia mudou | Game Designer & Economista |
| 2026-12-25 | D-216 | §8.5: compra recusada pode ser finalizada na Apple, para não prender o pacote (P-620); no Google nada muda | Game Designer & Economista |
| 2026-12-26 | D-225 | Regras paradas: §3.5, vídeo não confirmado aceito na v1.0 (P-197); §7.1, bônus em reinstalação no Android aceito (P-89); §7.2, atendimento não mexe em vínculo de conta (P-639). Nenhum valor, limite ou código muda | Game Designer & Economista |
| 2026-12-26 | D-238 | §4: versos Losangos e Ondas redesenhados (Ondas passa a se chamar Maré; SKU, preço e posse não mudam) e dois novos, Eclipse (Rara, 6.000) e Portal (Épica, 15.000); a loja lista por preço (P-750) | Game Designer & Economista (decisão do PO) |
| 2026-12-27 | D-259 | §8.6.3 (nova): crédito manual na conta errada (P-662); o que ela já gastou vira dívida dela, sem contar como reembolso repetido | Backend & Engine Dev (decisão do PO) |
| 2026-12-27 | D-265 | §8.8: CPF ou CNPJ e endereço do vendedor saem da tela de compra e ficam nos Termos, a um toque (P-795) | Orquestrador (decisão do PO) |
| 2026-12-30 | D-300 | §4: entram as mesas Jade (Comum, 2.500) e Nascente (Rara, 6.000); os avatares Dragão e Fênix saem de venda, sem reembolso e sem mexer na posse | Game Designer & Economista (decisão do PO) |
| 2027-01-01 | D-334 | §6 e §7: partida privada (desligada), limite de perda de 1.200 em 24 h e conta salva (decisões do PO), bots com 200, sem recompra e com cota de trocas, medição à parte e linha de repasse; contrato em `03` §3.12 | Dev Full Stack (padrões do Orquestrador; Game Designer confere) |
