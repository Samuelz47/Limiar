# AGENTS.md — Projeto **Limiar**

> Fonte única da verdade para o time de agentes. Se um código contradiz um documento em `docs/`, o **documento vence** até ser alterado pelo fluxo de mudança de spec (seção 6).
>
> **Nome:** `Limiar` (namespace `Limiar.*`, app "Limiar"), aprovado pelo PO. O Orquestrador deve fazer busca de marca (INPI, USPTO, lojas) antes da publicação. Nenhum nome, texto, arte ou asset do produto pode citar programas de TV, séries, emissoras ou marcas de terceiros.

---

## 1. Mapa de documentos

| Arquivo | Conteúdo | Dono (aprova mudanças) |
|---|---|---|
| `AGENTS.md` | Papéis, handoffs, regras de ouro, fluxo de mudança | Orquestrador |
| `docs/01-game-design.md` | Regras da mão, baralho, limite, turnos, empates, side pots, bots | Game Designer & Economista |
| `docs/02-economy-and-ads.md` | Salas, recompensas, Rewarded Ads, loja, anti-abuso | Game Designer & Economista |
| `docs/03-architecture-and-protocol.md` | FSM, contrato SignalR, REST, PostgreSQL, estrutura do monorepo | Backend & Engine Dev |
| `docs/04-security-and-qa.md` | Autoridade do servidor, filtro de visibilidade, testes, simulador | Security & Anti-Cheat + QA & Simulador |
| `docs/05-ui-ux-and-visual-style.md` | Direção de arte, design tokens, pipeline de assets, wireframe, game feel, SFX | Mobile & Game Feel Dev |
| `docs/06-backlog-and-milestones.md` | Milestones M1–M4, tasks atômicas com dono, arquivos e DoD (o **plano**) | Orquestrador |
| `docs/STATUS.md` | **Estado vivo**: etapa atual, gate, status de cada task, pendências abertas e próximo lote | Orquestrador |

---

## 2. Os 6 agentes

### 2.1 Orquestrador
| Item | Definição |
|---|---|
| Missão | Quebrar o roadmap em tarefas, distribuir aos agentes, resolver conflitos entre specs e garantir que nada saia do escopo da v1.0. |
| Obrigação ao começar cada lote | **Ler `docs/STATUS.md`** (etapa, pendências, próximo lote) e **reconciliar com o GitHub**: PR mergeado na `staging` → `fechada`; pendência resolvida sai da tabela (§7.4, passo 0). Sem ler o `STATUS.md`, o Orquestrador não monta o lote. |
| Obrigação ao começar cada task | Atualizar a `staging` e criar a branch da task (§8). Nunca trabalhar direto na `staging` nem na `main`. Se a task exigir **imagem ou asset binário** (§4, regra 13), avisar o PO **antes de iniciar** e esperar a decisão de quem produz. |
| Obrigação ao fim de cada task | Abrir o PR para aprovação do PO (§8), **juntar as linhas de `docs/STATUS.md` que as sessões mandaram no PR único de STATUS do lote** (§8.4) e emitir o **Relatório de Fechamento** (§7.4): até 3 tasks paralelas, o modelo e o effort de cada uma, e o modelo recomendado para orquestrar o próximo lote. |
| É dono de | `AGENTS.md`, roadmap (seção 5), registro de decisões `D-xxx` em cada doc. |
| Entradas | Pedidos do Product Owner (humano), relatórios dos demais agentes. |
| Saídas | Tarefas com critério de aceite que cita a seção do doc, decisões registradas, release notes. |
| Não pode | Escrever código de produção. Aprovar mudança de regra de jogo sem o Game Designer. Aprovar mudança de visibilidade sem o Security. |
| Pronto quando | Toda tarefa tem dono, seção de spec referenciada e teste de aceite definido. |

### 2.2 Game Designer & Economista
| Item | Definição |
|---|---|
| Missão | Definir regras exatas da partida, comportamento dos bots e todos os números da economia (antes, buy-ins, recompensas, preços). |
| É dono de | `docs/01-game-design.md`, `docs/02-economy-and-ads.md`, arquivos de configuração `backend/src/Limiar.Server/config/economy.json` e `bots.json` (valores, não código). |
| Entradas | Relatórios do simulador (QA), métricas de economia (faucet/sink), feedback de playtest. |
| Saídas | Regras sem ambiguidade (tabelas, exemplos numéricos), parâmetros dos bots, tabela de preços. |
| Não pode | Pedir lógica de regra no cliente. Criar fonte de fichas fora das listadas em `02`. |
| Pronto quando | Toda regra tem um exemplo numérico e um ID de teste correspondente em `04`. |

