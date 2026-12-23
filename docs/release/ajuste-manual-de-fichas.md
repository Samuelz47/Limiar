# Ajuste manual de fichas e fila do anti-abuso

Roteiro do operador (o PO, na VPS) para dois casos:

- **§1 a §8:** chegou o alerta **4404** ou **4401** e há fichas que o servidor não vai acertar sozinho (P-152).
- **§9:** revisar as flags do anti-abuso (P-156).

As regras por trás estão em `docs/04` A5 e A7 e em `docs/03` §5. Os SQL estão em `docs/qa/`:

| Arquivo | Faz | Grava? |
|---|---|---|
| `ajuste-manual-diagnostico.sql` | Mostra as mesas com diferença, ou uma mesa por dentro | não |
| `ajuste-manual.sql` | Credita ou debita uma conta por causa de uma mesa | só com `confirmar=SIM` |
| `ajuste-manual-desfazer.sql` | Desfaz um ajuste com outro lançamento | só com `confirmar=SIM` |
| `ajuste-manual-encerrar.sql` | Registra que o pendente fica sem ajuste; não mexe em ficha | só com `confirmar=SIM` |
| `fila-anti-abuso.sql` | Mostra a fila, ou uma flag por dentro | não |
| `fila-anti-abuso-decidir.sql` | Registra a decisão sobre uma flag | só com `confirmar=SIM` |

## 1. Antes de começar

**Quem roda:** só o operador da VPS.

**Papel do banco: `limiar_app`, sempre.** Ele tem tudo de que o roteiro precisa e não consegue apagar nem alterar linha do ledger, nem desligar a trava que impede isso. Não use `limiar_owner` nem `postgres`: eles conseguem.

Na VPS, cole isto uma vez por sessão. O comando `lim` roda um dos arquivos acima:

```bash
cd /srv/limiar/infra && git pull --ff-only
lim() { local f=$1; shift; docker compose exec -T postgres psql -X -q -U limiar_app -d limiar "$@" -f - < "../docs/qa/$f"; }
```

Três regras valem para tudo:

1. **Primeiro o ensaio.** Sem `confirmar=SIM`, o comando faz a conta, mostra o resultado e desfaz. Leia o resultado e só então repita com `-v confirmar=SIM`.
2. **`RECUSADO` quer dizer que nada foi gravado.** Não contorne com SQL escrito à mão: volte ao diagnóstico ou chame o Security.
3. **Caiu a conexão no meio?** Repita o mesmo comando. Se já tinha gravado, ele responde `JA APLICADO` e não muda nada.

## 2. Leia o alerta

Guarde o log antes de tudo, porque ele some quando o container da api é trocado (a cópia tem prazo: §10):

```bash
docker compose logs api > /root/limiar-api-$(date -u +%Y%m%dT%H%M%SZ).log
docker compose logs api | grep 'ALERTA INV-02'
```

Anote o id da **mesa** (na mensagem, depois de "mesa"). Depois ache a sua linha:

| A mensagem diz | O que é | Faça |
|---|---|---|
| 4401 `[INV-02-LEDGER]` … `ledger − escrow = N` | O ledger e a mesa divergiram; a mesa vai fechar | Espere fechar (§3) e diagnostique (§4) |
| 4401 com outro nome entre colchetes, ou 4402 | A mesa foi suspensa por outro motivo | O mesmo. Pode terminar sem nada a ajustar |
| 4404 `mesa X: N fichas para ajuste manual (ledger − escrow da mesa)` | O servidor já devolveu o que podia e sobrou N | §3 e §4 |
| 4404 `… assento S: N fichas … sem escrow` | A mesa dizia que o assento tinha N, mas não havia escrow | §3 e §4. **N não é o valor devido:** o valor sai do ledger da mesa |
| 4404 `… o escrow fica para o crash recovery` | O escrow ainda existe e volta no próximo boot | **Não ajuste.** Reinicie a api com o drain (`infra/README.md`, "Atualizar") e só então vá ao §4 |
| 4404 `ledger não conferido, diferença desconhecida` | Ninguém conferiu a mesa | §3 e §4. Pode não faltar nada |
| `longHeldSeats` (só no aviso do monitor, sem número 44xx) | Um assento passou de 5 minutos em quarentena ou retido: as fichas do jogador esperam o banco responder | **Não ajuste:** elas ainda voltam sozinhas. Veja se o banco está saudável e siga o §3. Este contador não cai até a api reiniciar; quem diz se **ainda** há assento parado são `quarantinedSeats` e `retainedSeats` |

