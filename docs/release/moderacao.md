# Denúncias de Amigos: ver, decidir e responder

Roteiro do PO, na VPS. **Prazo: decidir cada denúncia em até 2 dias.** Só vale com o social ligado (`Social:Enabled`).

Nada aqui mexe em fichas, compras, partidas ou login. As regras por trás estão em `docs/03` §3.10.10.

## 1. Antes de começar

Na VPS, cole isto uma vez por sessão (na produção, troque `/srv/limiar` por `/srv/limiar-prod`):

```bash
cd /srv/limiar/infra
mod() { local f=$1; shift; case $f in listar|decidir|desfazer) ;; *) echo "mod: use listar, decidir ou desfazer"; return 1;; esac; ./conferir-ambiente.sh docker compose exec -T postgres psql -X -q -U limiar_owner -d limiar "$@" -f - < "../docs/release/moderacao/$f.sql"; }
```

Três regras:

1. **Primeiro o ensaio.** Sem `confirmar=SIM`, o comando mostra o que faria e não grava nada.
2. **`RECUSADO` quer dizer que nada foi gravado.** Leia o motivo e corrija o comando. Não escreva SQL à mão.
3. **Caiu a conexão?** Repita o mesmo comando. Se já tinha gravado, ele responde `JA DECIDIDA` e não muda nada.

## 2. Ver as denúncias

```bash
mod listar
```

```text
== Denuncias abertas (hora de Brasilia) ==
 abertas | com_prazo_vencido
---------+-------------------
       1 |                 0

-[ RECORD 1 ]---+------------------------------
denuncia        | 717749a6
prazo           | no prazo: faltam 43 h
aberta_ha       | 0 dia(s) e 5 h
motivo          | nome ofensivo
nick_denunciado | Exemplo_1
nick_anterior   | -
nick_agora      | Exemplo_1
contra_a_conta  | 2 denuncia(s), de 2 pessoa(s)
situacao        | ativa
```

- A primeira da lista é a mais antiga: comece por ela.
- `denuncia` é o código que você usa nos outros comandos.
- `nick_denunciado` é o nome na hora da denúncia; `nick_agora`, o de hoje.
- A lista não diz quem denunciou, de propósito.

Para ver tudo sobre a conta (outras denúncias e o que já foi decidido):

```bash
mod listar -v denuncia=717749a6
mod listar -v conta=<código da conta>     # quando é o jogador que escreve
```

## 3. Escolher a decisão

| Situação | Decisão |
|---|---|
| O nome é normal, ou só há uma denúncia de `assedio` ou `outro` sem nada que a sustente | `sem-acao` |
| O nome ofende, ameaça, é sexual, ataca um grupo ou finge ser o Limiar | `apagar-nick` |
| Já teve o nick apagado e voltou com outro ofensivo | `apagar-nick` **e** `suspender-social` por 7 a 30 dias |
| Várias **pessoas diferentes** denunciaram por `assedio` | `suspender-social` por 7 dias |
| Repetiu depois de uma suspensão | `suspender-social` por 30 dias ou `sem-prazo` |

Muitas denúncias de **uma** pessoa só não provam nada: pode ser briga entre dois amigos. Na dúvida, escolha a decisão mais leve. O jogo não tem conversa, então o que dá para conferir é o nome e a quantidade de pessoas.

O que cada uma faz:

- **`sem-acao`**: fecha a denúncia. A conta não muda e ninguém é avisado.
- **`apagar-nick`**: o nick some na hora (o anterior também), e o jogador fica 7 dias sem poder escolher outro. Aparece como "Jogador sem nick". Mude o tempo com `-v dias=30`.
- **`suspender-social`**: o jogador não envia nem aceita pedido de amizade e não troca de nick. Os amigos continuam a vê-lo na lista, sem nenhum sinal da suspensão, e podem removê-lo, bloqueá-lo ou denunciá-lo. Os pedidos que ele já tinha enviado somem para quem os recebeu enquanto a suspensão durar. Ele ainda pode remover, bloquear e denunciar. **Continua jogando normalmente.**

## 4. Decidir

Primeiro o ensaio:

```bash
mod decidir -v denuncia=717749a6 -v decisao=apagar-nick -v revisor=po -v motivo='nome ofensivo, conferido na lista'
```

