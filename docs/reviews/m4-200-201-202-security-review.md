# Revisão de segurança: #200 (backup só cifrado), #201 (cache de saldo e limite do lobby) e #202 (tradução fora do hub)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-165
**SHAs revisados:** #200 em `4ccb485` e, com a correção, em `c723938`; #201 em `9823883`; #202 em `293119b`. O PO mergeou os três em 2026-12-23, exatamente em `c723938`, `9823883` e `293119b`.

| PR | Entrega | O que foi lido |
|---|---|---|
| #200 | P-118 (SEC-M4L2-04): o `pg_dump.sh` só envia para um remoto `crypt` | o diff inteiro, os scripts de backup e restauração, o job do CI |
| #201 | P-119 em parte (SEC-M4L2-05 c, SEC-M4L2-08, SEC-R141-03) | o diff inteiro, o `LedgerService`, o `ShopStore`, o `Program` e as chamadas do app às rotas do lobby |
| #202 | P-04 (SEC-T12-01): o hub sem `Engine.Hand` | o diff inteiro, o `TableHub`, o `TableGateway` e o leitor de IL |

**Critérios:** regras de ouro 1, 3, 5 e 8; `04` A1, A2.2, A2.3 e A4; `03` §3.3, §3.7 e §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1** | SEC-R200-01, **corrigido** no próprio #200 |
| Info | **1** | a P-482, que o autor do #201 já tinha registrado, **aceita** |

| PR | Veredito |
|---|---|
| **#200** | **Aprovado** em `c723938`, depois da correção |
| **#201** | **Aprovado** |
| **#202** | **Aprovado.** Fecha o SEC-T12-01 |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** os três já estão na `main`; falta só este PR.

**`AGENTS.md` §7.6:** o #200 (Sonnet 5.6 · medium) e o #202 (Sonnet 5.6 · high) não contam como ocorrência: nenhum finding Médio ou maior.

## 2. #200: backup só cifrado

### SEC-R200-01 — Baixo, corrigido: variável de ambiente com hífen passava pela checagem

O rclone mantém o hífen do nome do remoto na variável de ambiente, e o `compgen -e` do bash não lista nomes assim. Com o nome que o `infra/README.md` recomenda, `limiar-crypt`:

| Variável no ambiente | Resultado em `4ccb485` |
|---|---|
| `RCLONE_CONFIG_LIMIAR-CRYPT_NO_DATA_ENCRYPTION=true` | dump **em claro** no destino, com "cópia remota conferida" (rclone 1.60.1 e 1.76.1) |
| `RCLONE_CONFIG_LIMIAR-CRYPT_TYPE=alias` | o mesmo, só no 1.60.1 |
| `RCLONE_CRYPT_PASSWORD` | cifrado com outra senha: a do cofre não abre |
| `RCLONE_CRYPT_REMOTE` | enviado a outro destino |

O teste do PR usava `RCLONE_CONFIG_LIMIAR_CRYPT_…`, que o rclone ignora, então passava sem cobrir o caso.

**Por que Baixo:** só quem já tem acesso à VPS define a variável. **Correção (`c723938`):** os nomes vêm do `env -0`, e toda `RCLONE_CRYPT_*` é recusada. Refeitas as tentativas nas duas versões, nenhuma passa; os casos novos do teste falham contra o script anterior.

### O que foi conferido

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Recusa antes do dump | certa | teste do PR; mutações |
| Outras formas de contornar | nenhuma manda dado em claro | cerca de 35 tentativas em cada versão: chave ou seção repetida, maiúsculas, aspas, valor inválido, espaços, vírgula no caminho, `alias`, remoto na linha, `crypt` sem senha |
| Falha fechada | certa: `rclone.conf` ausente ou ilegível, simulação (`RCLONE_DRY_RUN`) e filtro no ambiente dão erro | tentativas |
| Segredos | nenhum no log nem na linha de comando do rclone | teste do PR; leitura |
| Restauração | "Restauração ok" com 50 contas, de um `crypt` recriado só com a senha e o sal. Com o sal errado, nada aparece; o arquivo ainda cifrado é recusado | ponta a ponta, PostgreSQL 17 e `restore-test.sh` |
| README | certo: senha e sal no cofre antes de tudo, e a prova em outra máquina | leitura |
| `ci-backend.yml` | só um job novo, sem permissão nem segredo | leitura |

Um `crypt` sem sal (`password2`) é aceito: os dados vão cifrados pela senha, e o roteiro pede os dois.

## 3. #201: cache de saldo e limite do lobby

