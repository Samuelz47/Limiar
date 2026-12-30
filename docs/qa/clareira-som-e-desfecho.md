# Clareira · prévia de som e fim de mão

**Prévia 3.** O PO aprovou a trilha e os 17 efeitos e pediu para manter as cartas atuais do app. O PO aprovou também o visual e os tempos da terceira prévia (D-305). Roteiro do teste fechado sobre a versão 0.1.1+3, base `431312d`. Esta proposta não altera as regras vigentes. O protótipo local usa cenários fixos, não se conecta a uma mesa e não movimenta fichas.

## O que testar na prévia

1. Compare **Apostas 1** e **Apostas 2**. Preserve o nome e confira o algarismo destacado, o valor do pote e o número grande abaixo de **LIMITE**. Examine as cartinhas de papel dos adversários. A carta revelada vem primeiro, seguida das fechadas e das compradas. Só as abertas têm números. Na primeira rodada há três cartas por jogador.
2. Use **Ver rodada** sem escolher o desfecho. A prévia alterna entre exemplos prontos. Quando os versos virarem, conte as cartas de Nuvem. Durante a revelação, nenhum total alheio, destaque de vencedor, texto lateral, som de vitória, voo de fichas ou saldo pós-pagamento deve entregar o resultado. A barra indica quanto tempo resta para contar. Para conferir sem relógio, toque em **Revelação**.
3. Examine os quatro resultados abaixo. A vitória é verde, a derrota é coral e o empate é azul. O nome do resultado é legível mesmo sem cor. O empate pode render fichas se outros jogadores contribuíram. Apostas devolvidas por falta de cobertura ficam fora dos valores da tabela. Tocar em **Só você fica** e depois em **Ver rodada** testa a vitória sem revelação.
4. Durante as apostas, experimente **Sair ao fim** e depois **Cancelar saída**. Repita sem cancelar. Teste também **Sair** na revelação e com o resultado visível. A saída fica no alto, sem moldura e com alvo de pelo menos 48 × 48 px na prévia. O toque único com a mão encerrada é uma proposta de exceção à confirmação de `05` §4.4.
5. Repita com **Reduzir movimento** e com os dois controles de áudio desligados. O valor e o tempo devem continuar legíveis. Teste **Simular busca de mesa** e cancele antes de completar.

| Cenário | Recebeu | Colocou | Variação | Fichas finais, começando com 700 |
|---|---:|---:|---:|---:|
| Vitória | 360 | 120 | +240 | 940 |
| Empate com pote dividido | 180 | 120 | +60 | 760 |
| Derrota | 0 | 120 | −120 | 580 |
| Vitória por desistência dos adversários | 240 | 60 | +180 | 880 |

## Tempos aprovados

| Situação | Hoje | Prévia 3 | Critério |
|---|---|---|---|
| Menos de quatro prontos, desde o primeiro humano | 5 s | 3 s | Completar com bots só se ainda faltar gente. Com quatro prontos, começar imediatamente. |
| Mão com revelação final | 3 s + 2 s | 3 s + 3 s | Primeiro, 3 s para contar. Só então, 3 s de resultado. A saída fica acessível durante os 6 s. |
| Último jogador sem desistir | 2 s | 3 s | Ir direto ao prêmio, sem revelar cartas ou aguardar a contagem. |

O teste não muda o prazo de ação, escolha de carta ou recompra. Com menos jogadores disponíveis, o começo da próxima mão pode depender da composição da mesa. O contador da prévia ilustra o intervalo de liquidação.

## Conferência no app atual

Manter `SeatCardTile` em `mobile/lib/features/table/layout/opponent_seat.dart` e `LimitPlate` em `table_center.dart`. As miniaturas de face, sozinhas, não contêm os números. A prévia anterior usava apenas as imagens. O assento real já desenha os valores sobre papel com `PixelDigits` e o limite já usa o número abaixo do título. A prévia 3 reaproveita os glifos do app. Conferir a legibilidade com 4 a 6 jogadores, o −1, os fechados e as mãos longas em aparelho antes da aprovação final.