```text
NOTICE:  DECISAO da denuncia 717749a6: apagar-nick (ate 07/01/2027 15:42)
== Como a conta fica ==
-[ RECORD 1 ]------------+-----------------------------
nick                     | -
social                   | normal
troca_de_nick            | travado ate 07/01/2027 15:42
outras_denuncias_abertas | 1

ENSAIO: nada foi gravado. Se esta certo, repita o comando com -v confirmar=SIM
```

Está certo? Repita com a confirmação no fim. Tem de sair `GRAVADO`:

```bash
mod decidir -v denuncia=717749a6 -v decisao=apagar-nick -v revisor=po -v motivo='nome ofensivo, conferido na lista' -v confirmar=SIM
```

Os outros casos, também com ensaio antes:

```bash
mod decidir -v denuncia=717749a6 -v decisao=sem-acao -v revisor=po -v motivo='nome comum, sem ofensa'
mod decidir -v denuncia=717749a6 -v decisao=suspender-social -v dias=7 -v revisor=po -v motivo='assedio, tres pessoas diferentes'
mod decidir -v denuncia=717749a6 -v decisao=suspender-social -v dias=sem-prazo -v revisor=po -v motivo='voltou depois de duas suspensoes'
```

- **Cada denúncia é uma decisão.** Se `outras_denuncias_abertas` não for 0, rode `mod listar` de novo e decida as que sobraram.
- **Saiu `AVISO: o nick mudou depois da denuncia`?** O nome de agora é outro. Se ele é aceitável, o problema já acabou: use `sem-acao`.
- **`situacao` é `excluida`?** A conta não existe mais: use `sem-acao`.
- **O motivo** fica guardado por pelo menos 180 dias. Escreva o que você viu, sem o nick, nome de pessoa ou e-mail.
- **Suspensão sem prazo:** anote também fora do banco o código da conta e a data. Se um backup antigo for restaurado, a decisão se perde e precisa ser refeita.

## 5. Desfazer

Diga qual decisão sai:

```bash
mod desfazer -v denuncia=717749a6 -v decisao=apagar-nick -v revisor=po -v motivo='contestacao aceita, era um nome comum'
```

Confira e repita com `-v confirmar=SIM`. O nick volta, a não ser que o jogador já tenha escolhido outro. **A denúncia volta para a lista:** decida de novo, com `sem-acao` se foi engano.

Para trocar um prazo, desfaça e decida outra vez.

## 6. O que responder ao jogador

O app não avisa sozinho. Responda só a quem escrever para o e-mail de contato. Antes, peça o **código da conta** (aparece no Perfil) e veja o caso com `mod listar -v conta=…`.

**Nunca diga** quem denunciou, quantas pessoas foram nem se outra pessoa foi punida.

> **Nick apagado.** Olá! Seu nick foi removido porque não segue as regras de conduta de Amigos. Você poderá escolher outro a partir de [data]. Suas fichas, itens e partidas não mudaram. Se você acha que foi engano, responda a este e-mail e vamos rever.

> **Social suspenso.** Olá! Seu acesso a Amigos está suspenso [até data / sem prazo definido] por conduta contra as regras. Você continua jogando normalmente, com suas fichas e itens. Se você discorda, responda a este e-mail contando o que aconteceu e vamos rever.

> **Contestação aceita.** Olá! Revimos o caso e desfizemos a decisão. Feche e abra o app para ver a mudança. Desculpe o transtorno.

> **Contestação negada.** Olá! Revimos o caso e a decisão foi mantida [até data], porque a conduta não segue as regras de Amigos.

> **Quem denunciou pergunta o resultado.** Olá! Recebemos e analisamos sua denúncia. Por privacidade, não contamos o que foi decidido sobre outra pessoa. Você pode bloquear quem incomoda em Amigos.

## 7. Aviso no Telegram

O servidor manda uma mensagem quando chega denúncia nova, quando uma está a 12 horas do prazo e, depois disso, uma vez por dia. Ela só tem números. Usa o mesmo canal dos outros alertas.

Na produção, a linha já está em `infra/cron/limiar-prod`. No staging, instale uma vez, com `crontab -e`:

```text
23 * * * * /srv/limiar/infra/monitor/moderacao-aviso.sh >> /var/log/limiar-moderacao.log 2>&1
```

Teste à mão com `./monitor/moderacao-aviso.sh; echo $?`: 0 está certo; 2 é falha, com o motivo na tela. Sem Telegram configurado ele também falha, então olhe `mod listar` todo dia até configurar.
