# S1: análise da mesa privada com fichas permanentes

**Data:** 2026-12-31 · **Base:** `7b437c3` · **Autores:** Security (S1-T6), Game Designer (S1-T4) e QA (S1-T5), cada um em sessão própria. Resumo feito pelo Orquestrador.

**Resultado: VETO do Security a ligar fichas com as regras de hoje.** A ideia não está vetada. O veto sai com C1 a C12 no código, testados, e nova revisão. Nick e amizades seguem à parte.

## O que foi encontrado

| ID | Nível | Problema | Prova |
|---|---|---|---|
| SEC-S1-20 | Crítico | Comprar em A, perder para B e pedir reembolso: 80.000 fichas (R$ 49,90) passam em cerca de 4 mãos na Alta, e o reembolso em até 7 dias é sempre aceito | regra (`02` §8.6) e cálculo |
| SEC-S1-21 | Alto | Juntar bônus de várias contas numa só; reinstalar no Android troca o aparelho | regra (`02` §7.1) |
| SEC-S1-22 | Alto | Venda de fichas por fora: a sala vira balcão de entrega | cálculo |
| SEC-S1-23 | Alto | Amigos contra bots: a banca não tem piso nem limite de recompra | código (`Matchmaker`, `LedgerService`) |
| SEC-S1-24 | Alto | Sinais do `04` A5 não veem all-in perdido, repasse dividido, em cadeia ou via bot | regras |
| SEC-S1-25 | Alto | Amigos na mesma casa são recusados hoje; liberar a rede ajuda quem tem várias contas | código |
| SEC-S1-26 | Alto | A sala entrega o elenco fixo de 300 nomes dos bots públicos | código e cálculo |
| SEC-S1-27 | Alto | Expulsar no meio da mão tira fichas da vítima | regra |
| SEC-S1-28 a 32 | Médio | Cartas trocadas por fora, falso positivo entre amigos honestos, convite repassado, contagem pública, textos que deixam de valer | regras e código |

## Medida do QA (agentes sintéticos, não pessoas)

120.000 mãos, Novato, ante 10, 4 lugares, seeds 5001 a 5200, IC de 95%. Fichas que o grupo tirou dos bots por 100 mãos, com recompra livre:

| Cenário | Fichas/100 mãos | IC 95% |
|---|---:|---:|
| Controle, 1 assento padrão | +305 | −177 a +787 |
| 1 assento melhorado | +4.394 | +3.754 a +5.034 |
| 2 cooperando | +5.353 | +4.818 a +5.888 |
| 3 cooperando, contra 1 bot | +3.405 | +3.009 a +3.802 |

- Jogar melhor já tira fichas da banca, **sem conluio**. Isso vale também para a **mesa pública** de hoje e merece task própria.
- O ganho a mais da cooperação (+396 e +414) **não ficou provado**: os intervalos incluem zero. Só um sinal foi compartilhado, não as cartas todas.
- Não há medida por hora, de repasse proposital nem dos detectores.

## Controles obrigatórios antes de ligar fichas

1. **C1** Limite do que se pode perder, em janela móvel, conferido no banco na transação do buy-in e da recompra.
2. **C2** Limite do que se pode ganhar, por conta e por par; atingido, termina a mão e não entra em outra.
3. **C3** Ficha comprada espera uma carência; conta com dívida não entra.
4. **C4** Registro por par e por dia, além dos 30 dias das mãos, declarado na Política de Privacidade.
5. **C5** Orçamento da banca separado do público, por mesa, conta e dia; mínimo de 2 humanos.
6. **C6** Mesmo aparelho, nunca. Mesma rede, só se o PO aceitar, somando no mesmo limite.
7. **C7** Sinais próprios: all-in, dividido, em cadeia, via bot e ganho anormal contra a banca; mesa privada marcada no histórico.
8. **C8** Bots com nome próprio ("Bot 1"), fora do elenco público; o `04` A2.1 muda antes do código.
9. **C9** Expulsão só entre mãos; o anfitrião não muda aposta, tempo nem resultado.
10. **C10** Convite preso à conta, com prazo e cancelamento.
11. **C11** Fora da contagem e da fila públicas, teto de mesas e chave que para novas mãos sem prender ficha.
12. **C12** FAQ, Termos e formulários corrigidos, experimento do QA completo e nova revisão.

Limite só em memória não serve: some no reinício.

## Proposta para o piloto (Game Designer; números são hipótese)

Sala Novato, entrada fixa de 200, até 3 entradas por pessoa em 24 h, mínimo de 2 humanos, bots identificados só até completar 4 lugares, com 200 cada e sem recompra automática, e reserva da banca de 400 por humano em 24 h. Acabou a reserva, a sala termina e devolve as fichas, sem oferta de compra.

**Limite dela:** 600 é o teto do dinheiro novo por dia, não do repasse. Quem ganha 2.000 na sala pode perder as 2.000 para outro. C1, C2 e C3 continuam necessários.

## Decisões do PO

1. Limite diário de quanto se ganha e se perde com amigos?
2. Ficha comprada espera alguns dias para entrar na sala com amigos?
3. Quanto a casa aceita perder por dia com bots nessas salas?
4. Pessoas na mesma casa, em aparelhos diferentes, podem jogar juntas?
5. Mostrar "Bot" na sala privada?
6. Começar só na Novato, com entrada de 200?
7. Quem olha as denúncias, e em quanto tempo?
8. Entra só amigo direto do anfitrião, ou também amigo de amigo aprovado por ele?

## Respostas do PO (D-317 e D-318, 2026-12-31)

| Decisão | Resposta |
|---|---|
| 1 e 2, limite diário e carência (C1 a C3) | sem limite e sem espera por ora, risco aceito pelo PO (D-318); o veto continua até o Security reavaliar |
| 3, orçamento da banca (C5) | sem teto por ora (D-318) |
| 4, mesma casa | sim, em aparelhos diferentes; mesmo aparelho, não |
| 5, mostrar "Bot" | não; nomes comuns de um elenco só da sala privada |
| 6, só Novato com 200 | sim |
| 7, quem olha as denúncias | o PO, em até 2 dias (D-318) |
| 8, quem entra | qualquer pessoa com o link da sala; notificação só para amigos |

O link aberto muda o C10 e deixa entrar quem o anfitrião não conhece: SEC-S1-20 e SEC-S1-22 (repasse e venda de fichas) ficam mais fáceis. O Security reavalia antes de ligar fichas.
