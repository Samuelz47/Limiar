# Revisão de segurança: #155 (conferência do ledger na recuperação interrompida) e #156 (consentimento, avisos e textos), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-22 · **Decisão:** D-117
**SHAs revisados:** #155 em `0540ff4` (merge `e8d9fc2`) e #156 em `9dddeaf` (merge `a261abd`). Os dois entraram na `main` antes da revisão obrigatória (`AGENTS.md` §2.6: ledger e Ads); ela é feita aqui, depois do merge.

| PR | Entrega | O que foi lido |
|---|---|---|
| #155 | P-256: cada mesa conferida logo depois da última devolução dela | o diff inteiro (5 arquivos). Também: `RunAsync`, `AuditTableAsync` e `ListEscrowAsync` do `LedgerService`, o monitor e o `docker-compose.yml` |
| #156 | P-272, P-273 e a parte do Mobile na P-274 | o diff inteiro (9 arquivos). Também: `RewardedService`, `rewards_controller.dart` e `shop_controller.dart` inteiros nos fluxos tocados, `formulario-de-dados.md` e `05` §4.6 |

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1** | SEC-R155-01 (anterior ao #155) |

| PR | Veredito |
|---|---|
| **#155** | **Aprovado.** SEC-R137-01 resolvido. Nenhuma ficha muda de lugar, nenhuma mesa é alertada duas vezes, e nenhuma fica sem conferência por causa de outra que falhou. Resta uma lacuna antiga: conferência sem resposta não avisa ninguém |
| **#156** | **Aprovado, sem finding.** SEC-R147-01, 02 e 03 resolvidos, e o 04 na parte do Mobile. O item do consentimento do A6 continua esperando os Termos, a Política e a prova em aparelho |

**Veto:** nenhum. Nada pede reversão. Nenhum finding Médio ou maior para a medição do `AGENTS.md` §7.6.

## 2. #155: crash recovery

### 2.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Transações, chaves e ordem das devoluções | **Iguais.** O corpo da transação não mudou; o gancho roda depois do commit e fora dela | diff; 6 mesas com falhas sorteadas em cada boot |
| Uma mesa pode sair duas vezes, ou com valor errado? | **Não.** Uma vez por mesa, com o valor dela, também com bots e com diferença negativa | testes novos |
| Mesa pela metade gera alerta falso? | **Não.** Só é conferida no boot que devolve o último assento | teste do PR; mutações |
| O erro que derruba a partida continua o original? | **Sim**, mesmo com o banco sumindo logo depois da falha (o PR dizia não ter provado este caso) | teste novo |
| Ignorar o cancelamento prende a parada? | **Não.** No pior caso são três leituras de até 5 s, dentro dos 30 s que o compose dá | leitura |
| Muitas mesas e banco lento | **Mesmo teto somado de antes** (5 s por mesa). Com todas as conferências sem resposta, todas as devoluções saíram. A diferença é que agora elas esperam as leituras; se o banco estiver ruim a ponto de travar tudo, a própria devolução estoura o prazo e a partida cai, como deve | teste novo; leitura |

### 2.2 Finding

#### SEC-R155-01 — Baixo — A conferência sem resposta não avisa ninguém e não se repete
- **Onde:** `Persistence/EscrowRecoveryService.cs`, `AuditTableAsync` e `IsEmptiedAsync`. **Vem do #137**; o #155 a descreve como janela (b).
- **Cenário:** o banco está lento no boot, o que é comum logo depois de uma queda. A mesa é devolvida, a leitura do ledger não responde em 5 s e sai um `Critical` **sem EventId**. O monitor só lê 4401, 4402 e 4404. O boot seguinte não vê mais a mesa.
- **Impacto:** só do alerta. Uma diferença real pode ficar sem aviso, contra o que o A7 promete. Nenhuma ficha é paga errado.
- **Correção:** a mesma da **P-217**, que é o mesmo defeito no encerramento da mesa suspensa: um 4404 da mesa dizendo "ledger não conferido", sem valor. Fazer os dois juntos. Inverter `SEC_R155_01_*`.

### 2.3 Decisão da P-297

| Janela | Decisão |
|---|---|
| (a) o processo morre entre o último commit da mesa e o log; (c) um commit sem resposta só termina depois da verificação | **Aceitas, Info.** Exigem uma diferença já existente **e** uma segunda queda, ou um commit atrasado, num intervalo muito curto. Gravar a conferência no banco custaria migração e escrita no caminho do dinheiro para ganhar só um alerta |
| (b) a leitura não responde | **Não aceita:** é a SEC-R155-01, e vai para a P-217 |

**A diferença nunca some:** ela fica no ledger. Depois de um boot que caiu no meio da recuperação, esta consulta lista as mesas encerradas que não fecham em 0 (conferida em teste):

```sql
SELECT ref_id AS mesa, -SUM(delta) AS diferenca FROM (
  SELECT ref_id, delta FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout', 'crash_refund')
  UNION ALL SELECT ref_id, delta FROM house_ledger WHERE ref_id IS NOT NULL) l
WHERE NOT EXISTS (SELECT 1 FROM table_escrow e WHERE e.table_id = l.ref_id)
GROUP BY ref_id HAVING SUM(delta) <> 0;
```

Ela também lista diferenças antigas que já tiveram o 4404: comparar com o log de alertas antes de ajustar.

## 3. #156: consentimento, avisos e textos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Pedido personalizado sem resposta do jogador, ou com estado vencido? | **Nenhum caminho.** O prazo de 24 h só serve ao Perfil. O vídeo sempre atualiza, ou espera a atualização que já está em voo, e lê o estado do SDK depois | leitura; mutações |
| Vídeo que entra numa atualização quase no fim do prazo | **Falha fechada, como o Mobile disse.** Vale o `canRequestAds` guardado; o toque seguinte pede outra | teste do PR; mutações |
| Prazo, relógio atrasado, falha e resposta tardia | **OK.** Falha e falta de resposta não contam como atualização | testes do PR; mutações |
| Atualização única | **OK** até os 20 s. Depois do prazo, a tentativa seguinte pode conviver com a antiga no SDK, se ele nunca respondeu. É raro e não libera anúncio; sem pendência | leitura |
| Aviso nos quatro fluxos | **OK.** A tela sempre destrava, e a consulta do vídeo segue até o fim | testes do PR; mutações |
| Compra repetida | **OK.** Mesma chave, sem marcar o item como comprado. O texto não afirma nem nega a compra | testes do PR; mutações |
| Saldo ou crédito suposto pelo app | **Nenhum.** Só o que o servidor devolve | leitura; mutação |
| Textos contra o SEC-R147-04 | **Batem com o código:** o terceiro contato, o prazo e as regiões do UMP estão no formulário, no `05` §4.6 e no `README.md` de release. Falta o §13 dos Termos (PO e advogado) | leitura |
| **P-215 (e)** | **Confirmado: deixa de se aplicar.** Perfil e vídeo ao mesmo tempo fazem uma atualização só. As letras (a) a (d) continuam | teste do PR |

## 4. Os testes provam as correções?

30 mutações em cópias da árvore, com os testes dos PRs e os desta revisão.

| Alvo | Mutações | Pegas | As que escaparam |
|---|---|---|---|
| Crash recovery (#155) | 12 | 9 | **equivalentes**: conferência sem prazo próprio (o limite do comando corta igual), marcação dupla da mesa (a lista já evita) e, na prática, a dúvida sem resposta tratada como mesa vazia (a leitura seguinte falha junto) |
| App (#156) | 18 | 17 | **equivalente**: a data gravada só na primeira resposta |

**Sim.** Duas mutações do #155 só são pegas pelos testes novos: ignorar a diferença negativa e trocar o erro original pelo da verificação. O código estava certo nas duas.

## 5. Spec, testes e evidência

- **`04` A7.3:** a conferência por mesa, a janela aceita e a SEC-R155-01. **A6, consentimento:** P-272, P-273 e o texto do Mobile conferidos; segue **desmarcado**.
- **Testes novos:** `backend/tests/Limiar.Server.Tests/Security/Review155SecurityTests.cs`, com 8 casos. O `SEC_R155_01_*` documenta o defeito. O #156 não precisou de teste novo. Nenhum código de produção foi alterado.
- **Execução:** `dotnet build -c Release` com 0 avisos; `dotnet test -c Release` com 1.247 verdes (Server 791, sendo 783 de antes e 8 novos); `flutter analyze` sem achados e `flutter test` com 1.001 verdes, sobre a `main` com os dois PRs
- **Não provado:** morte real do processo entre o commit e o log (simulada devolvendo sem conferir); commit que termina depois da verificação (só leitura); UMP nativo em aparelho (P-207, P-215).

## 6. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-217 | **ampliada** com a SEC-R155-01: 4404 "ledger não conferido" também no crash recovery | Info → **Baixo** | BE (o `04` A7.3 já descreve o caso) | — |
| P-297 | **decidida:** (a) e (c) aceitas; (b) na P-217. Sai da lista | — | — | — |
| P-215 | sai a letra (e) | Baixo | PO + MOB | release (A6, consentimento) |
| P-274 | parte do Mobile **conferida**; falta o §13 dos Termos | Baixo | PO/advogado | release (A6, consentimento) |
| P-256, P-272, P-273 | **conferidas pelo Security** | — | — | — |

Nenhum número novo foi usado.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-117 | Revisão pós-merge do #155 e do #156 (aprovados), sem veto; SEC-R155-01 → P-217; P-297 decidida; P-215 (e) retirada; `04` A6 e A7.3; testes `Review155SecurityTests` | Security & Anti-Cheat |
