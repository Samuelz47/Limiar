# Revisão de segurança: #179 (permissões do CI), #175 (guarda de anúncios) e #180 (fichas do buy-in)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · **Data:** 2026-12-23 · **Decisão:** D-144
**SHAs revisados:** #179 em `f90c025`, #175 em `bef5a33` (pós-merge) e #180 em `00194e7`. Commit novo no #179 ou no #180 pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #179 | P-260 (SEC-R135-03): `permissions: contents: read` e `flutter-action` por SHA | o diff inteiro (2 workflows), a action no SHA preso e os logs dos 4 jobs |
| #175 | P-318 (SEC-R159-01 e 02): os 10 métodos do canal por extenso no autoteste e o SDK de nova geração no `--source` | só `tools/check_ads_formats.sh` e `security_review_159_test.dart`; o resto do PR é visual |
| #180 | P-137 (SEC-FX-02): o estorno do buy-in espera o commit em voo; P-68: só o Matchmaker senta um humano | o diff inteiro (19 arquivos), o `LedgerService` completo e, no `Matchmaker`, entrada, bots, quarentena, regravação, devolução e suspensão |

**Critérios:** regras de ouro 1, 5, 6 e 8; `04` A1, A4, A6 e A7; `03` §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1**, anterior ao #180 | SEC-R180-01 (P-402) |
| Info | **2**, aceitos | SEC-R180-02 e SEC-R180-03, sem pendência |

| PR | Veredito |
|---|---|
| **#179** | **Aprovado**, sem finding |
| **#175** | **Aprovado**, pós-merge, sem finding |
| **#180** | **Aprovado.** Nenhuma ficha é criada nem perdida, e nenhum humano senta sem débito |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** #180 e depois este PR.

**`AGENTS.md` §7.6:** o #175 e o #179 (Sonnet 5.6 · low) não contam como ocorrência. O #180 já foi feito no Opus 5.6 · medium.

## 2. #179: permissões do CI

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| SHA da action | **Certo.** `65e5822…` é o commit da tag anotada `v2` e da `v2.24.0`, e o mesmo que o CI da `main` já baixava | `git ls-remote` no repositório da action; log do CI de `bef5a33` |
| Conteúdo da action | não usa o token | leitura do `action.yaml` e do `setup.sh` nesse commit |
| Token | só `Contents: read` e `Metadata: read` nos 4 jobs. Saiu `Packages: read`, que ninguém usa | logs do PR; busca por `ghcr.io` e `pkg.github.com` |
| Algum job perdeu o que precisa? | **Não.** Checkout, cache e envio do artefato funcionaram | logs do PR |
| Outra action de terceiros por tag | **Nenhuma.** Restam só as oficiais `actions/*`, inclusive a `actions/cache@v5` que a flutter-action chama | busca nos workflows |

O job `android-apk` estava vermelho por `429` do Maven Central, antes de compilar e depois de checkout, Java, Flutter e cache terem passado. O veredito não depende dele.

## 3. #175: guarda de anúncios

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Tirar um método da lista (SEC-R159-01) | **O autoteste falha para os 10.** Antes, 9 das 10 remoções passavam | 10 mutações em cada versão do script |
| `com.google.android.libraries.ads` (SEC-R159-02) | **Recusado no `--source`.** A versão anterior aceitava o mesmo arquivo | os dois scripts sobre o mesmo projeto falso; tirar o nome de um dos dois `grep` derruba o autoteste |
| O filtro novo perde algo do antigo? | **Não.** O antigo acusou 11.112 linhas e o novo 15.603; nenhuma se perdeu, e as novas citam todas o pacote novo | 42.000 linhas sorteadas, semente fixa |
| Projeto real | `--self-test` e `--source` verdes | execução local na `main` |

## 4. #180: fichas do buy-in

### 4.1 P-137: o estorno e o commit em voo

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Estorno chega com o commit em voo | **Espera** pela trava da chave original e paga o escrow; sem resposta em 5 s, o assento continua em quarentena | testes do PR (humano); teste novo com **bot**, pelo Matchmaker, com a banca presa pela transação em voo |
| Estorno chega antes do buy-in | grava a recusa na chave original; o buy-in atrasado não debita nem cria escrow | testes do PR; mutação |
| Ordem de chegada qualquer | **fichas conservadas, ledger = escrow, nenhum escrow órfão** | teste novo: 50 passos por semente, com buy-ins perdidos de 1 a 3 vezes que chegam depois. 24 sementes em memória e 24 no PostgreSQL; 4 ficam no CI. Na semente 9 o sorteio não gerou recusa tardia |
| Recusa gravada sem lançamento | **sem efeito colateral**: a `INV-02-LEDGER` soma só os ledgers, o crash recovery lê só o escrow, e nenhum job ou script lê `wallet_operations` | leitura; teste novo |
| Quem senta depois no mesmo assento | **não é alcançado** pelo estorno antigo, seja pessoa ou bot | testes novos |
| Stack diferente do buy-in | não achei caso legítimo: ninguém jogou com esse escrow, e o fim de mão não grava em assento em quarentena. Forçado, cai no gatilho 3 (A7): mesa suspensa e escrow **inteiro** devolvido | leitura; teste novo |
| Entrar de novo depois do estorno | funciona, com chave nova; a chave antiga devolve a recusa | testes do PR e teste novo |

### 4.2 Travas

