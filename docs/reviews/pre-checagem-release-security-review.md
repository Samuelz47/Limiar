# Pré-checagem do release (parte da M4-T16)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-26 · **Decisão:** D-224 · **Base:** `main` em `e4ebd80`

**Resultado:** nenhum achado Crítico ou Alto e nenhum veto. O checklist A6 passa de 8 para **9 itens provados, de 24** (já com o item novo do IPv6). A M4-T16 continua aberta: o que falta é, quase todo, prova em aparelho, VPS ou loja.

**Bloqueia o release hoje:**
1. **Venda de fichas:** a guarda do build aceita `prod` sem os dados do vendedor (P-655) e a compra em dúvida não tem comando de suporte (P-659). As duas estão neste lote.
2. **IPv6 na borda (P-691):** pode fazer todos os jogadores em IPv6 dividirem o mesmo limite. Não está provado; a conferência é um comando na VPS.
3. **As provas do §1.2**, que só o PO consegue fazer.

## 1. Checklist A6

### 1.1 Provado agora

| Item | Evidência |
|---|---|
| PROJ-01..07 | `Limiar.Server.Tests` verde (1.446 testes) |
| Teste de arquitetura | `ArchitectureTests` e `ArchitectureSecurityTests` verdes |
| Frames de WebSocket revistos | Revisão da M2-T12; os `FrameCaptureTests` seguem verdes. Não refiz a leitura à mão |
| `CHECK` e `UNIQUE` | `SchemaTests` e `LedgerPgSecurityVerificationTests` verdes |
| **Verificação SSV (marcado agora)** | Válida, inválida, replay e nonce vencido: `SsvVerifierTests` e `AdsEndpointsTests`. Mutação: aceitar qualquer assinatura ou nonce vencido derruba os testes. Tirar as duas primeiras barreiras do replay **não** derruba o `LED_02`, porque o `UNIQUE` do banco ainda segura o crédito. É a verificação no nosso servidor; o SSV real do Google é a letra (f) do item do AdMob |
| Papéis do banco no repositório | `DbRolesTests` verde; `verify-roles.sh` "Tudo ok." num ensaio com o `docker-compose.yml` de produção |
| P-146, P-162 e P-111 | Testes invertidos verdes |

### 1.2 Falta prova fora do repositório

