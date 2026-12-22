# Revisão de segurança: #135 (M4-T30, privacidade dos anúncios e guardas no CI) e #137 + #138 (M4-T29, limpeza pós-escrow e P-202), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-21 · **Decisão:** D-109
**Base revisada:** `main` em `18457a3`. O #135 entrou em `276e60e`, o #137 em `c5ca540` e o #138 em `8015279`, os três sem a revisão do Security que pediam (`AGENTS.md` §2.6: Ads, ledger, crash recovery, rota de admin). Esta é a revisão obrigatória, feita depois do merge, autorizada pelo PO (P-229, P-230).

| PR | Entrega | O que foi lido |
|---|---|---|
| #135 | botão `Privacidade dos anúncios`, `check_release_defines.sh`, `check_ads_formats.sh` no CI, roteiro de release | o diff inteiro (`60877d5..276e60e`, 7 arquivos). Também: `check_ads_formats.sh` inteiro, `RewardedService`, `UmpConsentGateway`, `ad_units.dart`, `flavor.dart`, `build.gradle.kts` e o código do `flutter_tools` 3.50.3 que lê os defines |
| #137 | P-136, P-185, P-186, P-192, P-194, P-201, P-203, P-204 | o diff do PR (17 arquivos). Também: `Matchmaker.cs`, `LedgerService.cs` e `integrity-watch.sh` inteiros, `TableGateway`, `TableHub` (idempotência), a DI do matchmaking e a configuração de proxy |
| #138 | P-202 (4404 do encerramento) | o diff inteiro (`c5ca540..8015279`, 3 arquivos) |

**O código revisado ainda é o da `main`:** nenhum arquivo de produção destes PRs mudou depois deles. O #141 e o #142 mexeram só ao redor: `infra/README.md` e o consentimento que o botão chama, já revistos na D-107. Durante a revisão entraram os `fix/` #146 (loja) e #147 (UMP e Recompensas); a branch foi posta sobre eles (`95dad91`) e os testes rodaram de novo. Eles não mudam nada das conclusões, e **não foram revistos aqui**.

**Critérios:** regras de ouro 1, 3, 5, 6, 10 e 11; `03` §5 e §7; `04` A1, A2, A4, A6 e A7; `05` §4.6.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **5** | SEC-R135-01, SEC-R135-02, SEC-R137-01, SEC-R137-02, SEC-R137-03 |
| Info | **2** | SEC-R135-03, SEC-R137-04 |

| PR | Veredito |
|---|---|
| **#135** | **Aprovado com condições de release.** O botão faz só o que devia. As guardas funcionam nos casos previstos, mas há formas de passar por elas sem querer (SEC-R135-01 e 02). A condição é de uso, no item do build do A6: até a P-258, o release só passa defines por `--dart-define` ou JSON, não usa `--obfuscate` e prova que `RewardedAd` aparece no snapshot |
| **#137** | **Aprovado.** Nenhum caminho novo cria, perde ou paga ficha duas vezes, e o cliente não influencia a chave do buy-in. Os três achados Baixos são de alerta que pode se perder, não de fichas. Recomendo a P-257 antes da evidência da P-190 |
| **#138** | **Aprovado, sem finding.** O encerramento confere sempre, e a soma dos 4404 é igual ao ledger final da mesa. A P-217 continua como estava |

**Veto:** nenhum. As pendências P-229 e P-230 ficam resolvidas.

**`AGENTS.md` §7.6:** o #135 foi feito no Sonnet 5.5 · medium e o #137/#138 no Opus 5.5 · high (corpos dos PRs). Não contam para a medição do Sonnet 5.6.

## 2. #135: anúncios

