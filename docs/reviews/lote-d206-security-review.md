# Revisão de segurança: lote D-206

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Início:** 2026-12-25 · **Decisão:** D-210

> Em andamento. O detalhe de cada achado entra aqui depois da correção: o repositório é público.

## Resumo

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #244 | M4-T39, etapa 1: spec da compra de fichas no servidor (`03` §3.9 e §5.2) | Correções pedidas ao autor (3 Médios, 9 Baixos); **ainda não aprovado** | revisado em `5721b0b` |
| a abrir | P-581: ordem das travas no ledger | aguarda o PR | — |
| #243 | M4-T34: conta no app, parte de auth | aguarda ficar pronto | — |

## P-623: id interno da compra no ledger da conta excluída

**Decisão do Security: aceita, com condições.** O `chip_ledger` não se edita, e trocar o id da compra na exclusão não cortaria a ligação, porque o valor e a data do lançamento casam com os da compra. O que fica é dado **pseudonimizado**, não anônimo: o número da transação leva ao comprador no console da loja.

1. A spec (`03` §3.9.10) e a Política de Privacidade dizem isso com clareza. A correção da Política entra na P-624, antes do release.
2. O comando do PO que acha uma compra de conta excluída mostra "conta excluída", nunca o id.
3. A ligação acaba quando o registro da compra é apagado, no prazo de `03` §3.8.7.