**Não some alertas.** A mesma falta pode sair num 4404 do assento, noutro da mesa e noutro depois do reinício. O número que vale é o `pendente` do diagnóstico.

## 3. Quando NÃO mexer

O servidor ainda pode estar se corrigindo. Espere enquanto qualquer item for verdade:

- **A mesa ainda tem escrow** (`escrow_linhas` maior que 0, situação `ESPERAR`). Essas fichas ainda voltam sozinhas: quando a mesa fecha, quando uma quarentena, um estorno ou uma recompra incerta se resolve, no pedido seguinte do jogador ou no crash recovery do próximo boot. Ajustar antes paga em dobro. O `ajuste-manual.sql` recusa.
- **`quarantinedSeats` ou `retainedSeats` maior que 0** nos contadores. O banco está falhando para a api; resolva isso primeiro:
  ```bash
  docker compose exec -T api wget -qO- http://127.0.0.1:8080/admin/integrity
  ```
- **A api está subindo ou em laço de reinício.** O crash recovery roda antes de ela aceitar conexões. Espere `docker compose ps` mostrar `healthy`.

Se o escrow não sai depois de 10 minutos e a api está saudável, reinicie com o drain. O crash recovery devolve o que restar.

**Pare e chame o Security, sem ajustar,** se:

- `carteira_ok` for `f` no quadro D6 (a carteira não bate com o ledger dela; é outro bug);
- `explicada` for `f` no quadro D9 (há diferença fora das mesas);
- as chaves `crash:mesa:assento:mão:…` do quadro D2 tiverem **mãos diferentes** entre os assentos. Mão 0 de quem sentou por último é normal. O caso está em `docs/04` A7.3, "Conferir a mesa à mão", item 4;
- o `pendente` for negativo e você não achar a causa. É bug a investigar, mesmo depois de ajustado.

### Precisa parar o servidor?

**Não**, desde que a mesa não tenha mais escrow. Os motivos:

- O servidor nunca grava um saldo calculado na memória. Ele soma ou subtrai no banco, com a carteira travada. O ajuste usa a mesma trava, então um espera o outro e nada se perde. O jogador pode até estar noutra mesa.
- Uma mesa sem escrow já foi paga, e o id dela não é reaproveitado. O pendente não muda mais por conta do servidor.
- **Cache de saldo:** a api guarda o último saldo que viu e o mostra na oferta de recompra. Depois do ajuste, esse número pode ficar velho até o jogador abrir o lobby ou movimentar fichas. É só exibição: quem aceita ou recusa um débito é o banco. Não reinicie a api por isso.

## 4. Diagnóstico

```bash
lim ajuste-manual-diagnostico.sql                     # todas as mesas com diferença
lim ajuste-manual-diagnostico.sql -v mesa=<id>        # uma mesa
```

No quadro D1:

- `diferenca` = ledger − escrow, a conta do alerta;
- `ajustado` = o que já foi acertado à mão;
- **`pendente` = `diferenca` − `ajustado`: é o que falta tratar.**

| `pendente` | Significa | Próximo passo |
|---|---|---|
| 0 | Mesa limpa | Nada a ajustar. Registre no §8 que conferiu |
| positivo | Fichas debitadas que ninguém recebeu de volta | Achar o credor (abaixo) |
| negativo | Fichas pagas a mais (o ledger era menor que o escrow) | Achar quem recebeu a mais (abaixo) |

### De quem é, e quanto

Olhe o quadro **D5**: `devido_sugerido` = stack no fim da última mão + o que entrou depois − o que foi pago depois. Positivo: falta pagar. Negativo: recebeu a mais. Confira com as operações do D2:

| O que você vê | Quem e quanto |
|---|---|
| Um assento de jogador com `buyin` e **sem** `cashout` nem `crash` | Assento sem escrow. O dono recebe o `devido_sugerido` |
| Um `topup` sem `recusa`, e o pagamento do assento menor por esse mesmo valor | Recompra que ficou fora do escrow. O dono recebe o valor do `topup` |
| Um `cashout` ou `crash` maior do que o assento tinha | Excesso. O valor é negativo, da conta que recebeu |
| Quem falta é um assento `bot` | Não se ajusta: a banca não aceita ajuste manual na v1.0. Encerre (§6) |
| O jogador saiu **no meio** de uma mão que foi anulada, e a falta é o que ele tinha no pote | Por padrão, não se devolve na v1.0 (voto do Security na P-79; falta o do Game Designer). Encerre (§6) |

