# Revisão de segurança: #146 (`sku` malformado na loja) e #147 (UMP no Perfil, erros nas Recompensas e na loja), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-22 · **Decisão:** D-113
**Base revisada:** `main` em `c79414e`. O #147 entrou em `55eb838` e o #146 em `95dad91`, os dois sem a revisão do Security que pediam (`AGENTS.md` §2.6: rota autenticada e Ads). Esta é a revisão obrigatória, feita depois do merge, autorizada pelo PO (P-261). Nenhum arquivo de produção dos dois PRs mudou depois deles. Durante a revisão entraram o #150 (P-258, guardas de release) e o #151 (P-257, monitor); a branch foi posta sobre eles, que **não foram revistos aqui**.

| PR | Entrega | O que foi lido |
|---|---|---|
| #146 | P-246 (`400` para `sku` malformado) e P-247 (`LogError` no `503` do equipar) | o diff inteiro (3 arquivos). Também: `ShopStore.cs` inteiro, `Program.cs` (ordem dos middlewares), `AuthEndpoints.ReadAsync`, `appsettings.json` |
| #147 | P-248 (erro desconhecido), P-249 (menos chamadas ao UMP) e o texto da P-250 | o diff inteiro (9 arquivos). Também: `RewardedService`, `rewarded_factory.dart`, `ad_units.dart`, `AdPrivacyButton`, `RewardsApi`, `IoRestClient`, o código Dart e Android do UMP no `google_mobile_ads` 9.3.0, `termos.md`, `faq.md` e `ficha-da-loja.md`, e a documentação do Google |

**Critérios:** regras de ouro 1, 5 e 10; `03` §3.7; `04` A2, A4 e A6; `05` §4.6; SEC-R141-01 e 02, SEC-R142-01 a 03.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1** | SEC-R147-04 |
| Info | **4** | SEC-R146-01, SEC-R147-01, SEC-R147-02, SEC-R147-03 |

| PR | Veredito |
|---|---|
| **#146** | **Aprovado.** SEC-R141-01 e 02 resolvidos. O `sku` malformado é recusado antes do banco, o log não leva nada do jogador, e a compra é a mesma de antes. Resta um `500` por outro caminho, sem efeito (SEC-R146-01) |
| **#147** | **Aprovado com condições de release.** SEC-R142-01 e 02 resolvidos. Nenhum pedido de anúncio usa a atualização poupada, e o resgate com erro desconhecido não credita duas vezes. A condição é de texto, no item do consentimento do A6: faltam os Termos e um trecho do formulário (SEC-R147-04), além da Política (P-64), que já era condição |

**Veto:** nenhum. A P-261 fica resolvida.

**`AGENTS.md` §7.6:** primeira medição das linhas do Sonnet 5.6 em `fix/` de finding.

| PR | Modelo | Finding Médio ou maior? |
|---|---|---|
| #146 | Sonnet 5.6 · low | **Não** (1 Info, anterior ao PR) |
| #147 | Sonnet 5.6 · medium | **Não** (1 Baixo, 3 Info) |

Nenhum dos dois conta como ocorrência para devolver a linha ao Opus.

## 2. #146: loja

### 2.1 Os pontos pedidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| A recusa do `sku` vem antes do banco? | **Sim**, nas duas rotas | teste novo: com `users` e `wallets` fora do ar, o `sku` malformado segue `400` e o válido dá `500` |
| Ainda há entrada que dê `500`? | **Uma:** `charset` desconhecido no `Content-Type` (SEC-R146-01) | 22 corpos por rota no Kestrel real: ausente, `null`, tipo JSON errado, surrogate solto, UTF-8 inválido, truncado, aninhado, `type` com `U+0000` e de 1 MB. Todos `400` ou `415`, sem efeito |
| `type` malformado no equipar | **Não dá `500`.** Ele chega a abrir a transação, mas só é comparado em memória, e tudo é desfeito | teste do PR e teste novo |
| O `LogError` leva dado do jogador ou texto do cliente? | **Não**, nem na mensagem, nem nos escopos, nem em outra linha do mesmo pedido. As outras recusas não gravam o evento | teste novo com escopos, estado e exceção |
| Compra, débito, ledger e idempotência | **Iguais.** `ShopStore.cs` não mudou. A recusa por formato não gasta a chave; 8 pedidos juntos com a mesma chave, escrita de 4 formas, debitam uma vez; carteira e ledger batem | leitura; teste novo |
| Algum item real deixou de ser vendável? | **Não.** Os `sku` do banco e do `economy.json` passam no formato | teste do PR |

### 2.2 Finding

