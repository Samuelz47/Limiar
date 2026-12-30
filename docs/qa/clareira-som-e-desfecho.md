# Clareira · prévia de som e fim de mão

**Em avaliação pelo PO.** Roteiro do teste fechado sobre a versão 0.1.1+3, base `431312d`. Esta proposta não altera as regras vigentes. O protótipo local usa cenários fixos, não se conecta a uma mesa e não movimenta fichas. A aprovação do visual, do áudio e dos tempos pode ser feita em separado.

## O que testar na prévia

1. Ative **Música** e use **Ver a rodada**. Observe a passagem para Apostas 2, a revelação, o destino das fichas e o início da mão seguinte. Pause para ler os valores. A lista ao lado de **Ouvir** toca cada um dos 17 efeitos isoladamente.
2. Compare os quatro resultados abaixo. A linha grande mostra a variação das fichas na mão, com sinal. A linha menor distingue o valor recebido da contribuição efetiva. Apostas devolvidas por falta de cobertura ficam fora dos dois valores.
3. Durante as apostas, experimente **Sair ao fim** e depois **Cancelar saída**. Repita sem cancelar. Teste também **Sair da mesa** enquanto o resultado está visível. A saída fica no alto, longe de onde o jogador aposta. O toque único com a mão encerrada é uma proposta de exceção à confirmação de `05` §4.4.
4. Repita com **Reduzir movimento** e com os dois controles de áudio desligados. O valor e o tempo devem continuar legíveis. Teste **Simular busca de mesa** e cancele antes de completar.

| Cenário | Recebeu | Colocou | Variação | Fichas finais, começando com 700 |
|---|---:|---:|---:|---:|
| Vitória | 360 | 120 | +240 | 940 |
| Pote dividido em duas partes | 180 | 120 | +60 | 760 |
| Derrota | 0 | 120 | −120 | 580 |
| Adversários desistiram | 240 | 60 | +180 | 880 |

## Tempos em avaliação

| Situação | Hoje | Prévia | Critério |
|---|---|---|---|
| Menos de quatro prontos, desde o primeiro humano | 5 s | 3 s | Completar com bots só se ainda faltar gente. Com quatro prontos, começar imediatamente. |
| Mão com revelação final | 3 s + 2 s | 1 s + 3 s | A saída fica acessível nos 4 s. A leitura do resultado ganha 1 s. |
| Último jogador sem desistir | 2 s | 3 s | Mostrar o prêmio sem expor cartas fechadas. |

O teste não muda o prazo de ação, escolha de carta ou recompra. Com menos jogadores disponíveis, o começo da próxima mão pode depender da composição da mesa. O contador da prévia ilustra o intervalo de liquidação.

## Antes de integrar

| Frente e responsável | Especificações a aprovar | Aceite na implementação |
|---|---|---|
| Regras e autoridade · Game Designer, Backend e Security | `01` §§4–6 e 8–10, `03` §§2.2, 3, 4 e 5, `04` | Servidor fornece a contribuição efetiva, o total recebido e a variação do próprio jogador para a mão, também ao reconectar. Incluir potes paralelos, divisão, ficha ímpar, devolução, zero e vitória em pote com perda líquida. Sem prêmio duplicado ou exposição de cartas. |
| Saída · Backend, Security e QA | `01` §8, `03` §§3–5, `04`, `05` §4.4 | Vincular agendamento e cancelamento ao ocupante e à mão. Só indicar saída programada após confirmação do servidor. Manter a opção atual de desistir com confirmação. Liquidar uma vez e excluir o jogador antes do novo ante. Pedido tardio nunca desiste de outra mão. Testar duplicação, reconexão, saldo zero, corrida com a limpeza da mão e devolução à carteira. |
| Apresentação e som · Mobile e QA | `05` §§4.4 e 5–7 | Usar apenas dados e prazos do servidor. Na passagem de fase, indicar o nome e tocar um sinal curto sem travar ações. Efeitos de vitória apenas com ganho líquido positivo. Não repetir ao sincronizar. Confirmar em iOS e Android o modo silencioso, persistência dos ajustes, segundo plano, interrupções, retorno e a emenda do loop. |

A confirmação da saída programada exige contrato próprio. Chamar `LeaveTable` durante a mão hoje provoca desistência. Um temporizador do aparelho também não garante a saída antes do ante. A revisão do Security deve preceder a integração do contrato e da liquidação.

## Áudio para avaliação

- 15 efeitos substitutos e 2 novos, `phase.ogg` e `reveal.ogg`, para mudança de fase e revelação. OGG Vorbis mono, 44,1 kHz, 130.402 bytes no total. Conferir a decodificação pelo player nativo nos dois sistemas.
- **Luz na mata**, instrumental de 60 s em estéreo, 48 kHz. Piano, violão, percussão de madeira e ambiência de floresta. Trilha e efeitos têm controles independentes. Sem variação de música para pressionar o jogador a iniciar outra mão.
- Fontes geradas por descrição original no Sound, sem gravações de terceiros fornecidas como referência. Edição local de cortes, níveis, sobreposição, ambiência e loop. Registrar a origem e os termos aplicáveis em `mobile/assets/LICENSES.md` ao integrar.
- Com o arquivo AAC de teste (732.800 bytes), a árvore de assets passa de 1.816.926 para 2.565.116 bytes. A proposta é reservar até 800 KB para música além do limite atual de 2 MB em `05` §7. A alteração de orçamento depende de aprovação.

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-30 | Prévia 1 | Roteiro para avaliação de som, apresentação do resultado, ritmo e saída pelo PO | Orquestrador e Mobile |