### 2.1 Os pontos pedidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| O botão aparece só quando o UMP exige | **OK.** Resposta pendente, `false` ou falha = sem botão. A exigência é relida ao fechar o formulário | testes do PR; teste novo; mutações P2 e P3 |
| Abre só o formulário de opções e não pede anúncio | **OK.** O toque chama `showPrivacyOptionsForm` e mais nada: nem o formulário de consentimento, nem o canal de anúncios, nem o nosso servidor | teste novo com o código real do plugin; mutação P4 |
| Erro ou formulário indisponível não prende a tela | **OK.** Com erro, com exceção e com o formulário que nunca responde, a tela segue e o botão atende de novo | 3 testes novos; mutação P1 |
| `check_release_defines.sh` recusa o publisher de teste e a falta de um dos dois IDs | **OK para `--dart-define` e JSON.** Espaço, aspas, minúsculas, quebra de linha, repetição, só uma plataforma: todos recusados | execução; 6 mutações, todas pegas pelo `--self-test` |
| Dá para contornar? | **Sim, por outras formas de passar o define** (SEC-R135-01) | execução com o Flutter 3.50.3 |
| Segredo no log do CI | **Nenhum.** Os workflows não usam `secrets`, os IDs do autoteste são fictícios, e as recusas não imprimem token nem ID | leitura; teste novo |
| `check_ads_formats.sh` no CI | **OK.** `mobile/**` e o script estão nos `paths`, e a falha de qualquer das duas linhas derruba o job (`bash -e`) | leitura; execução |
| Permissões do workflow | **Efetivas mínimas, mas não declaradas** (SEC-R135-03) | log do CI: `Contents: read`, `Metadata: read`, `Packages: read` |
| Roteiro de release (item 15) | **O comando e a ordem estão certos.** Falta dizer que o build é sem `--obfuscate` (SEC-R135-02) | leitura; execução |

### 2.2 Findings

#### SEC-R135-01 — Baixo — O guarda de defines não vê todas as formas que o Flutter aceita
- **Onde:** `tools/check_release_defines.sh:18-34` (só `--dart-define` e `--dart-define-from-file`) e `:85-98` (`scan_file` só procura chaves JSON em texto).
- **Cenário:** o `flutter build` 3.50 também aceita `-D`, `--dart-defines`, `--DartDefines` e arquivo `.env`, e o último define vence. `… --dart-define=FLAVOR=prod -DFLAVOR=dev` passa pelo guarda e **compila como `dev`**, com os blocos de teste e lendo `ACCESS_TOKEN`. JSON em UTF-16 ou com escape na chave também passa sem ser lido.
- **Impacto:** limitado. Quem monta o comando é o PO, não um atacante, e o app em `prod` tem as próprias barreiras (não lê token nem usa bloco de teste). O que se perde é a garantia do guarda, justamente contra o engano de digitação.
- **Correção (P-258, MOB):** recusar `-D*`, `--dart-defines*`, `--DartDefines*` e arquivo que não comece por `{`, com os casos no `--self-test`. De preferência, ler o JSON com `python3`, e aproveitar para exigir `SERVER_URL=https://…`, que hoje não é conferido. Inverter `SEC_R135_01_*`.

#### SEC-R135-02 — Baixo — A guarda do binário diz "ok" quando não consegue ver nada
- **Onde:** `tools/check_ads_formats.sh:60` (`text_of` descarta o erro do `strings`), `:81` (só procura o proibido), `:164` (3º argumento não conferido); `docs/release/README.md` item 15. O script é anterior ao #135; o roteiro é dele.
- **Cenários**, todos com saída `ok` e código 0:
  1. build com `--obfuscate`: os nomes de classe somem. Conferido com um snapshot AOT real: normal mostra `BannerAd RewardedAd`; ofuscado não mostra nada;
  2. máquina sem o `strings`: nem o banner nem o ID de app de teste são achados;
  3. `--Release` em vez de `--release`: a conferência do ID de app de teste é pulada em silêncio.