| Afirmação do autor | Conclusão | Como foi conferido |
|---|---|---|
| Valor velho nunca fica por cima de um novo | certo | modelo com início, efeito no banco e chegada sorteados: 4.000 sementes; e a prova pela leitura |
| O cache só muda depois do COMMIT | certo | teste do PR; leitura |
| Toda operação tira a marca antes de ir ao banco | certo, mas **nenhum teste do PR pegava** a marca depois. Coberto agora, para a compra e as seis operações da carteira | teste novo; mutação |
| O cache termina igual ao banco | certo com compra, repetição, login diário, leitura, buy-in, recompra, estorno e cash-out ao mesmo tempo | teste novo, 30 contas |
| Nenhum débito depende do cache | certo, com o cache errado para mais e para menos. O único leitor é o `RebuyOffer.walletBalance` | teste novo |
| A releitura não vira carga | certo: 30 compras repetidas e 120 leituras da mesma conta ao mesmo tempo deram de 29 a 32 releituras | medição |
| O limite é da conta | certo: outro token, outro aparelho ou outro `X-Forwarded-For` não dão balde novo, e pedido sem JWT não gasta o de ninguém | teste novo |
| Um jogador normal não chega a 120/min | certo: 3 pedidos por volta ao lobby e 1 ao abrir a loja, sem repetição automática. São 40 idas e voltas ao lobby num minuto | leitura do app |

**P-482, Info, aceita:** se a resposta de um COMMIT se perde, ou se a releitura falha, a oferta de recompra mostra o saldo anterior até a próxima leitura ou movimentação. Nenhuma ficha muda.

**P-483 (Baixo, MOB), confirmada pela leitura do `lobby_flow.dart`:** ao voltar da mesa, o app não relê o saldo.

**Para o QA, sem pendência:** o comentário do `HttpProbe` (`Limiar.LoadTest`) ainda diz que as rotas do lobby não têm limite. A sonda faz 5 pedidos/s somando os usuários, então só chega a ele com um usuário só.

## 4. #202: tradução fora do hub

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Comportamento igual | **idêntico**: respostas, códigos, comandos entregues à mesa, ordem e logs | a mesma sequência sorteada contra a `main` e contra o PR: 2.800 chamadas, válidas e malformadas, com repetição de `commandId`, limite e erro do gateway; nenhuma linha diferente |
| `STALE_TURN` | igual: mesma leitura do estado, mesma ordem | leitura; mutação |
| Hub sem `Engine.Hand` | certo. Do motor, só resta `Engine.Table`; o `Engine.Betting` também saiu | segundo leitor, sobre os metadados crus do assembly |
| O hub não ganhou acesso a cartas | certo: o `ClientHandCommands` recebe e devolve só contrato, `Guid` e `Engine.Table` | leitura; teste novo |
| Autoteste do leitor de IL | não enfraquecido: a amostra tem a forma da violação antiga, e o segundo alvo está no assembly real | mutação |
| Mapeamento dos comandos | certo. A troca de `Hit` por `Stay` não era pega pelos testes de hub e ponta a ponta; agora é | teste novo; mutação |

## 5. Mutações

| PR | Mutação | Pega por |
|---|---|---|
| #200 | sem a checagem; sem a de variáveis; sem `no_data_encryption`; sem o tipo; sem o formato do nome; `check` sem `--download` | teste do PR, nas 6 |
| #201 | aceitar sempre o que chega; ordem pela marca, não pela chegada; descartar sem reler; reler uma vez só | testes do PR e desta revisão |
| #201 | compra sem avisar o cache | testes do PR e desta revisão |
| #201 | marca tirada **depois** do banco, na compra e na carteira | **só** o teste desta revisão |
| #202 | `TableGateway` volta a ler a mão; leitor de IL cego para métodos e campos | testes do PR e desta revisão |
| #202 | sem a comparação do `handId` | teste de hub que já existia |
| #202 | `Hit` vira `Stay` | **só** o teste desta revisão |

## 6. Spec (`04`)

- **A2.2 item 3:** sem exceção. **A2.3:** o backup remoto só sai cifrado.
- **A4:** limite do lobby e a regra do saldo em cache.
- **A6:** nenhum item marcado. Item novo, desmarcado: backup cifrado no ambiente real (P-98).

## 7. Testes e evidência

- **Antes do merge** (`main` em `f03fcaa` + os três SHAs + os testes daqui): build sem avisos e 1.550 testes verdes localmente, nenhum pulado, com PostgreSQL 17 real; `test-pg-dump.sh` e `test-integrity-watch.sh` verdes.
- **Depois do merge** (`main` em `77d2ca6`, com os três, + os testes daqui): o mesmo resultado, 1.550 verdes e nenhum pulado.
- **CI** verde em `c723938`, `9823883` e `293119b`.
- **Testes desta revisão:** `Review201SecurityTests` (14) e `Review202SecurityTests` (2).

**Não verificado:** nada rodou em VPS, staging nem produção. O backup não foi testado com um provedor real (P-98), e o crédito de anúncio só foi conferido por leitura no cache de saldo.

## 8. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-118 | SEC-M4L2-04: backup sem cifra | Baixo | BE + PO | **fechada** no merge do #200; o ambiente real fica na P-98 |
| P-04 | SEC-T12-01: hub com `Engine.Hand` | Médio | BE | **fechada** no merge do #202 |
| P-119 | SEC-M4L2-05 c, SEC-M4L2-08 e SEC-R141-03 | Info | BE | essas partes **fechadas** no merge do #201; seguem 06, 07, 09 e 10 |

P-492 a P-496 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-165 | Revisão do #200, do #201 e do #202: os três aprovados, sem veto; SEC-R200-01 (Baixo) corrigido no #200; `04` A2.2, A2.3, A4 e A6; testes `Review201SecurityTests` e `Review202SecurityTests` | Security & Anti-Cheat |
