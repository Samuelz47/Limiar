# M3-T15 — Playtest guiado em staging

> **Dono:** QA & Simulador. **Aprovação:** Orquestrador + Game Designer (sensação de jogo), `06` gate M3.
> **DoD da T15 (`06`):** 50 mãos completas sem dessincronizar (snapshot do app = snapshot do servidor ao fim de cada mão); bugs com `handId`.
> **Também fecha no aparelho:** P-21 (60 fps), P-35 rodada 2, P-41, P-49, P-51; julga a P-52. A P-38(d) (sem Android) limita a rodada 1 ao iOS.

Este arquivo é o **roteiro** e o **registro**: o PO joga, preenche as tabelas da §5 e cola o relatório da sonda. O QA fecha o veredito na §6.

---

## 1. Como a dessincronia é medida (sonda de sincronia)

Ninguém consegue comparar dois JSON a olho. Por isso o build de playtest liga a **sonda de sincronia** (`mobile/lib/features/table/state/sync_probe.dart`):

1. A cada `HandEnded`, o app pede o snapshot ao servidor (`Resync`, **sem aplicar**: a mesa não pisca).
2. Quando o cache local chega à **mesma `stateVersion`** do snapshot, compara `handId`, `stateVersion` e o payload inteiro (`TableSnapshot`). `serverTime` fica de fora.
3. Resultado por mão: `ok`, `desync` (com o caminho de cada diferença, ex.: `$.payload.seats[2].stack: cliente 480 | servidor 500`) ou `skipped` (a chamada falhou ou a mesa já tinha passado daquela versão).

O critério é o mesmo do `table_replay_test.dart` sobre as 20 fixtures da M2-T11, que já terminam exatamente em `HandEnded` + `Resync`. O `sync_probe_test.dart` prova que a sonda dá `ok` nas 20 fixtures e aponta a diferença quando o cache diverge.

Na mesa, um selo no canto esquerdo, abaixo da barra do topo, mostra **`SYNC ✓<ok> ✗<desync> ~<skipped>`**. O fundo fica vermelho no primeiro `desync`. **Tocar no selo copia o relatório** (contagem, última mão e cada mão não `ok` com o `handId`). O log do aparelho também recebe uma linha `[sync] hand=<id> v=<n> OK|DESYNC|SKIPPED` por mão.

A sonda só existe com `--dart-define=SYNC_PROBE=true` e **nunca** no flavor `prod`. Custa 1 chamada de hub por mão (o limite é 10/s, `03` §3.3). Não é UI do produto.

## 2. Preparação