- **Impacto:** esta saída é a evidência do A6 (d). Um "ok" falso marcaria o item sem prova.
- **Correção (P-258, MOB):** controle positivo: exigir que `RewardedAd` **apareça** no snapshot, senão falhar (cobre 1 e 2). Recusar argumento desconhecido. No item 15: build sem `--obfuscate`, e o `--self-test` na mesma máquina antes. Inverter `SEC_R135_02_*`.

#### SEC-R135-03 — Info — As permissões do workflow dependem da configuração do repositório
- **Onde:** `ci-mobile.yml` e `ci-backend.yml` (sem bloco `permissions`); `ci-mobile.yml:40` (`subosito/flutter-action@v2`, ação de terceiro por tag móvel).
- **Avaliação:** hoje o token sai só com leitura, pelo padrão do repositório. Se esse padrão mudar, a ação de terceiro ganha escrita sem ninguém tocar no arquivo.
- **Correção (P-260):** `permissions: { contents: read }` nos dois arquivos e a ação de terceiro presa ao SHA.

## 3. #137 e #138: ledger e recuperação

### 3.1 Os pontos pedidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| P-186: falso positivo | **Nenhum achado.** Escrow atrasado, retenção e quarentena no crash voltam inteiros e o ledger fecha em 0. Mesa já encerrada não tem escrow e não é conferida. Repetir o boot não paga nem alerta de novo | leitura; teste do PR e teste novo no PostgreSQL |
| P-186: falso negativo | **Um:** recuperação interrompida no meio (SEC-R137-01) | teste novo no PostgreSQL |
| P-186: efeitos | **OK.** A conferência só lê. Leitura que falha vira log e a mesa seguinte é conferida; as devoluções já aconteceram | leitura |
| P-136: chave só do servidor | **OK.** `JoinRequest` não tem chave e o gateway não repassa o `commandId`. A costura é `null` na DI, sem configuração que a ligue. O nonce tem 128 bits do CSPRNG, então não se repete entre boots, e o prefixo `buyin:` o separa da recompra | leitura; mutações B3 e B4 |
| P-136: repetir o `commandId` | **OK.** Mesmo ack e um débito só. Outro usuário com o mesmo `commandId` tem o próprio assento e o próprio débito. Depois da janela de 60 s, quem está sentado ouve `ALREADY_SEATED` | teste novo com o hub real |
| P-201: laço global | **OK.** Uma tentativa por mesa por rodada, com leituras de até 500 ms. A gravação ainda pode segurar o laço por até 5 s, a mesma classe do fim de mão (P-180) | teste do PR |
| P-201: regravação perdida ou corrida com o cash-out | **Nenhuma.** Em 4 roteiros com o banco quase fora do ar, ninguém ficou preso, não houve gatilho 2 nem 3 e Σ fichas = concedido | teste novo; mutações B5 a B10 e B15 |
| P-201: rodada que suspende a mesa | **OK.** Todos os que esperam recebem o escrow da mesma mão. Faltava teste (B7) | teste novo |
| P-202 | **OK.** Σ dos 4404 = ledger final, também com devolução recusada | teste do PR e teste novo; mutações B11 e B12 |
| P-217 | **Nada piorou.** A leitura que falha dá o mesmo log de antes. A diferença é que agora ela também é tentada quando já houve um 4404, caso em que antes nem se conferia | leitura |
| `/admin/integrity` | **OK.** Mesma barreira de rede; os 2 campos novos são números. Depois do reinício os totais voltam a 0 e `bootedAtMs` muda. O acumulado do gatilho 1 é exatamente o que a mesa contou (faltava teste: B13) | leitura; teste novo |
| Monitor: segredo, injeção, estado, volta a zero | **OK.** URL fora do `argv` e do log. Corpo e estado hostis não executam nada e não escondem contador | teste novo; mutações S1 a S5 |
| Monitor: api fora do ar e canal que falha | **Alerta pode se perder** (SEC-R137-02 e 03) | testes novos |

### 3.2 Findings

