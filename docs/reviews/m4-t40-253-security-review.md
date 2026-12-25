# Revisão do Security: compra de fichas no app (#253)

**Data:** 2026-12-25 · **Commit revisto:** `cb89c2b` · **Veredito:** aprovado com condições, sem veto. As correções do app estão na mesma branch, cada uma com teste, e não passaram por segunda revisão.

| ID | Sev. | Achado | Correção |
|---|---|---|---|
| SEC-R253-01 | Médio | Na Apple, a compra recusada (e a de outra conta) nunca era finalizada e prendia o pacote no aparelho | **App:** aceita `finish: true` em qualquer resposta definitiva da Apple; a recusada só é finalizada depois do `ENTENDI`, e o recado volta se o app fechar antes. Com `finish: false` nada muda; no Google, recusa nunca finaliza. **Servidor e `03` §3.9:** em outro PR |
| SEC-R253-02 | — | Formulário de dados e Política de Privacidade e o billing | Na junção com a M4-T43 |
| SEC-R253-03 | Baixo | Entre pedir a cobrança e a tela de pagamento há rede: dava para sentar, e a cobrança abrir sobre a mesa | Com a cobrança abrindo, não se entra em sala nem se troca ou exclui a conta. Se a loja nunca responder, a tela é liberada em 60 s, sem dar a cobrança como falha (`05` §4.10.1) |
| SEC-R253-04 | Baixo | Perguntas à loja sem prazo travavam a retomada e a fila de entrega | 15 s em listar, finalizar, disponibilidade e preços; a resposta atrasada é descartada. A cobrança aberta não tem prazo de falha |
| SEC-R253-05 | Baixo | Textos que prometiam ou afirmavam demais; "Pedir para comprar" negado ficava pendente; `INVALID_RECEIPT` repetido sem saída | Textos de outra conta e de reembolsada trocados; a pendência sem recibo é esquecida ao reabrir a aba; depois de 3 recibos inválidos, o recado indica o suporte |
| SEC-R253-06 | Info | `intentId` que não é uuid é descartado calado pelo plugin no iOS, e a cobrança sai sem dono | O app recusa antes de cobrar |
| SEC-R253-07 | Info | A retomada trocava "Compra confirmada" por "já está na sua conta" | O aviso do mesmo recibo não é trocado |

## Conferido
- **`com.android.billingclient:billing:9.1.0`** traz `play-services-location` 19.0.0, mas nenhuma permissão de localização nem `AD_ID`. A única permissão da própria biblioteca é `com.android.vending.BILLING`. Nos AARs que ela puxa, o DataTransport pede `INTERNET` (o app já declara) e `ACCESS_NETWORK_STATE`.

## Não provado
- Nada rodou em aparelho nem com as lojas reais (P-620, P-621). O APK e o iOS não foram compilados na máquina da correção, e o manifesto mesclado não foi gerado.
- O `finish: true` numa recusa depende do servidor do SEC-R253-01; aqui só com loja e servidor falsos.
- Quanto a tela de pagamento demora a abrir: acima de 60 s, o jogador já está liberado e ela ainda pode aparecer.
- Que a Apple não avisa o "Pedir para comprar" negado é a leitura do plugin e da documentação, não um teste.
