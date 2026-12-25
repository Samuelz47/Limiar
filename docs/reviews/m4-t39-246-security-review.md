# Revisão de segurança: compra de fichas no servidor (#246)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-25 · **Decisão:** D-210

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #246 | M4-T39, etapa 2: código da compra de fichas no servidor, com a D-211 | **Aprovado**, sem veto | `b7dc516` |

A aprovação vale para o SHA da tabela; commit depois dele pede nova conferência. A spec foi revista em `lote-d206-security-review.md`. Primeira leitura em `a9255d3`; todos os achados foram reproduzidos com teste, corrigidos na própria branch e conferidos de novo.

| ID | Severidade | O que é | Situação |
|---|---|---|---|
| SEC-R246-01 | Médio | Uma compra com resposta inesperada da loja parava a varredura inteira: reembolsos e alertas seguintes não saíam, e o monitor não avisava | corrigido (cada item e passo falha sozinho; 4809 em 24 h) |
| SEC-R246-02 | Médio | Conexões lentas e anônimas ocupavam as vagas das duas rotas de aviso das lojas | corrigido (corpo lido antes da vaga, em até 5 s; vagas por loja) |
| SEC-R246-03 | Baixo | Pedido do Google com total 0 era creditado | corrigido (0 = não pago; sem valor = `503`) |
| SEC-R246-04 | Baixo | "Fichas não gastas" lia o ledger pela hora, e não pelo `id`: podia recusar um reembolso devido | corrigido |
| SEC-R246-05 | Baixo | Falha da loja na partida encurtava a janela de compras da Apple de 30 para 3 dias | corrigido |
| SEC-R246-06 | Baixo | Pacote desconhecido na lista de anuladas gerava um alerta falso permanente | corrigido |
| Info | — | Pendente que o Google esquece travava o comprador novo; o cálculo de repasse rodava dentro do pedido do jogador | corrigidos |

SEC-R244-13 a 15 (Info da spec) estão no código.

## O que foi conferido

| Ponto | Conclusão |
|---|---|
| Crédito | Só com a resposta da loja. Uma vez por transação (estado, chave do ledger e `UNIQUE`), com app, aviso e varredura juntos. No Google, uma abertura credita uma compra só (D-211) |
| Conta | Sai da abertura guardada no servidor. Quem envia recibo alheio não fica sabendo de quem é, nem quanto |
| Assinaturas | Apple: cadeia fechada na raiz embutida, igual byte a byte à publicada pela Apple. Google: chave, `aud`, conta e validade do push. As duas antes de qualquer acesso ao banco |
| Endereços | Formato fechado antes de entrar na URL, e o caminho final é conferido |
| Reembolso e dívida | Débito, dívida e estado na mesma transação. Todo crédito de usuário abate, inclusive o ajuste manual |
| Travas | Carteira antes das compras, e compras em ordem de `id`. Ninguém espera um assento com a carteira na mão (D-207) |
| Privilégios | O `limiar_app` não apaga compra nem muda conta, pacote, fichas ou aparelho; um trigger do dono guarda o número e o 1º crédito |
| Exclusão | Fica o registro fiscal sem a conta, o token e o país. O aparelho segue marcado por 180 dias |
| Comandos do PO | Fora do HTTP, com ensaio por padrão e registro na mesma transação. Desfazer exige resposta da loja |
| Restauração | A venda e o sandbox voltam desligados; os comandos do PO saem da VPS cifrados, de hora em hora |

**Carga do Security** (PostgreSQL 17, papel `limiar_app`): 4 contas no mesmo aparelho, 24 compras e 14 tarefas misturando pagamento, reembolso, comandos do PO, limpeza, mesa e uma exclusão no meio. No SHA aprovado, mais de 27 mil operações em 2 rodadas: 0 erros, 0 deadlocks, carteira = ledger, compra = lançamentos, dívida só com saldo 0. Os 144 testes do autor na área também passam.

## O que falta

- **Prova com as lojas reais (P-621)**, antes do release. Conferir primeiro: o `total` do pedido do Google, inclusive em compra de teste (sem ele a compra não credita), o motivo com que o Google recusa um token inválido e a cadeia real da Apple.
- **App (M4-T40):** pedir uma abertura nova logo antes de cada cobrança e avisar de compra pendente antes de excluir a conta.
- **Política de Privacidade (P-624).**
