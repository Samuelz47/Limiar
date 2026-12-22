# Revisão de segurança: #159 (guarda do binário de anúncios) e #160 (monitor da INV-02), antes do merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-22 · **Decisão:** D-124
**SHAs revisados:** #159 em `1525eb9` e #160 em `70215d3`, sobre a `main` em `0dbb6ae`. Commit novo em qualquer um dos dois pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #159 | P-276: guarda do binário conforme a D-117 | o diff inteiro (4 arquivos) e o script inteiro. Também: o código do `google_mobile_ads` 9.3.0 (Dart e Gradle) |
| #160 | P-288 e P-289: prazo nas leituras, só `2xx` é entrega, pendente conferido e mantido | o diff inteiro (7 arquivos) e o `integrity-watch.sh` inteiro |

**Critérios:** `m4-150-151-security-review.md` §3 e §4; regras de ouro 5, 6 e 10; `03` §7; `04` A6 e A7.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1** | SEC-R160-01 (a causa é anterior ao #160) |
| Info | **2** | SEC-R159-01, SEC-R159-02 |

| PR | Veredito |
|---|---|
| **#159** | **Aprovado.** Segue a especificação da D-117. Num build de release de verdade, aprova o app e recusa os quatro formatos proibidos que compilei. SEC-R150-01 a 04 resolvidos |
| **#160** | **Aprovado.** SEC-R151-01 a 04 resolvidos, também com o `docker compose` real. As linhas mudadas nos testes do Security não enfraquecem nada |

**Veto:** nenhum. Nenhuma condição para o merge. Os três findings viram P-317 e P-318.

**`AGENTS.md` §7.6:** os dois PRs foram feitos no Sonnet 5.6. **Nenhum conta como ocorrência** (nada Médio ou maior).

## 2. #159: guarda do binário

### 2.1 Builds reais
Numa cópia local com o #159 e o #161 juntos, `flutter build --release` com IDs fictícios do AdMob (Flutter 3.50.4, JDK 21). Cada pacote tem os três processadores (arm64, arm32 e x64), e o resultado foi o mesmo nos três.

| Pacote | Guarda nova, `--binary … --release` | O que ela achou |
|---|---|---|
| App, APK | **aprova** | — |
| App, AAB | **aprova** | — |
| Com intersticial | **recusa** | `InterstitialAd`, `InterstitialAdLoadCallback`, `loadInterstitialAd` |
| Intersticial só pelo canal do plugin | **recusa** | `loadInterstitialAd` |
| Com banner | **recusa** | `BannerAd`, `BannerAdListener`, `loadBannerAd` |
| Com app open | **recusa** | `AppOpenAd`, `loadAppOpenAd` |

- A guarda da `main` **reprova** o mesmo APK do app, pelas 10 classes da P-276.
- O `--source` também recusou as quatro variantes.
- Sem `-PadmobAppId`, o Gradle recusou o build de release (A6, letra (e)).

### 2.2 Os outros pontos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| As listas são as da D-117? | **Sim**, e os 10 métodos do canal batem com o código do plugin 9.3.0 | leitura |
| O `--source` ficou mais fraco em algum lugar? | **Não.** Na linha do ID de app ele tira só a chave, não a linha inteira, o que é mais rígido que a especificação | leitura; mutação |
| `SEC_R150_01` a `04` e o controle de `SEC_R135_02_*` | **Invertidos como pedido** | leitura; execução |
| Texto do item 15 de `docs/release` | **Certo** | leitura |

### 2.3 Findings

#### SEC-R159-01 — Info — O autoteste não percebe um método tirado da lista
- **Onde:** `check_ads_formats.sh`, `self_test`: o laço dos métodos do canal percorre a própria `CHANNEL_LOADS`.
- **Medido:** dos 10 métodos, 9 podem sair da lista sem que o autoteste falhe. Só `loadInterstitialAd` tem caso próprio.
- **Impacto:** nenhum hoje, porque a lista está certa. O risco é uma edição futura, por exemplo ao subir a versão do plugin.
- **Correção (P-318, MOB):** escrever os 10 nomes por extenso no autoteste, como já é feito com as 10 classes liberadas.

#### SEC-R159-02 — Info — O SDK nativo de nova geração não está na busca
- **Origem:** lacuna da minha especificação (D-117, §4.3 item 4), não do #159.
- **Cenário:** com `--dart-define=USE_NEXT_GEN_SDK=true`, o plugin 9.3.0 troca o SDK do Android por outro, de pacote `com.google.android.libraries.ads.mobile.sdk`. Um anúncio pedido em Kotlin por ele passa no `--source`.
- **Impacto:** nenhum hoje: o app não usa esse SDK, e um teste novo vigia isso no CI.
- **Correção (P-318, MOB):** buscar também `com.google.android.libraries.ads`. Inverter `SEC_R159_02_*`.

## 3. #160: monitor da INV-02

### 3.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Api pendurada | **O alerta sai em 8 s** e nada sobra rodando | `docker compose` real, com o `wget` do BusyBox (Alpine 3.23) |
| Docker inteiro travado | **A rodada termina em 8 s**, sai 2 e solta a trava | `dockerd` congelado |
| O prazo de 8 s basta para ler o log? | **Sim, com folga.** Com 25 MB de log (o limite da produção é 30 MB), a leitura levou 0,8 s. Com um só processador disputado por 8 processos, ainda ficou no prazo | medição neste ambiente, não na VPS |
| Só `2xx` é entrega, no webhook e no heartbeat | **OK** | teste com o `curl` real; mutações |
| Disco cheio | **O estado não avança e o alerta não se perde.** Com o canal no ar, ele se repete a cada minuto até haver espaço | disco cheio de verdade |
| Rodadas sem `ALERT_WEBHOOK_URL` | **O pendente fica**, soma os alertas novos e sai quando o canal volta | teste do PR; mutações |
| A URL do webhook aparece em algum lugar? | **Não.** Só o código HTTP vai para o log | teste com o `curl` real; mutações |

### 3.2 A linha mudada em dois testes do Security
`Review127MonitorScriptTests` e `Review135137SecurityTests` ganharam `printf 200` no `curl` falso. **Nenhuma asserção ficou mais fraca:**

- Os 19 testes, como estão no PR, passam também contra o script **antigo**: continuam pedindo o mesmo.
- Sem a linha, 8 dos 19 falham contra o script novo: ela só devolve o código HTTP que o `curl` de verdade devolveria.
- A linha fica depois do ramo que simula o webhook fora do ar, então a falha continua sendo falha.

### 3.3 Finding

#### SEC-R160-01 — Baixo — Se a leitura do log falha, os contadores também não são olhados
- **Onde:** `integrity-watch.sh:124` (`if (( logs_ok ))`). A regra é anterior; o #160 acrescenta um jeito de cair nela, o prazo.
- **Cenário:** o `docker compose logs` falha no meio ou passa de 8 s. O que ele já tinha mostrado é descartado, e `/admin/integrity` nem é chamado. Com `suspendedTables` em 1, a rodada sai 2 e **ninguém é avisado**.
- **Impacto:** alerta atrasado, não perdido: a janela do log não anda, e o aviso sai quando a leitura volta. O heartbeat também para, então quem tiver `ALERT_HEARTBEAT_URL` percebe. Se a VPS ficar sempre lenta, o monitor fica cego.
- **Correção (P-317, BE/infra):** ler os contadores mesmo quando o log falha. Testei tirando essa condição: o alerta sai pelos contadores e o teste do script segue verde. O 4404 não tem contador e continua esperando o log. Inverter `SEC_R160_01_*` e ajustar o `03` §7.
- **Por que não segura o merge:** já é assim na `main`, e lá é pior, porque um Docker travado prende a rodada sem prazo.

## 4. Os testes dos PRs provam as correções?

| Alvo | Mutações | Pegas | As que escaparam |
|---|---|---|---|
| `check_ads_formats.sh` (`--self-test`) | 31 | 21 | 9 da lista de métodos (SEC-R159-01); e tirar a linha inteira do ID de app, que é o texto da especificação |
| `integrity-watch.sh` (teste do script e `Review151SecurityTests`) | 19 | 13 | `KILL` depois do `TERM`; `wget -T`; releitura do pendente; marca `pending.held` que não sai; `curl` sem `-f`; stdin de `/dev/null` |

**Sim, nas correções em si.** Nas seis do monitor, outra proteção cobre o caso ou o efeito é só uma linha a menos no log local.

## 5. Spec (`04`)

- **A6, build de produção:** segue **desmarcado**. P-276 conferida; falta a P-287 e o build oficial.
- **A6, reação à INV-02:** segue **desmarcado** (falta a P-190). P-288 e P-289 conferidas: a evidência já pode sair com o monitor do #160.
- **A7.4:** limites do monitor reescritos.
- **Changelog:** D-124.

O texto do `04` dá os dois PRs como feitos. Por isso **este PR entra depois do #159 e do #160**.

## 6. Testes desta revisão

| Arquivo | Testes | O que cobrem |
|---|---|---|
| `backend/tests/Limiar.Server.Tests/Security/Review160SecurityTests.cs` | 1 | `SEC_R160_01` (**documenta**) |
| `mobile/test/security/security_review_159_test.dart` | 2 | `SEC_R159_02` (**documenta**); o projeto Android não usa o SDK de nova geração |

Passam na `main` de hoje e também com cada PR aplicado, então a ordem dos merges não quebra o CI. O `SEC_R160_01_*` falha com a correção sugerida, como deve.

## 7. Evidência

- **Na branch desta revisão:** `dotnet build -c Release` com 0 avisos e 0 erros; `dotnet test -c Release` verde (Server 792, Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14); `flutter analyze` sem problemas; `flutter test` com 1003 aprovados.
- **No #160:** `test-integrity-watch.sh` verde e os 25 testes das três classes do monitor verdes.
- **No #159 com o #161:** `--self-test` e `--source` ok; `security_review_135` e `150` verdes no #159.
- **Desvio do ambiente:** o Maven Central respondeu `429`; os builds usaram o espelho do Google, configurado fora do repositório.

**Não verificado:**
- **iOS:** nenhum IPA. Falta rodar a guarda num `App.framework/App` real.
- **macOS:** o `bash` 3.2 e o `strings` de lá. Rodar o `--self-test` na máquina do build.
- **Outros formatos em build real:** nativo, rewarded interstitial, os do Ad Manager e os preloaders não foram recompilados. O autoteste os cobre com pacotes falsos, e a medição da D-117 foi feita com o código compilado.
- **Instalar ou abrir o APK** (P-100).
- **VPS:** nada rodou lá; o tempo de leitura do log é deste ambiente.

## 8. Fora do escopo: o CI do #161 está vermelho
O #161 não foi revisado aqui, só usado para compilar. O job `android-apk` dele falha no APK de **release**: o lint do Android chama `List.removeLast()`, que só existe a partir do Java 21, e o CI usa o JDK 17. Aqui, com JDK 21, o mesmo código compilou. Sugestão para a sessão autora: `java-version: 21` no job, e anotar que a máquina do release também precisa do JDK 21.

## 9. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-317 | SEC-R160-01: o monitor lê os contadores mesmo quando a leitura do log falha ou passa do prazo | Baixo | BE/infra | — |
| P-318 | SEC-R159-01 e 02: nomes por extenso no autoteste; `com.google.android.libraries.ads` no `--source` | Info | MOB | — |
| P-276, P-288, P-289 | **conferidas pelo Security**; fecham no merge do #159 e do #160 | — | — | — |

P-319 a P-321 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-124 | Revisão antes do merge do #159 e do #160: os dois aprovados, sem veto e sem condição; SEC-R159-01, SEC-R159-02 e SEC-R160-01 → P-317 e P-318; `04` A6 e A7.4; testes `Review160SecurityTests` e `security_review_159_test` | Security & Anti-Cheat |