Na integração, respeitar `ending.payoutAt` e `ending.nextHandAt` do servidor. Os eventos de prêmio podem chegar antes da hora de exibir o resultado. Preservar o estado recebido e adiar a apresentação dos sinais de vitória e das fichas finais até o pagamento. Testar reconexão nas duas fases sem reiniciar a contagem, atrasar a próxima mão ou repetir a comemoração. Não adicionar temporizador ao processamento das fichas.

## Antes de integrar

| Frente e responsável | Especificações a aprovar | Aceite na implementação |
|---|---|---|
| Regras e autoridade · Game Designer, Backend e Security | `01` §§4–6 e 8–10, `03` §§2.2, 3, 4 e 5, `04` | Servidor informa o desfecho da mão separadamente da variação de fichas. Fornece a contribuição efetiva, o total recebido e a variação do próprio jogador para a mão, também ao reconectar. Incluir potes paralelos, divisão, ficha ímpar, devolução, zero e vitória em pote com perda líquida. Sem prêmio duplicado ou exposição de cartas. |
| Saída · Backend, Security e QA | `01` §8, `03` §§3–5, `04`, `05` §4.4 | Vincular agendamento e cancelamento ao ocupante e à mão. Só indicar saída programada após confirmação do servidor. Manter a opção atual de desistir com confirmação. Liquidar uma vez e excluir o jogador antes do novo ante. Pedido tardio nunca desiste de outra mão. Testar duplicação, reconexão, saldo zero, corrida com a limpeza da mão e devolução à carteira. |
| Apresentação e som · Mobile e QA | `05` §§4.4 e 5–7 | Usar apenas dados e prazos do servidor. Na passagem de fase, indicar o nome e tocar um sinal curto sem travar ações. Tocar o som de vitória apenas em vitória com ganho líquido positivo. Empate com ganho não toca essa comemoração. Não repetir ao sincronizar. Confirmar em iOS e Android o modo silencioso, persistência dos ajustes, segundo plano, interrupções, retorno e a emenda do loop. |

A confirmação da saída programada exige contrato próprio. Chamar `LeaveTable` durante a mão hoje provoca desistência. Um temporizador do aparelho também não garante a saída antes do ante. A revisão do Security deve preceder a integração do contrato e da liquidação.

## Áudio aprovado pelo PO

- 15 efeitos substitutos e 2 novos, `phase.ogg` e `reveal.ogg`, para mudança de fase e revelação. OGG Vorbis mono, 44,1 kHz, 130.402 bytes no total. Conferir a decodificação pelo player nativo nos dois sistemas.
- **Luz na mata**, instrumental de 60 s em estéreo, 48 kHz. Piano, violão, percussão de madeira e ambiência de floresta. Trilha e efeitos têm controles independentes. Sem variação de música para pressionar o jogador a iniciar outra mão.
- Fontes geradas por descrição original no Sound, sem gravações de terceiros fornecidas como referência. Edição local de cortes, níveis, sobreposição, ambiência e loop. Registrar a origem e os termos aplicáveis em `mobile/assets/LICENSES.md` ao integrar.
- Com o arquivo AAC de teste (732.800 bytes), a árvore de assets passa de 1.816.926 para 2.565.116 bytes. A D-305 reserva até 800 KB para música além dos 2 MB em `05` §7.

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-30 | Prévia 1 | Roteiro para avaliação de som, apresentação do resultado, ritmo e saída pelo PO | Orquestrador e Mobile |
| 2026-12-30 | Prévia 2 | Áudio aprovado pelo PO. Aviso menor com nome e cor por desfecho, saída discreta e 5 s para leitura do resultado | Orquestrador e Mobile |
| 2026-12-30 | Prévia 3 | Revelação de 3 s antes do resultado de 3 s. Cartas como no app, limite em duas linhas e número da rodada em destaque | Orquestrador e Mobile |
| 2026-12-30 | D-305 | Prévia 3 aprovada pelo PO para integração | Orquestrador |