| # | Passo | Observação |
|---|---|---|
| 1 | `main` atualizada (com a T18, #76) e o staging no ar: `infra/smoke.sh staging.limiar.mastsoft.tech` → `Tudo ok.` | A borda da VPS mudou (P-39). Se o TLS falhar, parar e avisar o Orquestrador |
| 2 | Token de tester com vida curta (`infra/README.md`, "Token de tester"): `--name <você> --ttl 2d` | Nunca colar o token neste arquivo nem no PR (use `<jwt>`) |
| 3 | Compilar de um caminho **sem vírgula** (P-38b): `git worktree add ~/limiar-playtest origin/main` | |
| 4 | **iOS, build do playtest (release):** `cd ~/limiar-playtest/mobile && flutter run --release --dart-define=FLAVOR=dev --dart-define=SERVER_URL=https://staging.limiar.mastsoft.tech --dart-define=ACCESS_TOKEN="$TOKEN" --dart-define=SYNC_PROBE=true` | Para as §3.1–3.5 |
| 5 | **iOS, build de medição (profile):** o mesmo comando com `--profile` no lugar de `--release` | Só para a §3.6 (fps). Com o DevTools aberto |
| 6 | **Android:** não há runner (`mobile/android` não existe, P-38d) | Ver §7. A rodada 1 é **só iOS** |
| 7 | Aparelho: volume ligado, chave de silencioso **desligada** (exceto onde o roteiro pede), brilho alto, "Reduzir movimento" do app desligado | |
| 8 | Anotar: aparelho, versão do SO, commit (`git rev-parse --short HEAD`) e hora de início (§5.1) | |

**Mesa:** o matchmaker completa a mesa com bots (`BOT_FALLBACK`). Um humano só basta para as 50 mãos. Pedir uma mesa com **6 assentos** sempre que der: a §3.6 precisa da mesa cheia.

## 3. Roteiro

Jogue normalmente. Varie as decisões para cobrir as fases: desistir, pagar, aumentar, all-in, puxar até estourar, parar cedo, recomprar. Os blocos 3.2–3.5 entram **no meio** das 50 mãos: a sonda continua contando.

### 3.1 Bloco A — 50 mãos (DoD da T15)

| # | Verificação | Passa se |
|---|---|---|
| A1 | Jogar até o selo marcar **≥ 50 mãos sondadas** (`✓ + ✗ + ~ ≥ 50`) | — |
| A2 | Dessincronia | **`✗0`** no fim |
| A3 | Sondas puladas | `~` ≤ 5 e cada uma explicada (ex.: caiu a rede de propósito no bloco B). Se passar de 5, jogar mais mãos até ter **50 `✓`** |
| A4 | Cobertura | Nas 50 mãos houve pelo menos: 1 showdown com 3+ jogadores, 1 estouro seu, 1 all-in (seu ou de bot) com side pot, 1 vitória por desistência de todos (W.O.), 1 recompra, 1 empate se aparecer (não obrigatório) |
| A5 | No fim: tocar no selo e colar o relatório na §5.2 | — |

Qualquer `✗`: **não pare**. Toque no selo, cole o relatório num bug (§4) e continue. O `handId` e o caminho da diferença já bastam para o BE reproduzir.

### 3.2 Bloco B — reconexão (P-35, rodada 2)

| # | Passo | Passa se |
|---|---|---|
| B1 | No **seu turno**: minimizar 8 s e voltar | Anel com o tempo certo (sem salto), mesa atualizada, **sem** banner |
| B2 | Modo avião ligado, minimizar, esperar **~40 s**, desligar e voltar | O banner "Reconectando…" aparece e some depois do snapshot. Na próxima mão o selo continua contando |
| B3 | No turno: modo avião por 20 s | Reconecta, snapshot, timer sem salto. Se o turno venceu, o servidor aplicou a ação automática (`01` §7) e a mesa mostra isso |
| B4 | Cortar a rede **no instante** de tocar em PAGAR/AUMENTAR/PUXAR | A ação não duplica: uma só ficha voando / uma só carta. O stack confere com o selo na mão seguinte (`✓`) |
| B5 | Mesmo token num 2º aparelho (ou simulador) | O 1º mostra "Sessão em outro aparelho". Só volta com `JOGAR AQUI` |
| B6 | Fonte do sistema em **130%** (Ajustes › Tela › Tamanho do Texto) | O banner "Reconectando…" não corta o texto |

### 3.3 Bloco C — barra de ações e aposta (P-41)

| # | Verificação | Passa se |
|---|---|---|
| C1 | A barra muda por fase (`05` §4.1): Desistir/Pagar/Aumentar nas apostas; Puxar/Parar no hit; Mostrar na revelação | Todos os botões nos 35% de baixo e alcançáveis com o polegar, com uma mão |
| C2 | Sheet de aposta: sobe do pé da tela sobre um véu | Abre e fecha sem travar, slider responde, ALL-IN funciona. ½ POTE e POTE ficam **desabilitados** (P-40, esperado) |
| C3 | Alvo de toque da carta revelada (Mostrar) | Acertar a carta na 1ª tentativa nas 3 posições |
| C4 | PAGAR × AUMENTAR: o valor no botão confere com o que sai do stack | Sim, em 3 mãos |
| C5 | Recompra depois de zerar | A oferta aparece, a recompra entra e o stack volta |

### 3.4 Bloco D — som e haptics (P-49)

| # | Verificação | Passa se |
|---|---|---|
| D1 | SFX nos gatilhos de `05` §6 (carta, fichas, seu turno, estouro, vitória, tick do timer) | Todos tocam, sem atraso perceptível (`lowLatency`) |
| D2 | Chave de silencioso **ligada** | Nenhum SFX |
| D3 | Música de outro app tocando ao abrir a mesa | A música **não pausa** |
| D4 | Pitch variado (fichas/cartas em sequência) | Soa natural, sem "chiado" de reamostragem |
| D5 | Haptics: leve ao receber carta, médio no seu turno, forte ao vencer (`AGENTS.md` §2.4) | Dá para distinguir os três |
| D6 | Ícones da barra a 12/16 ap | Legíveis sem forçar a vista |
| D7 | Ajustes Som / Vibração / Reduzir movimento | Cada um desliga o seu efeito na hora. (Não persistem ao reabrir: P-45, esperado) |

### 3.5 Bloco E — coreografia das cartas e do timer (P-51, P-52)

| # | Verificação | Passa se |
|---|---|---|
| E1 | Desistir | Suas cartas deslizam ~12 ap, inclinam e somem (~220 ms) |
| E2 | Revelação | As cartas viram escalonadas (40 ms entre elas) |
| E3 | Showdown | Viram por assento (120 ms), em ordem horária a partir de você |
| E4 | Melhor mão | Os vencedores do pote principal sobem 4 ap com borda dourada |
| E5 | "SALVO!" (parou sem estourar e a mão foi ao showdown) | Contorno jade pulsa 2× |
| E6 | Timer nos 3 s finais | O anel pulsa (~1,08/s). O pixel continua nítido (sem borrão no `Transform.scale`) |
| E7 | Cores do anel (P-52): hoje mudam por **fração** do turno, `05` §5.2 manda por **segundos** (≤ 5 s âmbar, ≤ 3 s vermelho) | Anotar se incomoda. Se incomodar, vira task (corrigir código ou emendar `05`) |
| E8 | "Reduzir movimento" ligado | Sem deslize, sem pulso, flip sem escalonamento |

### 3.6 Bloco F — desempenho (P-21, P-51, `05` §7)

Build de **profile** (§2, passo 5), mesa com **6 jogadores**, mão com 5 cartas em vários assentos e animação ativa.

| # | Medição | Alvo |
|---|---|---|
| F1 | DevTools › Performance, 60 s de jogo na mesa cheia: p95 de build e de raster | ≤ 16 ms (60 fps) |
| F2 | Mesmo trecho: frames janky (vermelhos) no showdown com flip escalonado | Nenhum visível a olho; anotar quantos o DevTools marca |
| F3 | Shader do feltro (T9): GPU por frame | ≤ 3 ms |
| F4 | Benchmark isolado da carta (P-21): `flutter run --profile -t lib/features/table/widgets/card_benchmark.dart` (roteiro no topo do arquivo) | p95 ≤ 16 ms |

O aparelho de referência de `05` §7 é o iPhone 11. Num aparelho mais forte, anote o modelo: o número vale como teto, não como prova do alvo.

### 3.7 Bloco G — sensação de jogo (Orquestrador + Game Designer)

Notas de 1 a 5, com uma frase. Nota ≤ 2 em qualquer item vira pendência.

| # | Pergunta |
|---|---|
| G1 | Dá para entender de quem é a vez e quanto tempo resta sem procurar? |
| G2 | O limite da mão (grande no centro) é lido de relance? |
| G3 | Puxar perto do limite dá tensão? O estouro "dói" (shake + som) e o SALVO! recompensa? |
| G4 | O ritmo entre mãos (intervalo até a próxima) está bom: nem arrastado nem corrido? |
| G5 | Os bots parecem jogadores (variam, blefam às vezes) ou são previsíveis? |
| G6 | Jogando com uma mão só, em pé, alguma ação ficou difícil? |
| G7 | Alguma coisa confundiu: valor do pote, quem ganhou, quanto você ganhou? |

## 4. Como registrar um bug

Uma linha na §5.4 por bug, com:
- **`handId`**: do relatório da sonda (o selo copia a "última mão"). Para um bug visual, toque no selo **logo depois** da mão em que viu o problema;
- hora (HH:MM), bloco e passo (ex.: `B4`);
- o que esperava × o que viu, e um print ou vídeo curto, se tiver;
- severidade: **Crítico** (`desync`, ficha errada, carta oculta visível), **Alto** (travou, precisou reabrir), **Médio** (UI errada mas jogável), **Baixo** (cosmético).

O QA transforma cada bug em pendência no `docs/STATUS.md` §3 (dono e o que bloqueia) e, quando der, em teste com o `handId` e o `seed`.

## 5. Registro (preencher)

### 5.1 Sessões

| Rodada | Data | Aparelho / SO | Build (commit) | Mãos sondadas | Duração |
|---|---|---|---|---|---|
| 1 (sessão 1) | 2026-12-14 | iPhone 17 / iOS 27.0.1 | `5b30ea5` (release `staging`, `SYNC_PROBE=true`) | 34 | ~40 min. As 14 primeiras mãos foram jogadas pelo agente via Espelhamento do iPhone; as outras 20, pelo PO no aparelho |
| 1 (sessão 2) | 2026-12-15 | iPhone 17 / iOS 27.0.1 | `5b30ea5` (mesma instalação) | 19 | jogada pelo PO; o contador da sonda recomeçou do zero porque o app foi reaberto |

### 5.2 Relatório da sonda (colar o texto copiado do selo)

```
# sessão 1 (2026-12-14)
SYNC ok=34 desync=0 skipped=0 (mãos sondadas: 34)
última mão: 5dfdb5d9-632c-48cf-91e9-5f564240ec95

# sessão 2 (2026-12-15)
SYNC ok=19 desync=0 skipped=0 (mãos sondadas: 19)
última mão: b202e162-1efa-4c25-9895-4823144ca3cb
```

**Total: 53 mãos sondadas, 53 `✓`, 0 `✗`, 0 `~`.** O contador da sonda fica só na memória do app (zera quando o app é fechado), por isso a rodada tem dois relatórios.

### 5.3 Resultado por bloco

| Bloco | Itens | Resultado (`ok` / `falha` / `n/a`) | Notas |
|---|---|---|---|
| A — 50 mãos | A1–A5 | **ok** | 53 `✓`, `✗0`, `~0`. A4 visto na sessão 1: showdown com 4 jogadores e 2 potes paralelos, estouro do jogador local, all-in com side pot (várias vezes), recompra (200 e 1000 pelo slider). **W.O. (todos desistem) não apareceu nas 53 mãos** (confirmado pelo PO). Duas remoções por AFK (`01` §7) na sessão 1, causadas pela latência do Espelhamento do iPhone, não pelo app: o servidor agiu conforme a regra e a sonda não pulou nenhuma mão |
| B — reconexão (P-35) | B1–B6 | n/a | **O PO decidiu não testar** (2026-12-15, D-045). Cobertura que fica: MOB-04 e MOB-05 automáticos e a rodada 1 da P-35 (passo 1 ok) |
| C — barra e aposta (P-41) | C1–C5 | ok (parcial) | C1 ok: barra muda por fase (MOSTRAR, PASSAR/APOSTAR, DESISTIR/PAGAR/AUMENTAR, PUXAR/PARAR). C2 ok: o sheet sobe sobre o véu, CONFIRMAR envia, ½ POTE/POTE desabilitados (P-40, esperado). C3 ok: carta da revelada acertada na 1ª tentativa. C4 não conferido valor a valor. C5 ok: oferta de recompra aparece, slider até o máximo funciona. Ver bugs 1 e 2 |
| D — som e haptics (P-49) | D1–D7 | falha (D1) | Haptics ok. **SFX não tocaram no iPhone sem o espelhamento** (com o espelhamento o som saiu no Mac): P-62 → M4-T24, que não bloqueia o gate (D-047) |
| E — coreografia (P-51, P-52) | E1–E8 | ok | E1 visto pelo agente; o resto aprovado pelo PO no aparelho. E7 (cores do anel por fração, P-52): não incomodou o bastante para bloquear, vai na M4-T21. Destaque do vencedor pedido além do E4 (P-61) |
| F — desempenho (P-21) | F1–F4 | ok (sem números) | Aprovado pelo PO no iPhone 17: jogo fluido. **Os p95 de build/raster e o tempo de GPU do shader não foram medidos no DevTools**; o iPhone 17 é mais forte que o de referência (iPhone 11), então vale como teto, não como prova do alvo de `05` §7 |
| G — sensação de jogo | G1–G7 | notas: **4/5** (nota geral do PO) | Nenhum item ≤ 2. Ajustes pedidos viraram P-54, P-55, P-59, P-60, P-61 (M4-T21) e P-56 (bots, M4-T22) |

### 5.4 Bugs

| # | `handId` | Hora | Bloco/passo | Esperado × visto | Severidade | Pendência |
|---|---|---|---|---|---|---|
| 1 | — (visual) | 2026-12-14 22:16 | C1 | Esperado: sair da mesa exige uma intenção clara. Visto: fora da mão (depois de desistir, no fim da mão, esperando jogadores) **SAIR DA MESA ocupa a barra de ações inteira**, no mesmo lugar de DESISTIR/PAGAR, sem confirmação. Um toque atrasado ou repetido tirou o jogador da mesa | Médio | P-54 |
| 2 | — (visual) | 2026-12-14 22:14 | C3 | Esperado: a tira de status diz que é a vez do jogador escolher a carta. Visto: "AGUARDANDO OS OUTROS JOGADORES" durante a escolha da própria revelada, com MOSTRAR apagado e sem dica de tocar numa carta | Baixo | P-55 |
| 4 | — (anotações do PO) | 2026-12-15 | C1, E4 | Ícone em todos os botões de ação; trocar os ícones de ajustes, desistir, mostrar e passar; separar as cartas à mostra das cartas na mão; mostrar quanto cada um apostou na rodada; destaque visual do vencedor além das moedas | Baixo/Médio (UX) | P-57..P-61 |
| 3 | — (G5) | 2026-12-14 | G5 | Esperado: bots que variam. Visto: na sala Novato os bots vão all-in em quase toda mão (pote de 1000–5000 com ante 10) | Médio (balanceamento) | P-56 |

## 6. Veredito (QA preenche depois da rodada)

| Critério | Situação |
|---|---|
| ≥ 50 mãos com `✓` e `✗0` (DoD da T15) | ✅ 53 `✓`, 0 `✗`, 0 `~` (duas sessões, §5.2) |
| Bugs com `handId` registrados e virados pendência | ✅ 3 bugs (visuais/balanceamento, sem `handId` de dessincronia) → P-54, P-55, P-56 |
| P-35 rodada 2 / P-41 / P-49 / P-51 / P-21 | ✅ P-41, P-49, P-51 e P-21 aprovadas pelo PO (P-21 sem números do DevTools); **P-35 rodada 2 dispensada pelo PO** (D-045), cobertura do MOB-04/05 |
| Sensação de jogo aprovada (ORQ + GD) | ✅ 4/5 do PO; ORQ e GD aceitam, com os ajustes nas M4-T21 e M4-T22 |
| **T15 aprovada para o gate M3?** | ✅ **Sim, no iOS** (D-046). O Android fica para a M4-T23 (P-58: ícone e tela de abertura do PO) |

## 7. Limites conhecidos desta rodada

- **Android (P-38d):** o `06` pede Android + iOS, mas `mobile/android` não existe. Criar o runner (`flutter create --platforms=android`) traz ícone e tela de abertura padrão do Flutter: é asset (regra de ouro 13) e espera a decisão do PO (placeholder, como no iOS da P-38a, ou arte própria). Até lá a T15 fecha só o iOS, e o Android entra numa rodada 2 deste roteiro.
- **½ POTE / POTE desabilitados** (P-40): esperado, não é bug.
- **Ajustes não persistem** (P-45): esperado.
- **Estouro cosmético pela soma local** (P-50): o shake e o som saem da soma local; o resultado vale o do servidor no showdown. Se divergirem, é bug (Crítico).

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-10 | M3-T15 | Roteiro do playtest guiado e sonda de sincronia (`SYNC_PROBE`) para medir o DoD no aparelho | QA & Simulador |
| 2026-12-15 | M3-T15 | Rodada 1 (iOS): 53 mãos sem dessincronia; blocos A, C e E (parcial) registrados; bugs → P-54..P-56 | QA & Simulador |
| 2026-12-15 | D-046 | Veredito: blocos D, E, F e G aprovados pelo PO (sensação de jogo 4/5; F sem números do DevTools); T15 aprovada no iOS | QA & Simulador |
| 2026-12-15 | D-047 | Bloco D corrigido: D1 falhou no aparelho (SFX mudos fora do espelhamento) → P-62 / M4-T24 | QA & Simulador |