**Só siga se a soma dos `devido_sugerido` for igual ao `pendente`.** Antes de desistir, confira:

- **A última mão foi anulada?** O 4401 diz "o fim da mão não foi gravado no escrow". Use a mão anterior: acrescente `-v ate_mao=<número da mão − 1>`.
- **D5 vazio?** A mesa não tem mão no histórico (elas somem 30 dias depois). Faça a conta pelo D2: entradas menos pagamentos de cada assento. Só serve se a mesa não jogou nenhuma mão.

Se ainda não fechar, não chute: mande ao Security a mesa, o D1, o D2 e o D5.

## 5. Ajustar

Uma conta por comando. `valor` é positivo para creditar e negativo para debitar.

```bash
lim ajuste-manual.sql -v mesa=<id> -v conta=<uuid> -v valor=<fichas> \
  -v alerta=4404 -v operador=po -v motivo='recompra de 100 ficou fora do escrow'
```

É o ensaio. Confira na linha `AJUSTE`: a conta, o valor, o saldo antes e depois, e o pendente antes e depois (0, se for a única conta). No quadro, `carteira_ok` tem de ser `t`. Está certo? **Confirme** repetindo o comando com mais uma opção:

```bash
lim ajuste-manual.sql -v mesa=<id> -v conta=<uuid> -v valor=<fichas> \
  -v alerta=4404 -v operador=po -v motivo='recompra de 100 ficou fora do escrow' -v confirmar=SIM
```

Depois rode o diagnóstico da mesa outra vez: `situacao` tem de ser `limpa`.

- **`alerta`** é `4401`, `4404` ou `consulta` (achou no diagnóstico, sem alerta).
- **`motivo`** fica no banco para sempre: 10 a 500 caracteres, sem dado pessoal.
- **O que é gravado**, tudo junto ou nada: o saldo, a linha `admin_adjust` do ledger e o registro com motivo e operador (em `security_flags`, tipo `manual_adjust`).
- **Chave:** `adjust:{mesa}:{conta}:{n}`, com `n` = 1. Só use `-v n=2` para um segundo ajuste da mesma conta na mesma mesa.

**Debitar um jogador** (`valor` negativo) é decisão sua. Ele não fez nada errado e pode já ter gasto as fichas. O saldo nunca fica negativo: debite no máximo o saldo e encerre o resto (§6), ou encerre tudo sem cobrar.

**O que continua diferente depois do ajuste, e é esperado:**

- A coluna `diferenca` e a conferência do próprio servidor não mudam, porque ele não conta o `admin_adjust` como movimento da mesa. Se sair outro 4404 da mesma mesa, olhe o `pendente`: em 0, não há nada a fazer.
- A consulta A1 de `economy-queries.sql` segue com `ok = f` e a mesma `diferenca`. Use o quadro D9: `explicada = t` diz que toda diferença do sistema está nas mesas listadas.

## 6. Encerrar sem ajustar

Para o pendente que não vai ser acertado (bot, mão abandonada, débito que você não quis cobrar). Não mexe em ficha; só deixa a decisão escrita e tira a mesa da lista de `TRATAR`.

```bash
lim ajuste-manual-encerrar.sql -v mesa=<id> -v pendente=<valor do D1> -v operador=po -v motivo='fichas de bot'
```

Confira e **confirme** repetindo com `-v confirmar=SIM`.

## 7. Desfazer um ajuste errado

Nunca se apaga linha do ledger: o conserto é outro lançamento, de valor contrário. A chave do ajuste está no quadro D7.

```bash
lim ajuste-manual-desfazer.sql -v chave=<adjust:mesa:conta:n> -v operador=po -v motivo='conta errada'
```

Confira e **confirme** repetindo com `-v confirmar=SIM`. O `pendente` volta ao que era. Para lançar o ajuste certo na mesma conta, volte ao §5 com `-v n=2`; em outra conta, `n` segue 1.

Se o jogador já gastou o crédito errado, o comando recusa. Não force: o crédito a mais fica no registro, e o Security decide.

## 8. Registrar e pedir a revisão

1. Rode o diagnóstico da mesa mais uma vez e guarde a saída **fora do repositório**, junto do log do §2 (a cópia tem prazo: §10):
   ```bash
   lim ajuste-manual-diagnostico.sql -v mesa=<id> > /root/limiar-ajuste-<id>.txt
   ```