#### SEC-R137-01 — Baixo — Mesa esvaziada por uma recuperação interrompida nunca é conferida
- **Onde:** `Persistence/EscrowRecoveryService.cs:46-55`: a lista de mesas sai do escrow que resta, e a conferência só roda depois de **todas** as devoluções.
- **Cenário:** no boot 1, a mesa A é devolvida e a B falha (banco lento). A partida cai, como deve. No boot 2, A não tem mais escrow e fica fora da lista: a diferença dela (100 fichas, no teste) nunca vira 4404.
- **Impacto:** só do alerta. Nenhuma ficha é paga a mais ou a menos por isso. O `03` §5 regra 4 já registra o limite, mas a A7 promete que nenhuma ficha some sem alerta.
- **Correção (P-256, BE):** conferir cada mesa logo depois da última devolução dela, dentro da recuperação; ou, se a recuperação lançar, conferir as já esvaziadas antes de propagar o erro. Atualizar o `03`. Inverter `SEC_R137_01_*`.

#### SEC-R137-02 — Baixo — O alerta cujo webhook falha uma vez não é reenviado
- **Onde:** `infra/monitor/integrity-watch.sh:128-131` (grava o estado) antes de `:147` (envia). Vem do #127; a revisão da D-095 não viu.
- **Cenário:** uma mesa é suspensa e o canal falha naquele minuto. A rodada seguinte não vê novidade, sai 0 e **manda o heartbeat de "tudo bem"**.
- **Impacto:** o aviso de bug crítico fica só no log local. A mesa já está suspensa pela reação da A7, então o dano não cresce; falta alguém saber.
- **Correção (P-257, BE/infra):** guardar o alerta não entregue num arquivo de pendentes, reenviar a cada rodada até o canal aceitar e não mandar heartbeat enquanto houver pendente. Inverter `SEC_R137_02_*`.

#### SEC-R137-03 — Baixo — Com a api fora do ar, a violação já lida no log não sai
- **Onde:** `infra/monitor/integrity-watch.sh:76`: `/admin/integrity` sem resposta encerra a rodada (código 2) antes do aviso, com `4401` já achado no log.
- **Cenário:** a violação sai e a api cai ou fica em laço de reinício: nenhum aviso enquanto isso. Se o container é recriado, o log e os contadores somem juntos. O mesmo vale num deploy normal: o 4404 de encerramento dado no último minuto do drain não chega a ser lido.
- **Impacto:** alerta atrasado ou perdido, no momento em que mais importa.
- **Correção (P-257):** com violação no log, avisar mesmo sem os contadores; e o roteiro de deploy do `infra/README.md` roda o monitor uma vez entre o drain e a troca do container. Inverter `SEC_R137_03_*`.

#### SEC-R137-04 — Info — O 4404 do crash recovery repete o que a mesa já tinha alertado — **resolvido nesta revisão (spec)**
- **Cenário:** a mesa é suspensa com um 4404 de −50 e a api cai antes de ela fechar. A soma dos 4404 vive na memória, então o do recovery traz o ledger inteiro (−50 de novo). Quem somasse os dois ajustaria em dobro.
- **Feito:** o `04` A7.3 agora diz que o valor do recovery **substitui** os anteriores da mesa. Nenhuma mudança de código pedida.

**Observação, sem pendência:** o teto de 500 ms das leituras da rodada é fixo. Com o banco respondendo sempre acima disso, uma mesa sem mão nova não sai da quarentena até ele melhorar ou a api reiniciar. O aviso de 5 rodadas do monitor mostra o caso.

## 4. Os testes provam a correção?

Mutações contra os testes da `main` e os desta revisão:

| # | Mutação | Testes da `main` | Testes novos |
|---|---|---|---|
| B1 | recovery lista as mesas depois de devolver | pega | pega |
| B2 | recovery ignora diferença positiva | pega | pega |
| B3, B4 | nonce fixo; nonce derivado do usuário | pega | não cobre |
| B5 | cash-out regrava sozinho com a rodada marcada | pega | não cobre |
| B6 | rodada sem resposta não é remarcada | pega | pega |
| **B7** | **rodada suspende e quem espera recebe o valor da mesa** | **não pega** | **pega** |
| B8 | leitura da rodada sem teto | pega (o teste trava) | não cobre |
| B9 | regravação sem conferir o ledger | pega | pega |
| B10 | cash-out não espera a regravação | pega | pega |
| B11 | encerramento não desconta os 4404 anteriores | pega | pega |
| **B12** | **devolução recusada fora da soma** | **não pega** | **pega** |
| **B13** | **acumulado do gatilho 1 contado a cada lote** | **não pega** | **pega** |
| B14 | não somar no encerramento | não pega | não pega (equivalente: o lote da violação já soma) |
| **B15** | **rodada não é limpa ao terminar (cash-out preso)** | **não pega** | **pega** |
| B16 | `bootedAtMs` fixo em 0 | pega | não cobre |
| S1, S2, S4, S5 | monitor: ignora boot; URL no `argv`; sem o acumulado; sem o 4404 | pega | — |
| **S3** | **janela do log avança com contador ilegível** | **não pega** | **pega** |
| **P1, P2, P4** | **botão: exceção escapa; não relê; o toque pede vídeo** | **não pega** | **pega** |
| P3 | botão sempre visível | pega | pega |
| T1..T6 | guarda de defines: publisher de teste, falta de cada ID, formato, token em arquivo, repetido | pega | — |

O código da `main` está certo em todos os casos; nos marcados em negrito faltava o teste.

## 5. Spec (`04`)

- **A6:** nenhum item marcado. O do build ganha a conferência de (b) e (c) e as condições de uso das guardas; o do consentimento, a conferência do botão; o da reação, a P-257.
- **A7.3 e A7.4:** o 4404 do crash recovery; o acumulado do gatilho 1, `bootedAtMs`, a comparação um a um e os limites novos do monitor.
- **B1 e B3.3 (P-231):** `H` ≈ 0,749 no BOT-01, igual ao `01` §9.4 e ao `BotPolicyTests`; `byProfile.allInRate` e `hand.allInHandRate` como o `Stats.cs` calcula.

## 6. Testes desta revisão

| Arquivo | Testes | O que cobrem |
|---|---|---|
| `backend/tests/Limiar.Server.Tests/Security/Review135137SecurityTests.cs` | 14 | `SEC_R137_01..03` (**documentam**); falhas ao acaso com Σ fichas; rodada que suspende; `commandId` repetido; Σ 4404; acumulado do gatilho 1; monitor com estado hostil; recovery repetido |
| `mobile/test/security/security_review_135_test.dart` | 9 | `SEC_R135_01` e `02` (**documentam**); o toque do botão com o UMP real, com erro, exceção e sem resposta; recusas sem segredo |

Nenhum código de produção foi alterado.

## 7. Evidência

Executado neste ambiente, com .NET SDK 10.0.405, PostgreSQL 17 (Testcontainers) e Flutter 3.50.3:

- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release`, tudo verde: Server 767 (753 da `main` + 14), Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14 (os cinco últimos antes do merge do #146 e do #147, que não os tocam).
- `flutter analyze --fatal-infos --fatal-warnings`: `No issues found!`; `flutter test`: `+976: All tests passed!` (967 da `main` + 9).
- `check_release_defines.sh --self-test`, `check_ads_formats.sh --self-test` e `--source`, `test-integrity-watch.sh`: ok.
- **Defines no Flutter real:** `flutter test --dart-define=FLAVOR=prod -DFLAVOR=dev` compila com `FLAVOR=dev`; o mesmo com `--dart-defines`. O arquivo `.env` é lido (`ACCESS_TOKEN` entrou).
- **Mutações:** 16 no `Matchmaker`/recovery/rota, 5 no monitor, 4 no botão e 6 no guarda de defines, em cópias da árvore.

**CI da `main` (P-259):** o `ci-backend` ficou vermelho no push de `9d395ee` (`DrainTests.After_drain_no_new_seat_and_everyone_gets_ServerNotice_DRAINING`) e, antes, no de `c64e7ef` (`PostMerge112SecurityReviewTests.P_141_pending_outcome_…`). Os dois passam nas outras execuções (a de `9a4022b`, entre as duas, ficou verde) e aqui. Pela leitura são corridas do teste, não defeito: no primeiro, a asserção vem antes de o aviso chegar ao cliente; no segundo, a resposta foi `SERVER_DRAINING` no lugar de `NOT_SEATED`, as duas recusas. **Não consegui reproduzir** em 12 repetições sob carga.

**Não executado:**
- Build de release de Android e iOS, `--binary` sobre um build real e a recusa do Gradle: não há Android SDK nem Xcode aqui (P-209 c). O efeito do `--obfuscate` foi medido com um programa Dart pequeno, não com o app.
- UMP nativo em aparelho (P-207, P-215).
- O monitor contra o `docker compose` real e um webhook de verdade (P-190): só com `compose` e `curl` falsos.
- Os scripts no macOS, onde o build do iOS vai rodar: o `bash` e o `strings` de lá são outros. Mais um motivo para o `--self-test` na própria máquina.

## 8. O que falta para a M4-T16, do lado do Security

P-229 e P-230 saem da lista. Restam:

| O quê | Quem | Item do A6 |
|---|---|---|
| Revisão do #147 (P-248..P-250: toca Ads; já mergeado sem ela) | SEC | consentimento |
| P-258, ou as condições de uso das guardas, no 1º build real; saída do `--binary` e do Gradle anexada (P-209 c) | MOB + PO | build de produção |
| IDs reais do AdMob, no app e no servidor (P-113) | PO | build de produção |
| Prova em aparelho (P-207, P-215), mensagens do AdMob (P-206), Política de Privacidade (P-64, P-250) | PO | consentimento |
| Alerta disparado no staging (P-190), de preferência depois da P-257 | PO | reação à INV-02 |
| `smoke.sh` e `verify-roles.sh` no ambiente real; amostra dos logs; `DevAuth` e chave de produção | PO + SEC | TLS, `/admin`, papéis, logs, tokens |
| Conferir a evidência do SSV (LED-02, LED-03, assinatura e nonce) e marcar | SEC, na própria M4-T16 | SSV |

## 9. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-256 | SEC-R137-01: conferir a mesa esvaziada por uma recuperação interrompida (+ `03` §5 regra 4) | Baixo | BE | — |
| P-257 | SEC-R137-02 e 03: monitor reenvia o alerta não entregue, avisa com a api fora e roda antes da troca do container | Baixo | BE/infra | — (recomendada antes da P-190) |
| P-258 | SEC-R135-01 e 02: guardas recusam as outras formas de define e exigem ver `RewardedAd`; item 15 do `README.md` de release | Baixo | MOB | release (A6, build), ou as condições de uso |
| P-259 | Dois testes instáveis deixam o `ci-backend` vermelho na `main` (§7) | Baixo | QA | — |
| P-260 | SEC-R135-03: `permissions` declaradas e ação de terceiro presa ao SHA | Info | Orquestrador (CI) | — |
| P-229, P-230, P-231 | **resolvidas neste PR** | — | — | — |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-21 | D-109 | Revisão pós-merge do #135 (aprovado com condições de release), do #137 e do #138 (aprovados), sem veto; SEC-R135-01..03 e SEC-R137-01..04; P-256..P-260; `04` A6, A7.3, A7.4, B1 e B3.3; testes `Review135137SecurityTests` e `security_review_135_test` | Security & Anti-Cheat |