O buy-in trava a conta antes de criar o escrow, ao contrário das outras operações. Isso não fecha ciclo: quem apaga um escrow trava a conta **antes** do `DELETE`, então o buy-in seguinte da mesma conta (a banca é uma linha por tier) espera na conta, sem segurar nada que a saída queira. O teste novo prende o commit da saída no servidor e confere os quatro casos: dois bots no mesmo assento e uma pessoa em duas mesas, com cash-out e com estorno.

### 4.3 P-68: quem senta um humano

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Caminho único | `SitAsync` só é chamado pelo `Matchmaker.SeatHumanAsync`, depois de um débito ok que não é replay nem incerto | leitura; o teste de IL do PR |
| Outros caminhos | `SubmitAsync` recusa, e um comando montado à mão é recusado na thread da mesa | testes do PR; mutação |
| Desistência atômica do #176 | vale no caminho novo: cancelado, nunca é aplicado | teste do PR; mutação; `Review176SecurityTests` e `StalledTableTests` verdes, sem alteração |

### 4.4 SEC-R180-01 — Baixo (P-402), anterior ao #180 — commit que aparece depois do crash recovery
- **Cenário:** a api cai com o COMMIT de um buy-in em voo, e o boot seguinte faz o crash recovery antes de ele aparecer.
- **Impacto:** o escrow fica órfão, e o jogador recebe `ALREADY_SEATED` em qualquer mesa até **outro** reinício, que devolve as fichas. Nada se perde.
- **Por que Baixo:** exige a queda da api com o banco travado ao mesmo tempo, e afeta quem estava entrando naquele instante.
- **Correção sugerida:** no buy-in recusado por `ALREADY_SEATED`, se o escrow do jogador é de uma mesa que não existe neste processo, devolvê-lo como o crash recovery faz.
- `SEC_R180_01_*` documenta o comportamento atual; na correção, inverter.

### 4.5 Info, aceitos
- **SEC-R180-02, ciclo teórico:** dois buy-ins ao mesmo tempo no **mesmo assento**, mais um fim de mão e a saída de outro bot, fecham um ciclo. Reproduzi com SQL cru, num esquema reduzido. O Matchmaker impede: laço único, assento reservado, e quarentena até a chave se resolver. Se acontecesse, o PostgreSQL abortaria uma das transações e o código repetiria, sem efeito em fichas. O `03` §5 regra 5 pode dizer que a garantia depende dessa serialização, na próxima vez que for mexido.
- **SEC-R180-03, dono dos bots:** o estorno distingue o escrow pelo dono, e todos os bots têm o mesmo. Um estorno antigo de bot, com débito já pago por outra chave, pagaria o escrow do bot seguinte de mesmo valor. Não achei caminho até lá: o assento fica bloqueado até o estorno responder, e a chave da devolução (`:e`) só é usada depois dessa resposta.

## 5. Mutações no #180

| Mutação | Pega por |
|---|---|
| O estorno não espera a chave original | testes do PR |
| A recusa não é gravada | testes do PR e desta revisão |
| Estorno paga menos que o stack | testes do PR e desta revisão |
| Estorno paga com a chave já recusada | **só** teste desta revisão |
| Estorno paga o escrow de outra pessoa | **só** teste desta revisão |
| Estorno do bot sem a espera | testes do PR e desta revisão |
| `SitAsync` ignora a desistência | teste do PR |
| A thread da mesa aceita `SitDown` de humano | teste do PR |
| O Matchmaker ignora o buy-in incerto | nenhum teste do filtro que rodei; não é código deste PR |

## 6. Spec (`04`)

- **A1:** entra a linha da entrada na mesa.
- **A6:** item do build de produção com a P-318 conferida; nenhum item marcado.
- **A7.1 e A7.5:** o gatilho 3 cobre o estorno do buy-in com stack diferente; teste INV02-R8.

## 7. Testes e evidência

- **#180 em `00194e7`:** 1.353 testes verdes localmente (Server 897, Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14), com PostgreSQL real. Os desta revisão foram rodados sobre o mesmo SHA.
- **CI** verde no #180, inclusive o simulador (10.000 mãos × 5 seeds, 0 violações), conferido no log.
- **Os testes `SEC_R180_*` só compilam com o #180 na `main`.**

**Não verificado:**
- **Testes Dart do #175:** não rodei (sem Flutter no ambiente); no CI passaram.
- **Padrão de permissões do repositório:** a API recusou a consulta. Com o #179, os workflows deixam de depender dele.
- **VPS:** nada rodou nela.

## 8. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-137 | estorno do buy-in × commit em voo | Baixo | BE | conferida; fecha no merge do #180 |
| P-68 | `SitDown` humano pelo caminho público | Info | BE | conferida; fecha no merge do #180 |
| P-260 | permissões do CI e action por SHA | Info | Orquestrador (CI) | conferida; fecha no merge do #179 |
| P-318 | autoteste da guarda e SDK de nova geração | Info | Mobile | fechada no #175, conferida |
| P-402 | SEC-R180-01: buy-in que aparece depois do crash recovery | Baixo | BE | **nova**; não bloqueia o release |

P-403 a P-411 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-144 | Revisão do #179, do #175 (pós-merge) e do #180: os três aprovados, sem veto; SEC-R180-01 (P-402) novo, Baixo; `04` A1, A6, A7.1 e A7.5; testes `Review180SecurityTests` | Security & Anti-Cheat |