#### SEC-R146-01 — Info — `charset` desconhecido ainda dá `500` na loja
- **Onde:** as duas rotas `POST` de `Api/ShopEndpoints.cs`, na leitura automática do corpo. **Anterior ao #146.** As rotas de auth leem o corpo por conta própria e já respondem `400`.
- **Cenário:** jogador autenticado manda `Content-Type: application/json; charset=qualquer`. O ASP.NET lança `InvalidOperationException`, que ele não trata como pedido inválido.
- **Impacto:** `500` e uma linha de `Error` no log **com o texto que o cliente escolheu**, até 30 por minuto por conta. Nada é gravado nem debitado.
- **Correção (P-271, BE):** recusar com `415`, antes de ler o corpo, todo `charset` que não seja `utf-8`. Inverter `SEC_R146_01_*`.

## 3. #147: consentimento e erros

### 3.1 Quando o Perfil ou o anúncio usa um consentimento velho

A atualização poupada é **só a do Perfil**. O que fica na memória do app é "já atualizei", nunca a resposta: o requisito é relido do SDK a cada abertura.

| Caso | Perfil | Pedido de anúncio |
|---|---|---|
| Escolha mudada no formulário | relê do SDK: valor novo | o SDK lê a escolha gravada na hora do pedido |
| Atualização que falha | vale o guardado; a próxima abertura tenta de novo | vale o `canRequestAds` guardado, como o Google orienta |
| Sem resposta em 20 s | idem; se a resposta chegar depois, ela vale à sessão | idem |
| Atualização do vídeo que falha | não conta como feita | — |
| Perfil reaberto com a atualização em voo | não dispara outra | — |
| Perfil e vídeo ao mesmo tempo | **duas atualizações no SDK** (SEC-R147-02) | idem |
| Exigência que muda com o app vivo há dias | **valor velho** até um vídeo ou até o app reiniciar (SEC-R147-01) | sempre atualiza antes: não é afetado |

**Contra a documentação do Google** (lida em 2026-12-22): ela pede uma atualização a cada abertura do app, a leitura do requisito depois dela e `canRequestAds` antes do anúncio. O app cumpre a ordem das três. A diferença está em "abertura": aqui é a vida do processo.

**Falha fechada (A6): mantida.** Com `canRequestAds` falso ou com erro, e a atualização dando certo ou não, não há sessão no servidor, pedido de anúncio nem chamada ao canal de anúncios, mesmo depois de o Perfil já ter atualizado.

### 3.2 Resgate com erro desconhecido

O servidor credita, a resposta se perde com um erro que o app não conhece, e o jogador tenta de novo: **um crédito só**. Na 1ª vez o app mostra "Não foi possível confirmar o resgate", com o botão livre e o saldo antigo. Na 2ª o servidor responde `ALREADY_CLAIMED`, e o app recarrega e mostra o saldo certo. Se a virada do dia cair entre as duas, o segundo crédito é o do dia novo, que é legítimo.

### 3.3 Findings

#### SEC-R147-04 — Baixo — Dois textos ainda não descrevem todo o contato com o Google
- **O que já bate com o código:** no `formulario-de-dados.md`, o Perfil, a atualização única por sessão, a nova tentativa, o build sem bloco e o contato antes do consentimento; no `README.md` de release, os itens 7 e 11.
- **Onde falta:**
  1. `docs/release/formulario-de-dados.md` §1 fala em "dois momentos" e diz que o Perfil age "sem formulário". Falta o terceiro: **tocar em `Privacidade dos anúncios` abre o formulário do Google**.
  2. `docs/release/termos.md` §13 diz que o SDK trata dados "conforme sua política **e o seu consentimento**". O primeiro contato acontece **antes** de qualquer resposta. O texto não estava no escopo do #147, mas é público e contradiz o formulário.
  3. `05` §4.6 cita só EEA e Reino Unido. A página do Google lista também a Suíça, os estados regulados dos EUA e uma mensagem de controle de personalização para as demais regiões. O código já segue o SDK, então é só texto; a última opção interessa à decisão da LGPD (P-206).
- **Impacto:** declaração pública incompleta, se publicada assim. Nenhum dado a mais sai do app.
- **Correção (P-274):** MOB no formulário e no `05`; PO e advogado nos Termos, junto da P-64. **Condição de release** pelo item do consentimento do A6.