| Item | Já provado aqui | Prova que falta | Quem |
|---|---|---|---|
| Logs sem carta nem token | Testes novos (§2, P-14) e amostra de 19 mãos no ensaio, em `Production`: 0 token, 0 chave, 0 `deviceId`, 0 carta | Na VPS: `docker compose logs api \| grep -cE 'eyJ\|access_token'` dá `0`, mais uma leitura de 200 linhas e do 4107/4108 | PO roda, Security lê |
| TLS e só WebSocket | `smoke.sh` verde no ensaio com o Traefik e as rotas do repositório; `negotiate` só oferece `WebSockets`; long polling direto na api dá `404` | `./smoke.sh` colado, contra o domínio que o app publicado usa. A saída guardada é de 2026-12-07, na borda antiga (Caddy) | PO |
| `/admin/*` só por dentro | 18 variantes de caminho pela borda (caixa, `//`, `%61`, `..`, `%2F`, `;`, `\`): nenhuma chega à rota | As duas linhas do `/admin` no mesmo `smoke.sh` | PO |
| `DevAuth` e ambiente | A api **recusa subir** em `Production` com `DevAuth` ligado, com token de tester, sem crash recovery ou com `Jwt__Key` curta; `/dev/token` dá `404` | `grep ASPNETCORE_ENVIRONMENT .env` = `Production` na produção | PO |
| Tokens de tester | Teto de 30 dias na ferramenta e no servidor; nenhum JWT nem chave privada nos arquivos do repositório | `Jwt__Key` de produção diferente da do staging, comparada por hash | PO |
| Papéis do banco no ambiente real | Script e guarda da partida, acima | `verify-roles.sh` na VPS de produção | PO |
| Backup cifrado | `test-pg-dump.sh` verde | O roteiro da P-98 em produção | PO |
| Reação à INV-02 | `Inv02ReactionTests` e `test-integrity-watch.sh` verdes; no ensaio, contadores em 0 e fichas conservadas (Σ 1.800.000) | Alerta disparado no staging (P-190) | PO |
| AdMob | `--self-test` e `--source` verdes | Letras (d) a (h) | PO e Mobile |
| Consentimento | `consent_test.dart` verde | P-206, P-207 e P-215 em aparelho | PO |
| Conta salva e exclusão | ACC-01..14 e DEL-01..10 verdes | P-630, P-631, P-541; os dois ⏳ da Política saem quando a P-541 for ligada | PO |
| Idade na abertura | MOB-08 em Kotlin (job `android-apk` do CI, verde na `main` em `2705fc5`) e MOB-09 a 12 verdes | MOB-08 em Swift no Xcode (P-631) e aparelho nas duas lojas (P-598) | PO |
| Trava de restauração | `RestoreHoldTests`, `DeletionListTests` e `test-deletions.sh` verdes; SEC-R572-01 e 02 fechados | O ensaio no staging descrito no item | PO |
| IP real na borda, IPv4 e IPv6 (item novo) | Só leitura | §4, SEC-PRE-01 | PO |

### 1.3 Reprovado

| Item | Motivo |
|---|---|
| Compra de fichas | `check_release_defines.sh` responde OK a um `prod` sem `SELLER_DOCUMENT` nem `SELLER_ADDRESS` (conferido; P-655), e a compra em dúvida não tem saída (P-659). Os IAP estão verdes, menos a **IAP-08**, que não tem teste próprio (já registrado no B2). Mesmo com os dois corrigidos, faltam a P-621 e a P-569 |

## 2. Pendências decididas

| Pendência | Decisão | Por quê |
|---|---|---|
| **P-14** (SEC-H46-02) | **Fechada** | Nenhuma exceção que sobe do hub leva texto do cliente. `P_14_client_text_never_reaches_the_production_log` manda texto hostil em todos os métodos, com o banco no ar e fora dele, e lê a linha inteira do log, com a exceção. Com um vazamento posto de propósito (no 4101 e numa exceção do Matchmaker), ele falha. O REST tem teste igual. A regra entra no `04` A4 |
| **P-141** | **Aceita como está** | O que fica só em memória é a recusa a repetir, não dinheiro: o débito está no ledger e no escrow. `P_141_…` mata o processo com o estorno pendente: o recovery devolve tudo, a repetição do comando nunca responde "aplicada" nem debita de novo, e a soma das fichas não muda |
| **P-652** | **Risco aceito na v1.0**; melhoria barata na P-690 | Confirmado: do IP do container do site, `/admin/integrity` e `/admin/drain` respondem `200`. A borda e o filtro de IP não protegem contra um vizinho; o que protege é o site ser um Caddy só de leitura, sem privilégio, sem entrada de usuário e sem a pasta das versões antigas exposta (conferido). O pior efeito é encerrar as mesas no fim da mão, com as fichas devolvidas, até a api ser reiniciada. Nenhum dado de jogador sai |

## 3. Lote D-213: o que entrou sem segunda revisão

| PR | Conferido até | Entrou depois | Veredito |
|---|---|---|---|
| #250 | `4b3eed5` | `64ccc7f`: correções de SEC-R250-01 a 15 (só texto) | **Aprovado** em `64ccc7f` |
| #251 | **nunca passou pelo Security** | O PR inteiro (`22ac9ea`, `801294e`, `ebbe1d0`) | **Aprovado** em `ebbe1d0`. Fora da pasta no ar nada é servido; container sem escrita; valores do vendedor fora do git e do log |
| #252 | `a5b85ca` | `875f811` (SEC-R572-08 a 10) e o merge `cbad8f7`, que mudou o roteiro do staging | **Aprovado** em `155c115`; SEC-PRE-02 fica para depois. Repor a checagem antiga da lista derruba o `test-deletions.sh` |
| #253 | `09acc3b` | `a4cd577`, `be1d8a8`, `67bb284`, `d6902cf` (SEC-R253-11 a 15) | **Aprovado** em `d6902cf`; SEC-PRE-04 é do texto. Quatro mutações na regra das cobranças soltas, todas pegas |
| #254 | `d72df2d` | Nada | Sem diferença |
| #255 | `e1d5fc5` | `6fa33c8` (SEC-R255-04) | **Aprovado** em `6fa33c8`. O alerta sai uma vez por hora, sem número de transação, e o monitor lê o 4802; a mutação é pega |

Nenhum merge na `main` trouxe mudança própria.

## 4. Achados novos

| ID | Sev. | Achado | Correção sugerida |
|---|---|---|---|
| SEC-PRE-01 (P-691) | Médio, **não provado** | O staging tem `AAAA`, e a `edge-limiar` só tem IPv4. Se o container da borda não tiver IPv6 em nenhuma rede, o Docker entrega a conexão IPv6 com o IP do gateway, e a api vê **todos** os jogadores em IPv6 como um só: 10 pedidos de login por minuto e **3 contas novas por dia para todos eles**, sem sentar juntos e com falso sinal de multi-conta. Também derruba a 2ª barreira do `/admin` (a 1ª, na borda, segue valendo) | Conferir na VPS: `docker inspect coolify-proxy --format '{{range .NetworkSettings.Networks}}[{{.GlobalIPv6Address}}] {{end}}'`. Se todos vierem vazios, tirar o `AAAA` do domínio da api resolve na hora; a alternativa é ligar IPv6 na rede da borda |
| SEC-PRE-02 (P-692) | Baixo; **corrigido no #259**, conferido em `3328e83` | `release-restore-hold.sh`: com a senha do `crypt` errada, o rclone responde "pasta não existe" (código 3), igual a "nunca houve lista". Com `--sem-lista-mais-nova` e sem lista na VPS, o banco é liberado e quem excluiu a conta volta. Reproduzido. Precisa de dois erros do operador | Antes de aceitar "sem lista", exigir que o destino mostre ao menos um arquivo legível do backup; senão, tratar como ilegível |
| SEC-PRE-03 (P-690) | Baixo | O `/admin` aceita qualquer IP privado, mas o drain e o monitor chamam por `127.0.0.1`, de dentro do container | `AdminEndpoints.IsInternal` só com loopback. Fecha a P-652 e a parte do `/admin` da SEC-PRE-01 sem mexer em rede. Inverter `P_652_…` |
| SEC-PRE-04 (P-693) | Baixo; **corrigido no #258**, conferido em `7c4d71e` | Os Termos §5 dizem que "o que foi pago é entregue" tem **duas** exceções. O `03` §3.9.6 tem mais: abertura desconhecida, oferta paga por cadastro errado e quantidade diferente de 1 | Acertar junto da P-659, que define a saída desses casos |
| SEC-PRE-05 | Info | `infra/README.md` e `limiar.caddy` ainda dizem que só o proxy e a api estão na `edge-limiar` | Acertar com a P-690 |

## 5. Como repetir

- `dotnet test -c Release` em `backend/`: 1.936 testes, 0 falhas, mais os 6 novos em `Security/PreReleaseLogAndAdminTests.cs`.
- `flutter analyze` e `flutter test` (Flutter 3.50.4): 1.535 testes, 0 falhas.
- `infra/backup/test-pg-dump.sh` (inclui o `test-deletions.sh`) e `infra/monitor/test-integrity-watch.sh`: verdes.
- Ensaio: `infra/docker-compose.yml` em `Production`, com PostgreSQL 17 e Traefik 3.6 com `infra/traefik/`. As imagens da api e da migração foram montadas à mão a partir do mesmo código, porque o build do Docker não acessa o NuGet neste ambiente.

## 6. Incidente nesta checagem

Um comando do ensaio saiu pelo proxy da máquina e chegou ao **staging real**, contra a regra do lote. Ele criou uma conta guest sem uso (`01af0aa8-99f7-431d-b64f-1fa06b1cea41`), renovou o acesso duas vezes, leu `/api/me`, abriu e fechou um WebSocket e pediu `/dev/token`. Nada de `/admin`, mesa, compra ou SQL. Os tokens não foram gravados. O Orquestrador foi avisado na hora, e o ensaio passou a usar um domínio `.invalid`. Essas respostas não contam como evidência aqui.

## 7. Não provado

- Nada rodou em aparelho, em loja nem no Xcode.
- A SEC-PRE-01 é leitura da configuração e do comportamento conhecido do Docker: este ambiente não tem IPv6.
- A amostra de log é do ensaio, não de jogadores reais.
