# Revisão de segurança: lote D-196

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-24 · **Decisão:** D-204

## Resumo

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #236 | P-560: o SSV compara o `ad_unit` pelo número do bloco | **Aprovado** | `21561cd` |
| #240 | M4-T33, código: conta salva na loja, recuperar e excluir; P-565, P-566 (a), P-541 | **Aprovado** | `102155d` |
| #237 | P-530 (teto de classificação dos anúncios) e P-548 (licenças) | **Aprovado** | `27b5396` |

**Veto:** nenhum. A aprovação vale para o SHA da tabela; commit depois dele pede nova conferência.

| ID | Severidade | O que é | Situação |
|---|---|---|---|
| SEC-R236-01 | Baixo | Em produção, a chave `Ads:AdMob:AdUnitIds` ausente aceita qualquer bloco, e só um aviso no log mostra | aberto (P-602), anterior ao PR |
| SEC-R236-02 | Baixo | Campos de fora vão para o log do SSV só cortados, sem filtro de caracteres. Não mexe em ficha | aberto (P-603), anterior ao PR; detalhe com o autor |
| SEC-R240-01 | Baixo | Conta suspensa com pedido de exclusão pela web sem o código pode ser apagada antes de acabar o prazo de contestação | aberto (P-604) |
| SEC-R240-02 | Baixo | Restaurar um backup devolve como ativa a conta suspensa depois dele, e o roteiro não avisa | aberto (P-605) |
| SEC-R240-03 | Info | O `limiar_app` pode inserir em `signup_marks` já com `blocked`; basta `GRANT INSERT (subject_hash)` | aberto (P-606) |
| SEC-R240-04 | Info | Um erro no vencimento de uma conta adia as outras exclusões daquela rodada | aberto (P-606) |
| SEC-R240-05 | Info | O roteiro de suspensão ainda diz que suspender conta convidada pode ser definitivo | aberto (P-606) |
| SEC-R237-01 | Info | Com o teto `MA` no iOS, só o bloqueio de categorias no console do AdMob barra anúncio de aposta (P-530) | evidência pedida no `04` A6 |

## #236: `ad_unit` do SSV

| Ponto | Conclusão |
|---|---|
| Comparação | Formato fechado, só dígitos ASCII; se os dois lados trazem o publisher, ele também tem de bater. O Google assina o campo, então o jogador não o altera |
| Configuração errada | Item vazio, malformado, aninhado ou valor sem índice nunca abre a lista. Sem nenhum item válido, todo anúncio é recusado (log 4210) |
| Chave ausente | Continua aceitando tudo, como antes. **Pode chegar à produção**: a linha vem comentada no `.env.example` (SEC-R236-01). O dano é limitado pelo nonce da nossa API e pelos limites do dia |
| Crédito | A ordem assinatura → bloco → banco não mudou; o mesmo callback 3 vezes credita uma |

87 testes de anúncio e SSV verdes com PostgreSQL real. Falta o que só a produção mostra: um vídeo real creditado (`04` A6).

## #240: conta, no servidor

Lido o diff inteiro do servidor, da persistência, dos scripts e dos roteiros, contra `03` §3.8 e §5.1.

| Ponto | Conclusão |
|---|---|
| Prova do Google | Código trocado com a credencial do servidor; `applications.verify` confirma o jogo. Recusa da nossa credencial vira `503`, nunca prova inválida |
| Prova da Apple | Endereço conferido por formato fechado antes da rede, sem redirecionamento e com 8 KB no máximo: sem SSRF. Só a raiz e a intermediária fixadas; bundle da configuração |
| Tomada de conta | `link`, `switch` e `delete` conferem o refresh vivo da conta do JWT, antes da loja e de novo na transação. O ticket é preso às duas contas e o vínculo é relido |
| Corridas | Travas na mesma ordem em todos os caminhos; buy-in e marcação esperam um pelo outro; sem escrow não há crédito de mesa pendente |
| Conservação | O saldo sai por `account_deleted`; Σ do ledger da conta fecha em 0 |
| Banco | Funções com `search_path` fixo, sem SQL dinâmico, sem `EXECUTE` para o `PUBLIC`; prazos dentro delas; o trigger impede tirar uma conta de `deleted` |
| Suspensão (P-565, P-566 a) | A chave não é revogada; o acesso cai na leitura seguinte (15 s); débito e prêmio leem o status na transação |
| Dado pessoal | Do perfil da loja só o HMAC. O log da prova leva o tamanho do id ou um código de erro. As respostas só falam da conta salva a quem provou o perfil |
| Lista de exclusões (P-541) | Só id e data, por remoto `crypt`, arquivo novo por envio. A reaplicação recusa lista cortada ou com linha estranha, api no ar e banco parado há mais de 40 dias; não aplica linha suspeita |
| Backup atual | `pg_dump.sh` idêntico ao da `main`; dump do esquema novo restaurado e conferido pelo `restore-test.sh` da `main` |

**Provas próprias**, além das suítes (1277 testes do servidor e 96 da persistência, verdes, e os testes dos scripts com o `rclone` real):
- O certificado publicado hoje pela Apple (`gc-prod-12.cer`) passa na cadeia fixada; vencido ou alterado, não.
- Assinatura feita para um app cujo bundle começa pelo nosso é recusada: os bytes a mais teriam de virar o `timestamp`, que cai fora da janela.
- 60 rodadas de 23 operações simultâneas sobre duas contas (trocas cruzadas, vínculo, suspensão, exclusão, recompra, estornos, cash-out, loja, prêmios e limpeza): nenhum deadlock, carteira igual ao ledger e conservação fechada.
- O script de migração do deploy, gerado deste SHA, aplicado duas vezes sobre um banco no esquema anterior com dados. O `limiar_app` é recusado em tudo o que a matriz proíbe, menos o SEC-R240-03.

**Aceito:**
- Cancelar a exclusão pede só o JWT: o dano é refazer o pedido.
- A prova da Apple volta a valer por até 5 min depois de um reinício: só serve a quem a capturou dentro do HTTPS.
- Quem roubar o refresh de uma conta já salva numa loja pode vincular a outra. O app (M4-T34) tem de mostrar os dois vínculos no Perfil.

**Não provado:** Google e Apple reais em aparelho, formato do `teamPlayerId` (P-540), nada na VPS.

## #237: anúncios

`MaxAdContentRating` entra na lista fechada de símbolos do SDK: é só configuração. Ela é aplicada antes do `initialize` e de cada pedido e, se falhar, nenhum anúncio é pedido. O consentimento continua vindo primeiro. `check_ads_formats.sh --self-test` e `--source` verdes. O arquivo de licenças saiu idêntico ao gerado de novo das fontes oficiais, com SHA-256 fixado. O `flutter test` não foi rodado aqui: vale o CI verde neste SHA.

## P-27 (SEC-T16-04 e SEC-T16-08): corrigida

Conferida na `main` (`812e7db`), compilando `mobile/lib/app/flavor.dart` com o SDK Dart e um `ACCESS_TOKEN` de mentira:

| `FLAVOR` | Resultado |
|---|---|
| `Prod`, `production`, vazio | não compila |
| `staging`, `prod` | compila; o token não está no binário |
| `dev` ou ausente | compila com o token, como previsto. O release é barrado pelo `check_release_defines.sh`, com autoteste verde |

O comentário do `hub_transport.dart` já descreve o cabeçalho `Authorization`. Resta usar o `check_release_defines.sh` no release (M4-T16).

## #239, de passagem

`auth_gate.dart` ganhou só a largura máxima da tela de aviso. Nenhuma lógica de autenticação mudou.