#### SEC-R147-01 — Info — A atualização vale enquanto o processo viver
- **Onde:** `core/ads/consent_gateway.dart:58` e `:138`.
- **Cenário:** o app fica dias em segundo plano. Nesse tempo o jogador viaja para a EEA, ou o PO publica a mensagem no AdMob. O Perfil não mostra o botão.
- **Impacto:** o ponto de entrada exigido pelo Google some até o jogador ver um vídeo ou reiniciar o app. É raro, e o anúncio não é afetado.
- **Correção (P-272, MOB):** a atualização vence depois de um prazo, por exemplo 24 h. Inverter `SEC_R147_01_*`.

#### SEC-R147-02 — Info — Perfil e vídeo juntos ainda mandam duas atualizações
- **Onde:** `consent_gateway.dart:69` e `:139`. O caso já estava na P-215 (e); o #147 só juntou as do próprio Perfil.
- **Impacto:** a documentação do Google não diz se duas atualizações convivem. Se a do vídeo falhar, o jogador lê "responda ao aviso de privacidade" sem ver aviso nenhum. Falha fechada, sem anúncio indevido.
- **Correção (P-272, MOB):** o `gather()` e o Perfil esperam a mesma atualização em voo. Isso elimina o caso (e) da P-215 sem precisar de aparelho. Inverter `SEC_R147_02_*`.

#### SEC-R147-03 — Info — Vídeo, compra e equipar com erro desconhecido não avisam o jogador
- **Onde:** `rewards_controller.dart:274` e `:304`; `shop_controller.dart:154` e `:185`. **Anterior ao #147**, que cobriu o resgate e os dois `load()`, como a P-248 pedia.
- **Cenário:** o vídeo foi visto até o fim e a primeira consulta ao status falha com erro do Keychain/Keystore. As consultas param e a tela volta sem aviso. O crédito do servidor só aparece quando o status for recarregado.
- **Impacto:** só exibição. A tela destrava, nada é creditado ou debitado a mais, e a compra repete a mesma chave (testado: um débito).
- **Correção (P-273, MOB):** `on Object` na consulta do vídeo, em `watchVideo()`, em `buy()` (mantendo a chave) e em `equip()`. Inverter `SEC_R147_03_*`.

## 4. Os testes dos PRs provam as correções?

Cada mutação foi rodada em cópia da árvore, contra os testes que já estavam na `main` e contra os desta revisão.