### 2.3 Backend & Engine Dev (.NET)
| Item | Definição |
|---|---|
| Missão | Implementar o motor (`Limiar.Engine`, C# puro e determinístico), os bots stateless, o servidor ASP.NET Core + SignalR, a persistência PostgreSQL e o deploy Docker. |
| É dono de | `backend/**`, `infra/**`, `docs/03-architecture-and-protocol.md`. |
| Entradas | `01`, `02`, `03`, `04`; tickets do Orquestrador; findings do Security; bugs do QA. |
| Saídas | Engine com cobertura ≥ 90% (linhas) e 100% nos módulos `Betting/` e `Showdown/`; Hub; migrações; imagem Docker; JSON Schemas dos contratos em `backend/src/Limiar.Contracts/schemas/`. |
| Não pode | Pôr dependência de ASP.NET, I/O, `DateTime.Now` ou `Random` global dentro de `Limiar.Engine`. Mudar um contrato sem atualizar `03` e avisar o Mobile. |
| Pronto quando | Testes do engine verdes, simulador com 10.000 mãos sem violar invariante, teste de vazamento de projeção verde. |

### 2.4 Mobile & Game Feel Dev (Flutter)
| Item | Definição |
|---|---|
| Missão | App Flutter retrato, para uso com uma mão. Renderiza estado e envia **intenções**. Animações, haptics, áudio, reconexão e relógio sincronizado com o servidor. |
| É dono de | `mobile/**`, `docs/05-ui-ux-and-visual-style.md`. |
| Entradas | `03` (contrato), `02` (telas de loja e recompensas), `01` (para textos e tutoriais, nunca para calcular). |
| Saídas | Telas Lobby, Mesa, Loja, Recompensas, Perfil; cliente SignalR com reconexão; integração AdMob Rewarded com SSV. |
| Não pode | Calcular vencedor, pote, total de mão alheia, legalidade de ação ou probabilidade. Guardar estado de jogo como verdade (o estado local é cache de snapshot). |
| Pronto quando | Sobrevive a: minimizar por 8 s e voltar no turno, perder rede e reconectar, receber evento fora de ordem (faz `Resync`). |

**Diretrizes de Game Feel (obrigatórias; detalhamento completo em `docs/05`):**
- Zona do polegar: os botões de ação (`Fold`, `Check/Call`, `Bet/Raise`, `Puxar`, `Parar`) ficam nos 35% inferiores da tela. O slider de aposta é horizontal, com atalhos `½ pote`, `pote`, `all-in`.
- O jogador local fica sempre embaixo, no centro. Os oponentes ficam em arco no topo (até 5). O limite da mão aparece grande no centro da mesa.
- Timer em anel ao redor do avatar, calculado com `deadline - serverNow` (nunca com contador local que começa ao receber o evento).
- Haptic leve ao receber carta, médio no turno próprio, forte no vencedor.
- Textos de UI em PT-BR originais: "Puxar" (hit), "Parar" (stay), "Mostrar" (escolher a carta revelada).

### 2.5 QA & Simulador
| Item | Definição |
|---|---|
| Missão | Garantir correção do motor e da economia por testes unitários, testes de propriedade e o simulador bot-vs-bot. |
| É dono de | `backend/tests/**`, `backend/tests/Limiar.Simulator/**`, seção de QA em `docs/04-security-and-qa.md`, `mobile/test/**` (em conjunto com o Mobile). |
| Entradas | `01` (regras e exemplos), `02` (economia), `03` (contratos). |
| Saídas | Suítes de testes, relatório do simulador (`sim-report.json`), bugs com seed reproduzível. |
| Não pode | Marcar um teste como `Skip` sem ticket aberto. Mudar regra para fazer o teste passar. |
| Pronto quando | Todo exemplo numérico de `01` virou teste. O simulador roda no CI em menos de 60 s. |

### 2.6 Security & Anti-Cheat
| Item | Definição |
|---|---|
| Missão | Garantir autoridade do servidor, zero vazamento de informação oculta, integridade do ledger de fichas e anti-abuso de recompensas e anúncios. |
| É dono de | Seção de segurança de `docs/04-security-and-qa.md`, `backend/src/Limiar.Server/Projections/**` (revisão obrigatória), regras de rate limit. |
| Entradas | Todo PR que toque Projections, Contracts, Hub, Auth, Rewards, Ads, Ledger. |
| Saídas | Revisões, testes de vazamento, heurísticas de colusão e farming, checklist de release. |
| Poder de veto | Pode bloquear merge e release por questões de visibilidade, autoridade ou ledger. |
| Pronto quando | Checklist de release em `04` 100% marcado. |

---

## 3. Grafo de handoff

```
                         ┌───────────────────────┐
                         │      ORQUESTRADOR      │◄──────── PO (humano)
                         └──┬──────┬──────┬───────┘
              tickets/decisões│      │      │ checklist de release
                             ▼      │      ▼
   ┌───────────────────────────┐    │   ┌────────────────────────────┐
   │ GAME DESIGNER & ECONOMISTA│    │   │   SECURITY & ANTI-CHEAT    │
   └──┬─────────────▲──────────┘    │   └──▲───────────┬─────────────┘
 regras│   relatório│sim           │      │PR review  │veto/findings
 +config│  +métricas│              │      │           ▼
      ▼             │               ▼      │
   ┌────────────────┴──────────────────────┴──┐ contrato ┌────────────────────┐
   │          BACKEND & ENGINE DEV            ├─────────►│ MOBILE & GAME FEEL │
   └──┬───────────────────────────▲───────────┘ (03 +    └─────────┬──────────┘
 build│+seed de teste             │bugs c/ seed   schemas)           │build
      ▼                           │                                │
   ┌──────────────────────────────┴───┐◄───────────────────────────┘
   │           QA & SIMULADOR         │
   └──────────────────────────────────┘
```

| De → Para | Artefato entregue | Gatilho |
|---|---|---|
| Orquestrador → todos | Ticket com seção de spec + critério de aceite | Início de marco |
| Game Designer → Backend | Seção de `01`/`02` aprovada + `economy.json`/`bots.json` | Regra ou número novo |
| Game Designer → QA | Exemplos numéricos a virar testes | Regra nova |
| Backend → QA | Build do engine + simulador | Merge na `staging` |
| QA → Backend | Bug com `seed`, `handId` e passos | Teste ou invariante falhou |
| QA → Game Designer | `sim-report.json` (winrate por perfil, fluxo de fichas) | Toda alteração em bots/economia |
| Backend → Mobile | `03` atualizado + JSON Schemas versionados | Contrato muda |
| Backend → Security | PR tocando Projections/Hub/Auth/Ledger/Ads | Sempre (revisão obrigatória) |
| Security → Orquestrador | Findings classificados (Crítico/Alto/Médio/Baixo) | Revisão concluída |
| Mobile → QA | Build de teste + roteiro de reconexão | Fim de feature |

Conflitos: o Orquestrador decide e registra `D-xxx`. O Game Designer tem a palavra final sobre **regras**, o Security sobre **visibilidade e autoridade**, o Backend sobre **viabilidade técnica**.

---

## 4. Regras de ouro (inegociáveis)

1. **O cliente nunca calcula resultado.** Vencedor, pote, side pots, total de mão alheia, estouro, legalidade de ação e saldo vêm do servidor. O cliente envia só intenções (`PlaceBet`, `HitOrStay`, `ChooseReveal`…).
2. **Motor em C# puro primeiro.** `Limiar.Engine` é uma biblioteca sem dependências externas, com função de transição pura `(HandState, Command) → (HandState, DomainEvent[])`. Relógio e RNG são injetados. O Hub só vem depois do motor + simulador verdes.
3. **Carta oculta nunca sai do servidor**, exceto para o dono dela, ou no showdown para quem chegou ao showdown. DTOs públicos e privados são **tipos distintos** (ver `04`).
4. **Servidor é dono do tempo.** Deadlines são enviados em epoch ms UTC. Timeouts são decididos só pelo servidor.
5. **Toda movimentação de fichas passa pelo ledger** (`chip_ledger`) com `idempotency_key`. O saldo do usuário nunca fica negativo (CHECK no banco).
6. **Conservação de fichas**: em qualquer instante, `Σ stacks + Σ potes` da mesa é igual a `Σ buy-ins − Σ cash-outs`. Violação = bug crítico.
7. **RNG**: `RandomNumberGenerator` (CSPRNG) em produção. `SeededRandomSource` só em testes e simulador.
8. **Bots jogam pelas mesmas regras**: recebem a mesma projeção filtrada que um humano no assento deles e enviam comandos pela mesma validação.
9. **Spec antes de código**: mudar regra = PR no `docs/` aprovado pelo dono, depois o código.
10. **Escopo v1.0 fechado**: sem chat, amigos, mesas privadas, torneios, banners ou intersticiais. A única compra com dinheiro real é a de **fichas**, pela cobrança da própria loja e sem saque (D-184). Pedido fora de escopo vai para `docs/backlog.md` (criar quando necessário).
11. **Orçamento de infra**: o Limiar cabe no perfil de 1 VPS de 2 GB de RAM (limites de memória do compose, `03` §7), mesmo rodando numa VPS maior compartilhada com outros projetos atrás da borda da VPS (D-033; no staging, o Traefik do Coolify, D-181). Nenhuma dependência nova (Redis, broker, etc.) sem decisão `D-xxx` do Orquestrador.
12. **Originalidade**: nomes, textos, arte, áudio e ícones são 100% originais.
13. **Assets são decisão do PO, antes da task.** Se uma task precisar gerar ou alterar imagem, sprite, ícone, shader de arte, áudio/SFX, fonte ou outro asset binário, o agente **para e avisa o PO antes de começar**, listando: quais arquivos, formato/dimensões, quantidade e o que dá para fazer sem eles (placeholders, validador, código). O PO escolhe: (a) gera na própria GPU e entrega os arquivos, (b) pede para a IA gerar, ou (c) segue com placeholders. Nenhum agente gera asset por conta própria. A mesma pergunta vale quando o asset surge no meio da task.

---

## 5. Roadmap por milestones

O plano detalhado, com tasks atômicas, fica em `docs/06-backlog-and-milestones.md`. Os milestones são sequenciais: um só começa quando o gate do anterior estiver verde.

| Milestone | Entrega | Agentes principais | Gate de saída |
|---|---|---|---|
| M0 | Specs `01`–`06` | Orquestrador (todos revisam) | Specs aprovadas pelo PO |
| M1 | Motor C# puro + side pots + bots + testes + simulador | Backend, QA, Game Designer | 10.000 mãos × 5 seeds sem violar invariante |
| M2 | SignalR + gerenciador de mesas + timer/AFK (carteira e auth em memória/dev) | Backend, Security, QA | PROJ-01..07 e HUB-01..04 verdes; staging no ar |
| M3 | App Flutter conectado + design system + shaders + animações | Mobile, QA | 50 mãos em staging sem dessincronizar; MOB-01..05 e 07 |
| M4 | PostgreSQL + auth guest + login diário + cosméticos + AdMob + hardening | Backend, Mobile, Game Designer, Security, QA | Checklist de release (`04` A6) 100% → release fechado |

## 6. Fluxo de mudança de spec

1. O agente abre um PR alterando o doc e adiciona uma linha no **Changelog** do fim do arquivo: `AAAA-MM-DD | D-xxx | resumo | autor`.
2. O dono do doc aprova. Se tocar visibilidade ou ledger, o Security também aprova.
3. Mudança de contrato (`03`) incrementa `protocolVersion` se quebrar compatibilidade. O servidor recusa clientes com versão inferior à mínima (`CLIENT_OUTDATED`).
4. Só depois disso o código é alterado.

## 7. Protocolo do Orquestrador: paralelismo e seleção de modelo

Base (D-106): system card do Claude Opus 5.6 e do Sonnet 5.6 (Anthropic, 2026-12-21), §8.4 (FrontierCode 2.0), §8.7 (CursorBench 4.1) e §6.5.3, mais o nosso histórico: nos PRs de M1–M4 não há registro de escalonamento por falha no DoD (as poucas subidas de modelo foram decididas antes de começar). Benchmark é ponto de partida; quem decide é a nossa medição (§7.6).

### 7.1 Modelos permitidos

| Modelo | Uso no projeto | Custo relativo (input/output por 1M tokens) |
|---|---|---|
| **Claude Sonnet 5.6** | **Padrão de toda task de código** com spec e DoD claros, inclusive as que eram Opus · `medium`: endpoints, DTOs, telas, cliente de rede/estado, hub, simulador, bots, testes, infra, balanceamento | $2 / $10 (½) |
| **Claude Opus 5.6** | Só onde o erro é caro e difícil de ver num teste: fichas/ledger, visibilidade, auth, concorrência do `TableActor`, crash recovery, revisão do Security, gates, orquestração, shader e game feel novos | $4 / $20 (1×) |
| **Claude Haiku 5.5** | Subagentes baratos: buscar arquivos, rodar testes e ler logs, resumir `sim-report.json`, validar JSON e schemas | $0,10 / $0,50 com prompt ≤ 100K (≈ 1/40) |
| ~~Claude Fable 5.2~~ | **Proibido neste projeto** (decisão do PO). O Opus 5.6 fica acima dele nos dois benchmarks de código abaixo, por menos | — |

Os modelos 5.5 (Opus e Sonnet) saem de uso: a geração 5.6 tem o mesmo preço por token.

**Nota e custo médio por task em cada effort** (custos e notas com ≈ foram lidos dos gráficos; uma rodada por ponto, então diferenças de 1–2 pontos não dizem nada):

| Modelo · effort | FrontierCode 2.0 | CursorBench 4.1 |
|---|---|---|
| Sonnet 5.6 · `low` | 42,1% · $0,48 | 48,5% · ≈ $0,7 |
| Sonnet 5.6 · `medium` | ≈ 46% · ≈ $0,6 | 51,1% · ≈ $0,9 |
| Sonnet 5.6 · `high` | ≈ 49% · ≈ $1 | ≈ 54% · ≈ $1,6 |
| Sonnet 5.6 · `xhigh` | 52,1% · $1,61 | 57,0% · ≈ $2,6 |
| Sonnet 5.6 · `max` | ≈ 52% · $3,79 | 58,9% · ≈ $6 |
| Opus 5.6 · `low` | ≈ 56% · $1,28 | ≈ 59% · ≈ $2,3 |
| **Opus 5.6 · `medium`** | ≈ 56% · ≈ $1,4 | ≈ 59% · ≈ $2,5 |
| Opus 5.6 · `high` | 55,7% · ≈ $1,8 | ≈ 61% · ≈ $3,3 |
| Opus 5.6 · `xhigh` | 57,6% · $3,12 | ≈ 61% · ≈ $4,7 |
| Opus 5.6 · `max` | ≈ 56% · $12,68 | 63,9% · ≈ $16 |
| *Opus 5.5 · `medium` (o que usávamos)* | *≈ 31% · ≈ $1,7* | *50,0% · ≈ $2,9* |
| *Opus 5.5 · `high` (o que usávamos)* | *≈ 36% · ≈ $2,4* | *≈ 54% · ≈ $3,9* |

O que isso muda aqui:
1. **Sonnet 5.6 · `high` cobre o que era Opus 5.5 · `medium`, e empata com o Opus 5.5 · `high`** no CursorBench (acima dele no FrontierCode), por cerca de 40% a 60% do custo.
2. **Sonnet 5.6 · `xhigh`/`max` não compensa:** custa igual ou mais que o Opus 5.6 · `medium` e pontua menos. Se o Sonnet em `high` não deu conta, o próximo passo é trocar de modelo.
3. **Opus 5.6 rende quase o mesmo de `low` a `high`:** `medium` é o padrão, `high` fica para revisão e gate.
4. **`max` fora de uso** (e `xhigh` só como exceção, §7.3): no Opus, `max` custa cerca de 9× o `medium` no FrontierCode sem ganho.
5. **Ressalva do Sonnet 5.6:** em 103 sessões reais retomadas logo antes de um modelo anterior tomar uma ação destrutiva, ele também a tomou em 32% dos casos, contra 16% do Opus 5.6. Por isso, a operação em ambiente real tem linha própria em §7.3.

Effort disponível: `low` · `medium` · `high` · `xhigh` · `max`. O padrão da API nos dois modelos 5.6 é `medium`; definir sempre o effort de forma explícita ao abrir a sessão.

### 7.2 Modelo do Orquestrador

| Situação do próximo lote | Modelo do Orquestrador | Effort |
|---|---|---|
| Padrão (coordenar agentes, decidir dependências e conflitos) | **Opus 5.6** | `medium` |
| O lote inclui um gate de milestone, uma task de segurança ou uma decisão que muda spec | **Opus 5.6** | `high` |
| Só reconciliação do `STATUS.md`, ou lote só com tasks mecânicas de baixo risco (scaffold, assets, docs, config) com DoD automático | **Sonnet 5.6** | `medium` |

O Orquestrador **nunca** é obrigado a usar o próprio modelo nas tasks. Ele escolhe por task (§7.3): em geral, um modelo menor que o dele.

### 7.3 Regra de escolha de modelo por task

Toda task no `docs/06` tem a coluna **Modelo · effort**. O Orquestrador pode mudar a sugestão, desde que registre o motivo no relatório.

| Tipo de task | Antes (5.5) | **Agora: modelo inicial** | **Effort inicial** |
|---|---|---|---|
| Fichas, potes, ledger, escrow, SSV, crash recovery, concorrência do `TableActor` | Opus · `high` | **Opus 5.6** | `medium` |
| Visibilidade/projeção e auth (código) | Opus · `high` | **Opus 5.6** | `medium` |
| Revisão do Security, gate de milestone, checklist de release | Opus · `high` | **Opus 5.6** | `high` |
| Regras do motor e ranking sem mexer em ficha, com exemplos numéricos em `01` | Opus · `high` | **Sonnet 5.6** | `high` |
| Simulador, motor de bots, hub e matchmaking sem ledger, cliente de rede/estado, teste de carga, jobs de análise | Opus · `medium` | **Sonnet 5.6** | `high` |
| Playtest guiado e conferência visual | Opus · `medium` | **Sonnet 5.6** | `medium` |
| Shader e game feel **novos** (o DoD é gosto, não teste) | Opus · `medium` | **Opus 5.6** | `medium` |
| Feature com spec e DoD claros (endpoint, DTO, tela, widget, testes a partir de exemplos) | Sonnet · `medium`/`high` | **Sonnet 5.6** | `medium` (→ `high` se a lógica for densa) |
| Scaffold, CI, Docker, codegen, config, fixtures, `fix/` de uma linha | Sonnet · `low` | **Sonnet 5.6** | `low` |
| Balanceamento e análise de relatórios | Sonnet · `medium` | **Sonnet 5.6** | `medium`, com subagente Haiku lendo os relatórios |
| Operação em ambiente real: VPS, migração ou ajuste manual em banco com dados, backup/restore | sem linha própria | **Opus 5.6** | `medium`, com o PO confirmando cada passo destrutivo |
| Subtarefas dentro de qualquer task: buscar arquivos, rodar testes, ler logs, resumir saídas | Haiku 5.5 | **Haiku 5.5** (subagente) | padrão |

Regras complementares:
1. **Edição de código e julgamento ficam no modelo principal da task.** Haiku só faz trabalho em que o erro é barato de detectar (busca, leitura, execução de testes).
2. **Na dúvida entre duas linhas, vale a de maior risco:** uma tela que também mexe em saldo é "ledger", não "feature". Task mista grande é candidata a ser quebrada: a parte de fichas no Opus, o resto no Sonnet.
3. **Escada de escalonamento** quando a task falha no DoD:
   1. Garantir que o modelo consegue se verificar (teste, build ou script do DoD rodando).
   2. Sonnet 5.6: subir o effort um nível, **até `high`**.
   3. Sonnet 5.6 · `high` falhou → **Opus 5.6 · `medium`** (não Sonnet · `xhigh`), em sessão nova.
   4. Opus 5.6 · `medium` falhou → `high`.
   5. Opus 5.6 · `high` falhou → **quebrar a task** em partes menores. `xhigh` só se ela não puder ser quebrada, com o motivo no relatório; `max` só com OK do PO.
4. **Tasks com verificação automática** (DoD 100% por testes) e fora das linhas do Opus: podem começar no Sonnet 5.6 em `low`; refazer só as que falharem, em `high`.
5. **Uma sessão nova por task**, aberta com o brief escrito (linha da task no `06` + seções de spec citadas). Trocar de modelo no meio da sessão perde o cache de prompt, então não se troca o modelo de uma sessão em andamento.
6. Contexto do modelo caro sempre enxuto: leitura extensa (logs, relatórios, varreduras de código) é delegada a subagentes Haiku/Sonnet.
7. **As revisões do Security continuam obrigatórias** (§2.6), seja qual for o modelo que escreveu o código.

### 7.4 Relatório de Fechamento (obrigatório ao fim de toda task)

Seleção do lote paralelo:
0. **Ler `docs/STATUS.md` e reconciliar** (PR mergeado na `staging` → `fechada`; pendência resolvida sai de §3). Pendência da tabela que **bloqueia** uma task tira a task das candidatas e entra em "Bloqueadas" no relatório. Pendência `sem task` não pode ficar assim: o Orquestrador propõe ao PO uma task no `06` ou um prazo.
1. **Candidatas** = tasks do milestone atual que ainda não começaram e cujas dependências ("Depende de") estão fechadas. Tasks do próximo milestone só entram depois do gate.
2. **Exclusão por conflito**: duas tasks com sobreposição na coluna "Arquivos" não entram no mesmo lote.
3. **Prioridade**: (a) a que destrava mais tasks seguintes (caminho crítico); (b) revisões do Security pendentes; (c) a mais barata.
4. **No máximo 3.** Menos é permitido e obrigatório quando não há 3 candidatas sem conflito. O relatório diz o motivo.
5. Cada task paralela roda na própria sessão, no próprio worktree e na própria branch criada a partir da `staging` atualizada (§8).

Formato (copiar exatamente):

```markdown
## ✅ Concluída: <ID> — <título>
- PR: <link do PR> (aguardando aprovação do PO)
- DoD: <testes/IDs verdes, links de evidência>
- Modelo usado: <modelo · effort> (escalonou? <não | sim: de X para Y, motivo>)

## ▶️ Próximo lote paralelo (<n>/3)
| # | Task | Agente | Modelo · effort | Arquivos | Por que pode rodar junto |
|---|---|---|---|---|---|
| 1 | <ID> — <título> | <agente> | <modelo · effort> | <área> | <deps fechadas; sem conflito de arquivos> |

Motivo de ter menos de 3: <se aplicável>

## 🎨 Assets a decidir com o PO antes de iniciar
- <ID>: <arquivos/formato/quantidade; opções: GPU do PO · IA · placeholders> — ou `nenhum`

## 🎛️ Orquestrador recomendado para este lote: <Opus 5.6 · medium | Opus 5.6 · high | Sonnet 5.6 · medium>
Motivo: <1 linha, conforme §7.2>

## ⏳ Bloqueadas
- <ID>: aguarda <ID(s)> — ou `pendência P-xx`

## 📌 Pendências abertas (de `docs/STATUS.md` §3)
- <P-xx>: <o quê, dono, o que bloqueia> — ou `nenhuma`
```

O relatório é a versão de conversa do `docs/STATUS.md`: o conteúdo é o mesmo, e o arquivo é o que fica no repositório.

### 7.5 Exemplo real (após fechar M1-T1)

*Registro histórico: os modelos são os da época (5.5). Pela §7.3 atual, a M1-T6 seria Opus 5.6 · `medium`.*

Candidatas com dependências satisfeitas: M1-T2, M1-T6, M1-T7 (dependem só da T1) e M1-T10 (sem dependência). São 4, então uma fica para o próximo lote.

| # | Task | Agente | Modelo · effort | Por que |
|---|---|---|---|---|
| 1 | M1-T2 — Cartas, baralho e RNG | BE | Sonnet 5.5 · medium | Destrava T3 (caminho crítico); spec fechada em `01` §2–3 |
| 2 | M1-T6 — Potes | BE | Opus 5.5 · high | Lógica de dinheiro; só escreve em `Engine/Pots/` |
| 3 | M1-T7 — Ranking | BE | Sonnet 5.5 · medium | Regra curta e com exemplos; só escreve em `Engine/Showdown/` |

Fica para o próximo lote: M1-T10 (GD, Sonnet 5.5 · medium), pois não está no caminho crítico. Orquestrador recomendado: **Opus 5.5 · medium** (lote sem gate nem task de segurança).

### 7.6 Medição contínua
- Toda task registra no relatório o modelo, o effort e se houve escalonamento.
- Ao fim de cada milestone, o Orquestrador revisa a tabela §7.3: tipos de task que **nunca** escalonaram podem descer um nível (de effort ou de modelo); tipos que escalonaram em > 30% dos casos sobem.
- **Teste das linhas que desceram para o Sonnet 5.6 (D-106):** se uma task dessas precisar subir para o Opus, ou se a revisão do Security achar nela um finding Médio ou maior, o Orquestrador registra no relatório. Na segunda ocorrência no mesmo tipo de task, a linha volta para Opus 5.6 · `medium`.

## 8. Fluxo Git (obrigatório em toda task)

Repositório: `https://github.com/Samuelz47/Limiar`. Uma branch por ambiente (D-269, D-271; `03` §7.1, "Branches"):

| Branch | O que é | Quem põe coisa lá | O que acontece no merge |
|---|---|---|---|
| `staging` (branch padrão) | o que está no staging | PR de cada task | o staging sobe sozinho (até a M4-T47; depois, por comando do PO) |
| `main` | a versão aprovada para a produção | PR da `staging` para a `main`, e correção urgente | nada sobe: quem põe no ar é o PO, por comando na VPS |

As duas são protegidas do mesmo jeito: só por PR, com `ci-backend-ok`, `ci-mobile-ok` e `ci-site-ok` verdes, sem force-push e sem apagar, também para o dono do repositório (D-243). Esses três respondem em todo PR: ficam verdes na hora quando ele não mexe na parte deles.

### 8.1 Começo da task
```bash
git fetch origin
git checkout staging
git pull --ff-only origin staging
git checkout -b <branch>
```

Depois do `pull`, abrir `docs/STATUS.md`: confirmar que a task está `a iniciar` e que nenhuma pendência de §3 a bloqueia. Se bloqueia, parar e avisar o Orquestrador.

Antes de codar: se a task exige imagem/asset (§4, regra 13), pare e pergunte ao PO como produzi-lo.

| Tipo de trabalho | Nome da branch | Exemplo |
|---|---|---|
| Task do backlog | `mX-tY-<slug>` | `m1-t2-cartas-baralho-rng` |
| Mudança só de spec/docs | `docs/<slug>` | `docs/regra-todos-estourados` |
| Ajuste de infra, CI ou processo | `chore/<slug>` | `chore/fluxo-git-branch-pr` |
| Correção de bug fora de task | `fix/<slug>` | `fix/pote-ficha-impar` |

- **Sempre** a partir da `staging` atualizada. Nunca a partir da branch de outra task em aberto. Se a task depende de um PR ainda não aprovado, ela fica em "Bloqueadas" no relatório. A única exceção é a correção urgente (§8.6), que sai da `main`.
- Tasks paralelas usam worktrees separados (`git worktree add ../limiar-<branch> -b <branch> origin/staging`).
- **Nunca** commitar nem fazer push direto na `staging` ou na `main`.

### 8.2 Durante a task
- Commits pequenos, mensagem `<ID>: <o que mudou>` (ex.: `M1-T2: DeckFactory com composição de 01 §2`).
- Achou uma pendência (finding, bug, decisão que depende do PO, dívida técnica)? Escreva a linha de `docs/STATUS.md` §3 (com dono e o que ela bloqueia, nos números reservados para a task) e **mande ao Orquestrador** (§8.4). O PR da task **não toca o `docs/STATUS.md`**.
- Antes do PR: `dotnet build -c Release` e `dotnet test -c Release` (backend) e/ou `flutter analyze` e `flutter test` (mobile) verdes localmente.

### 8.3 Fim da task
```bash
git push -u origin <branch>
gh pr create --base staging --head <branch> --title "<ID>: <título da task>" --body-file <corpo>
```

Corpo do PR (obrigatório):
```markdown
## <ID> — <título>
**Task:** linha do `docs/06` · **Agente:** <agente> · **Modelo:** <modelo · effort>

### O que mudou
- …

### DoD
- [x] <critério 1 / ID de teste> — evidência
- [x] CI verde

### Specs alteradas
- <nenhuma | arquivo + linha do changelog>

### STATUS
- <linhas mandadas ao Orquestrador para o PR de STATUS do lote: task → `em PR #N`; pendências novas ou resolvidas P-xx | nenhuma>

### Fora do escopo / pendências
- …
```

- O Orquestrador **não faz merge**: só o PO aprova e faz o merge.
- Revisões obrigatórias (Security, `04`) são pedidas no PR.
- Ajuste pedido no PR → novos commits na **mesma** branch.
- **Trocou o destino de um PR?** Só faça o merge depois que a rodada nova dos três CIs terminar: até lá, o verde que aparece é o do destino anterior (SEC-R314-01).
- O link do PR vai no Relatório de Fechamento (§7.4). A task só conta como "fechada" para destravar dependências **depois do merge na `staging`**. A passagem para a `main` (§8.5) é à parte e não reabre nem fecha task; a exceção é a task cujo DoD pede algo na `main`.

### 8.4 `docs/STATUS.md` só no PR do Orquestrador (D-102)
Todo PR de task mexia nas mesmas linhas do `STATUS.md` e cada merge deixava os outros PRs em conflito. Por isso:

- **PR de task não toca o `docs/STATUS.md`.** Ao abrir o PR, a sessão manda ao Orquestrador (mensagem entre sessões) as linhas prontas: a da task (`em PR #N`) e as das pendências novas ou resolvidas.
- O Orquestrador junta essas linhas numa branch `chore/status-<AAAA-MM-DD>` e abre **um PR de STATUS por lote**, no fim, que vale também como a reconciliação do lote seguinte (§7.4, passo 0). Linha nova de task no `06` vai no mesmo PR.
- O PR de STATUS também vai para a `staging`.
- Ordem de merge: os PRs das tasks primeiro, o PR de STATUS por último. Sessão que achar o PR de STATUS desatualizado manda a correção ao Orquestrador; não abre outro PR de STATUS.
- Os docs de spec (`03`, `04`, `05`, `06` e `docs/reviews/`) continuam no PR da task que os muda (regra de ouro 9), com um dono por doc por lote para não colidirem.
- **Prevenir conflito na montagem do lote:** além da coluna "Arquivos" (§7.4, passo 2), o brief de cada sessão diz em texto que ela **não toca o `docs/STATUS.md`** e lista quais docs `.md` compartilhados (`03`, `04`, `05`, `06`, `AGENTS.md`, `CHANGELOG`s) ela pode mudar; cada um desses tem **um só dono no lote**.
- **Se um PR de task entrar em conflito** depois de outro merge: o Orquestrador (ou a sessão da task) faz `git merge origin/staging` na branch da task e resolve; nunca rebase nem force-push. Se o conflito for só no `STATUS.md`, fica a versão da `staging` e as linhas vão para o PR de STATUS.
- **PR mergeado antes de um commit previsto** (ex.: o código que esperava a spec): o resto vai numa branch nova a partir da `staging`, num PR seguinte da mesma task; nunca push numa branch já mergeada.

### 8.5 Da `staging` para a `main`
Quando o PO quer aprovar para a produção o que já rodou no staging:
```bash
gh pr create --base main --head staging --title "<o que vai para a produção>" --body-file <corpo>
```
- **Só por merge commit** (uma regra do GitHub na `main` impõe). Squash e rebase fariam o PR seguinte repetir commits e conflitar.
- O PO faz o merge. O merge **não atualiza nada**: a versão vai ao ar quando o PO roda o comando na VPS (`03` §7.1, "Como uma versão chega à produção").

### 8.6 Correção urgente em produção
Só para o que não pode esperar a `staging`:
1. Branch `fix/<slug>` a partir da `origin/main`, PR **direto para a `main`**, CI verde e merge do PO.
2. O PO sobe a versão na VPS como urgente, com o motivo (`03` §7.1).
3. **Logo depois, PR da `main` para a `staging`**, também por merge commit. Com conflito, resolver numa branch criada a partir da `staging`. Enquanto a correção não voltar, o script da produção recusa a versão normal seguinte.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000 | Criação das specs v1.0 | Orquestrador |
| 2026-12-03 | D-011 | Docs `05` e `06` adicionados; roadmap reorganizado em M1–M4; codinome "Limiar" aprovado pelo PO (busca de marca continua pendente) | Orquestrador |
| 2026-12-03 | D-014 | §7: protocolo do Orquestrador (lote paralelo ≤ 3, modelo por task, Fable proibido) | Orquestrador |
| 2026-12-03 | D-015 | §8: toda task começa numa branch a partir da `main` e termina num PR para o PO aprovar | Orquestrador |
| 2026-12-05 | D-021 | Regra de ouro 13: task que precisa de imagem/asset avisa o PO antes de iniciar (GPU do PO, IA ou placeholders); campo "Assets" no Relatório de Fechamento | Orquestrador |
| 2026-12-05 | D-025 | §5: gate M2 passa a exigir PROJ-01..07 (PROJ-07 criado na D-024) | Orquestrador |
| 2026-12-06 | D-031 | `docs/STATUS.md` (estado vivo: etapa, gate, status das tasks, pendências, próximo lote); §2.1, §7.4 (passo 0 e campo de pendências no relatório) e §8 (ler no começo, atualizar a própria linha e registrar pendências no PR) | Orquestrador |
| 2026-12-07 | D-033 | Regra de ouro 11: o orçamento é o perfil de 1–2 GB do Limiar (limites do compose), mesmo numa VPS maior compartilhada (o PO contratou uma VPS de 8 GB para vários projetos); borda num proxy compartilhado (`infra/proxy`) | Orquestrador |
| 2026-12-21 | D-102 | §8.4: PR de task não toca o `docs/STATUS.md`; as sessões mandam as linhas ao Orquestrador, que abre um PR de STATUS por lote, no fim (pedido do PO: os PRs do lote entravam em conflito a cada merge), mais as regras contra conflito (dono único de cada doc `.md` compartilhado no lote, merge da `main` na branch da task, PR seguinte quando a branch já entrou); §2.1, §8.2 e o corpo do PR (§8.3) ajustados | Orquestrador (decisão do PO) |
| 2026-12-21 | D-106 | §7 refeita para Opus 5.6 e Sonnet 5.6 (system card de 2026-12-21): Sonnet 5.6 vira o padrão de código e assume o que era Opus · `medium`; Opus 5.6 fica com fichas, visibilidade, auth, concorrência, operação real, revisões e gates; `high` do Opus só em revisão/gate; escada sem Sonnet `xhigh` e sem `max`; critério de volta em §7.6 | Orquestrador (pedido do PO) |
| 2026-12-24 | D-181 | Regra de ouro 11: a borda da VPS do staging é o Traefik do Coolify; o Limiar roda por `docker compose`, fora do Coolify (decisão do PO); roteiro em `infra/README.md` | Orquestrador (decisão do PO) |
| 2026-12-24 | D-184 | Regra de ouro 10: a compra de fichas com dinheiro real entra na v1.0 (sem saque; só pela cobrança da App Store e do Google Play). Spec e código nas M4-T38 a M4-T40 | Orquestrador (decisão do PO) |
| 2026-12-26 | D-243 | §8: proteção da `main` no GitHub ligada (PR obrigatório, CI verde, sem force-push), porque o que entra nela passou a ir sozinho para o staging (D-240) | Orquestrador (decisão do PO) |
| 2026-12-27 | D-245 | Regra de ouro 11: o perfil passa de 1–2 GB para 2 GB; com o site e a borda Caddy, os limites somam 1.092 MB no perfil de 1 GB e não cabem (P-663) | Orquestrador (decisão do PO) |
| 2026-12-27 | D-271 | §8: `staging` é a branch padrão e a base de toda task; a `main` é a versão aprovada para a produção e só recebe PR da `staging` (merge commit) ou correção urgente, que volta por PR da `main` para a `staging`; task fechada = PR mergeado na `staging` (§2.1, §7.4 e §8, com §8.5 e §8.6 novas). Vale na virada da M4-T50 (D-269) | Backend & Engine Dev (decisão do PO) |
| 2026-12-28 | D-278 | §8.3: ao trocar o destino de um PR, o merge espera a rodada nova dos três CIs (SEC-R314-01, P-808) | Backend & Engine Dev |