2. Avise o Orquestrador com: a data, o EventId, o id da mesa, o pendente antes e depois, e os números dos registros (quadro D8). **Sem uuid de conta:** o repositório é público. Ele abre a pendência no `docs/STATUS.md`.
3. **O Security revisa todo ajuste e todo encerramento** depois de feito, pelos quadros D1, D2, D7 e D8. Na dúvida, peça a revisão antes de confirmar.
4. O ajuste corrige as fichas, não a causa. Todo 4401, e todo 4404 sem causa conhecida, precisa também de uma task de correção.

Restaurou um backup? O ajuste feito depois dele se perdeu. Rode o diagnóstico geral e refaça o que voltar como `TRATAR`.

## 9. Fila do anti-abuso

Uma flag é um **sinal**, não uma prova, e nada acontece com a conta por causa dela. Olhe a fila uma vez por semana: as mãos que servem de prova são apagadas 30 dias depois de terminarem.

```bash
lim fila-anti-abuso.sql                    # a fila; a primeira linha é a prova que vence antes (prova_ate)
lim fila-anti-abuso.sql -v flag=<número>   # uma flag: detalhe, contas, mãos que ainda existem, decisões
```

| Tipo | O que olhar |
|---|---|
| `chip_dump_suspect` | `from` entregou fichas a `to`? Muitos `folds`, `minStrength` alto e contas criadas juntas pesam contra. Se `autoFolds` é quase tudo, pode ser só alguém sem conexão |
| `soft_play_suspect` | O par nunca aumentou um contra o outro. Sozinho é fraco: olhe se há outra flag das mesmas contas |
| `afk_farm` | `removed`: a conta cai por tempo. `beneficiary`: ela ganha dos que caem. A segunda pesa mais |
| `guest_farm` | `device`: mesmo aparelho. `net`: mesma rede, que pode ser só uma casa ou uma escola |
| `ssv_invalid` | Anúncio recusado. Poucos por hora é ruído; muitos da mesma conta é tentativa de fraude |

Para guardar uma mão como prova antes de ela sumir (o arquivo tem cartas e contas: deixe-o fora do repositório e apague-o conforme o §10):

```bash
docker compose exec -T postgres psql -X -q -At -U limiar_app -d limiar \
  -c "SELECT summary FROM hand_history WHERE hand_id = '<hand_id>'" > /root/limiar-mao-<hand_id>.json
```

Registre a decisão. Primeiro o ensaio, depois o mesmo comando com `-v confirmar=SIM`:

```bash
lim fila-anti-abuso-decidir.sql -v flag=<número> -v decisao=improcedente -v revisor=po -v motivo='dois amigos, sem padrão'
```

| `decisao` | Efeito |
|---|---|
| `improcedente` | Sai da fila |
| `acompanhar` | Continua na fila, com a marca |
| `procedente` | Sai da fila. Avise o Orquestrador e o Security com o número da flag |

A flag original nunca muda. Mudou de ideia? Registre outra decisão: a última vale, e as anteriores ficam no histórico.

**`procedente` não suspende a conta nem tira ficha.** A v1.0 não tem procedimento aprovado para isso, então a medida é decidida caso a caso com o PO e o Security. Não use o ajuste de fichas como punição; ele só aceita valor que caiba no pendente de uma mesa.

## 10. Apagar as cópias

O log (§2), o diagnóstico (§8) e as mãos (§9) copiados para `/root` têm dados de jogadores e não somem sozinhos. A Política de Privacidade promete prazo para as mãos, e uma cópia esquecida passa dele.

**Apague quando o caso terminar**, ou seja, quando as duas coisas forem verdade:

- o Security terminou a revisão;
- a decisão final está gravada no banco: o ajuste ou o encerramento (quadro D8), ou a decisão da flag (quadro F4). `acompanhar` não é decisão final.

**Prazo máximo:** 30 dias depois de copiadas, mesmo com o caso aberto (decisão do PO em 2026-12-23, provisória). Este comando só lista as que já chegaram a 30 dias; não apaga nada:

```bash
find /root -maxdepth 1 -name 'limiar-*' -type f -mtime +29 -print
```

Veja o que há e apague **só os arquivos deste caso**. O `rm -i` pergunta antes de cada um; responda `y` para apagar:

```bash
ls -l /root/limiar-*
rm -i /root/limiar-api-<data>.log /root/limiar-ajuste-<id>.txt /root/limiar-mao-<hand_id>.json
```

Copiou algum deles para outro lugar (seu computador, uma mensagem)? Apague lá também. O registro no banco continua: motivo, operador, valores e decisão não dependem dessas cópias.