| Mutação | Testes da `main` | Testes novos |
|---|---|---|
| **Backend (#146)** | | |
| `sku` volta a conferir só o tamanho: na compra; no equipar | pega; pega | pega; pega |
| Formato por regex com `$` (aceita `\n` no fim); por `IsLetterOrDigit`; sem limite de tamanho | pega as 3 | pega as 3 |
| **Consulta ao banco antes de validar o `sku`** | **não pega** | pega |
| `503` sem log | pega | pega |
| **Log em toda recusa do equipar** | **não pega** | pega |
| **Outra linha de log com o `sku`; jogador no escopo do log** | **não pega nenhuma** | pega as 2 |
| **App (#147)** | | |
| O vídeo aproveita a atualização do Perfil em vez de refazer | pega | pega |
| Falha, ou falta de resposta, conta como atualização feita | pega as 2 | pega a 1ª |
| Sem a guarda do bloco de anúncio | pega | não cobre |
| Atualização em voo não dividida; nunca limpa | pega as 2 | não cobre |
| Nunca marca a sessão como atualizada | pega | pega |
| Guarda o requisito em vez de reler do SDK | pega | pega |
| Lê o requisito sem esperar a atualização | pega | não cobre |
| `canRequestAds` com erro vira liberado | pega | pega |
| Resgate sem `on Object`; desfecho desconhecido vira "resgatado" | pega as 2 | pega as 2 |
| `load()` das Recompensas e da loja sem `on Object` | pega as 2 | não cobre |
| **O aviso do resgate afirma o crédito** | **não pega** | pega |

**Sim, nas correções em si.** Das 25 mutações, as 5 que escapavam eram de propriedades em volta: a ordem "antes do banco" que o `03` §3.7 promete, o que mais vai para o log e o texto do aviso. O código da `main` está certo nas cinco; faltava o teste, e agora há.

## 5. Spec (`04`)

- **A6, item do consentimento:** continua **desmarcado**. Passam a constar como conferidas a P-249 e a parte do Mobile na P-250, e entra a P-274. Faltam a prova em aparelho, as decisões do PO e a Política.
- Nenhum outro item muda. A P-258 (#150) e a P-257 (#151) entraram na `main` durante a revisão, sem a revisão do Security. Os textos do A6 sobre elas, inclusive as condições de uso das guardas (D-109), ficam como estão até essa revisão.
- **Changelog:** D-113.

## 6. Testes desta revisão

| Arquivo | Testes | O que cobrem |
|---|---|---|
| `backend/tests/Limiar.Server.Tests/Security/Review146SecurityTests.cs` | 5 | `SEC_R146_01_*` (**documenta**); corpos malformados no Kestrel; recusa antes do banco; log do `503` com escopos; idempotência |
| `mobile/test/security/security_review_147_test.dart` | 9 | `SEC_R147_01` a `03` (**documentam**); requisito relido; vídeo com falha fechada depois do Perfil; falha e resposta tardia; resgate e compra com a resposta perdida |

Nenhum código de produção foi alterado.

## 7. Evidência

Executado neste ambiente, com .NET SDK 10.0.405, PostgreSQL 17 (Testcontainers) e Flutter 3.50.3:

- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release`, por projeto, tudo verde: Server 772 (767 da `main` + 5), Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14.
- `flutter analyze --fatal-infos --fatal-warnings`: `No issues found!`; `flutter test`: `+985: All tests passed!` (976 da `main` + 9).
- `check_ads_formats.sh --self-test` e `--source`: ok.
- **Mutações:** 10 no `ShopEndpoints.cs` (contra os testes da loja e os da D-107) e 15 no app (contra `core/ads`, `rewards`, `shop`, `profile` e as revisões anteriores), em cópias da árvore.
- **Documentação do Google** lida em 2026-12-22: "Set up UMP SDK" (AdMob, Flutter e Android) e "Available user message types" (Ajuda do AdMob).

**Não executado:**
- UMP nativo, formulários, ATT e captura de tráfego em aparelho (P-207, P-215): não há Android SDK, Xcode nem aparelho aqui. O UMP dos testes é o código Dart real do plugin sobre um canal simulado.
- Se o formulário de opções faz tráfego próprio ao abrir (SEC-R147-04, item 1): só a P-215 pode dizer.

## 8. O que falta para a M4-T16, do lado do Security

A P-261 sai da lista. Restam:

| O quê | Quem | Item do A6 |
|---|---|---|
| **Revisão pós-merge do #150** (P-258, corrigida na `main`), com as condições de uso das guardas no A6 | SEC | build de produção |
| **P-276** (aberta): segundo a sessão da P-258, o `check_ads_formats.sh --binary` reprova o app atual, por 10 classes que o próprio SDK mantém no snapshot. Não foi reproduzido aqui. Se confirmar, a evidência (d) não sai como o A6 pede, e falta decidir o que a busca proíbe | SEC (decisão) + MOB | build de produção |
| 1º build real, com a saída do `--binary` e do Gradle anexada (P-209 c) | MOB + PO | build de produção |
| IDs reais do AdMob, no app e no servidor (P-113) | PO | build de produção |
| Prova em aparelho (P-207, P-215), LGPD e mensagens do AdMob (P-206), Política de Privacidade (P-64, P-250) e textos da P-274 | PO + MOB | consentimento |
| **Revisão pós-merge do #151** (P-257, corrigida na `main`) | SEC | reação à INV-02 |
| Alerta disparado no staging (P-190) | PO | reação à INV-02 |
| `smoke.sh` e `verify-roles.sh` no ambiente real; amostra dos logs; `DevAuth` e chave de produção | PO + SEC | TLS, `/admin`, papéis, logs, tokens |
| Conferir a evidência do SSV (LED-02, LED-03, assinatura e nonce) e marcar | SEC, na própria M4-T16 | SSV |

A P-271, a P-272 e a P-273 não bloqueiam o release.

## 9. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-271 | SEC-R146-01: `415` para `charset` diferente de `utf-8` nas rotas da loja | Info | BE | — |
| P-272 | SEC-R147-01 e 02: a atualização do UMP vence depois de um prazo, e Perfil e vídeo dividem a que está em voo | Info | MOB | — |
| P-273 | SEC-R147-03: vídeo, compra e equipar avisam e seguem com erro desconhecido | Info | MOB | — |
| P-274 | SEC-R147-04: textos do formulário §1, do `05` §4.6 e dos Termos §13 | Baixo | MOB (formulário, `05`) + PO/advogado (Termos) | release (A6, consentimento) |
| P-261 | **resolvida neste PR** | — | — | — |
| P-246 a P-249 | **conferidas pelo Security** | — | — | — |
| P-250 | parte do Mobile **conferida**; falta a Política (P-64) | Baixo | PO/advogado | release |

A P-275 não foi usada.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-113 | Revisão pós-merge do #146 (aprovado) e do #147 (aprovado com condições de release), sem veto; SEC-R146-01 e SEC-R147-01..04; P-271..P-274; `04` A6 (item do consentimento); testes `Review146SecurityTests` e `security_review_147_test` | Security & Anti-Cheat |
