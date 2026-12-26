# Revisão de segurança: compra recusada na Apple pode ser finalizada (#255)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-25 · **Decisão:** D-216

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #255 | P-620: na Apple, `finish: true` em estado final já gravado, também na compra recusada | **Aprovado**, sem veto | `e1d5fc5` |

Primeira leitura em `494ec33`, também sem veto. As correções dos achados 01 a 03 foram conferidas pelo Security em `e1d5fc5`. A aprovação vale para esse SHA: **a correção do 04 entrou depois e não teve nova conferência**; ela tem teste automático.

| ID | Severidade | O que é | Situação |
|---|---|---|---|
| SEC-R255-01 | Baixo | A recusa em dúvida (`no_account` e `not_paid` com cobrança) nunca se resolvia: mesmo com o dinheiro devolvido pela Apple, a resposta seguia `finish: false` e o pacote ficava preso. Reproduzido nos dois casos | fechado: a devolução fica em `store_refunded_at` e libera o `finish`; desfeita, volta a `false`. Nenhuma ficha se move |
| SEC-R255-02 | Info | Compra de SKU fora da tabela, já devolvida, passou a responder `finish: false`: o app repetiria o recado sem parar | fechado: volta a `true`, com a exceção explicada em `03` §3.9.6 |
| SEC-R255-03 | Info | Textos do `03`: o app nunca finaliza sem `finish: true`, e na recusada só depois do `ENTENDI`; e até quando a transação em dúvida fica no aparelho | fechado (`03` §3.9.2 e §3.9.6) |
| SEC-R255-04 | Baixo | Compra paga na Apple que vem sem o preço só gerava o log 4813, que o monitor não vigia, e o 4809 tardio, que para no 30º dia | corrigido depois de `e1d5fc5`: sai também o alerta 4802, que o monitor lê, no máximo um por hora por loja e sem número de transação |

Junto das correções entrou uma mudança que não era achado: resposta da Apple **sem o preço** deixa de virar recusa final e passa a `503`, sem gravar nada, como já era no Google. O Security a aceitou em `e1d5fc5`: não há laço, é uma consulta por hora, ela não segura as outras compras, o reembolso vale mesmo sem o preço, e preço 0 segue recusado.

## O que foi conferido

| Ponto | Conclusão |
|---|---|
| Ambiente | PostgreSQL real, com lojas falsas |
| Concorrência | Seis pedidos simultâneos |
| Conta | Trocar de conta no aparelho não credita a compra em outra |

## O que não foi provado

- **iPhone real:** que finalizar a recusada faz a App Store voltar a vender o pacote. Fica para a M4-T40, junto da prova com as lojas reais (P-621).

**Conferência das correções (D-224, 2026-12-26):** a correção do SEC-R255-04 foi conferida e **aprovada** em `6fa33c8`. Ver `pre-checagem-release-security-review.md` §3.
