# 04 — Segurança, Anti-Cheat e QA

> Donos: **Security & Anti-Cheat** (Parte A) e **QA & Simulador** (Parte B). Qualquer PR em `Projections/`, `Contracts/`, `Hubs/`, `Api/Ads`, `Api/Rewards`, `Persistence/Ledger*` exige aprovação do Security.

---

# Parte A — Segurança

## A1. Regras server-authoritative

| Dado / decisão | Quem calcula | O que o cliente envia |
|---|---|---|
| Embaralhamento, limite, distribuição | Servidor (CSPRNG) | Nada |
| Qual carta é revelada | Servidor valida `slot ∈ {0,1,2}` do próprio jogador | `ChooseReveal{slot}` |
| Ações legais, valores mínimo e máximo | Servidor (`LegalActions`) | `PlaceBet{action, amount}` |
| Valor de call / all-in | Servidor | Nada (`amount` omitido) |
| Compra de carta | Servidor (topo do baralho) | `HitOrStay{decision}` |
| Totais, estouro, ranking, potes, pagamentos | Servidor | Nada |
| Timer, timeout, strikes AFK | Servidor | Nada (o cliente só exibe o `deadline`) |
| Entrada na mesa e fichas do buy-in | Servidor + banco: o humano só senta por `TableActor.SitAsync`, chamado pelo Matchmaker depois do débito (P-68, `03` §5 regra 1) | `JoinMatchmaking` (sala e valor; nunca o assento nem a chave) |
| Saldo, recompensas, compra na loja | Servidor + banco | Intenção + `idempotencyKey` |
| De quem é o perfil do Google Play Games ou do Game Center (`03` §3.8, M4-T33) | Servidor, que valida a prova com o Google ou pela assinatura da Apple | A prova, nunca um id de jogador solto |
| Fichas compradas e reembolsos (`02` §8, M4-T39) | Servidor, que confere a transação na loja. O reembolso feito pelo PO entra por linha de comando na VPS, como `limiar_app`, nunca por rota HTTP: desfazer credita ficha | SKU e recibo; nunca o valor nem a conta |
| Data do "dia" de recompensas | Banco (UTC) | Nada |

Regras do hub:
1. A identidade é **sempre** o `userId` do claim `sub` do JWT (`Context.UserIdentifier`). `ConnectionId` é só endereço de entrega, nunca identidade.
2. O `tableId` do comando precisa ser a mesa onde o `userId` está sentado. Senão: `NOT_SEATED`, logado como suspeito.
3. `handId` e `turnId` precisam ser os atuais. Senão: `STALE_TURN`, sem efeito.
4. Todo valor numérico é `long` e é validado contra `LegalActions`. Comandos com campos extras ou tipos errados são rejeitados (`JsonSerializerOptions.UnmappedMemberHandling = Disallow`).
5. Nenhum comando aceita `seat`, `value`, `total`, `winner` ou `stack` vindos do cliente.

## A2. Filtro de visibilidade por destinatário

### A2.1 Matriz de visibilidade

| Informação | Dono | Outros na mesa | Momento |
|---|---|---|---|
| Valor das 3 cartas iniciais | ✅ desde a distribuição | ❌ | — |
| Carta escolhida para revelar | ✅ | ✅ só após `CardsRevealed` (simultâneo). Vale também para quem saiu durante a janela: a carta dele é revelada com as outras (INV-09) | Fim da janela de escolha |
| Qual slot foi escolhido | ✅ (durante a janela, também em `TableSnapshot.reveal.yourChoice`, que só vai no snapshot do dono) | ❌ (é irrelevante e não é enviado, nem no showdown: as cartas alheias vão na ordem fechadas → revelada → compradas, sem `slot`) | — |
| Já escolheu? | ✅ | ✅ (`PlayerReady` e `TableSnapshot.reveal.readySeats`, sem a carta; PROJ-07) | Durante a janela |
| Cartas compradas (hit) | ✅ | ✅ | Na hora |
| 2 cartas fechadas | ✅ | ✅ só no `ShowdownRevealed`, e só de quem chegou ao showdown | Showdown |
| Cartas fechadas de quem desistiu | ✅ | ❌ **nunca** | — |
| Cartas do vencedor por W.O. | ✅ | ❌ **nunca** | — |
| `total`, `busted`, `rank` | ❌ (o cliente do dono pode somar as próprias para exibir) | ❌ | Só no showdown |
| `legal` (ações permitidas) | ✅ quando é o turno | ❌ (`null`) | — |
| Ordem do baralho / próxima carta | ❌ | ❌ | **Nunca** |
| `deckCount` | ✅ | ✅ | Público |
| Perfil de bot / "é bot" | ❌ | ❌ | **Nunca** sai do servidor |
| Nome na mesa (`03` §3.5, D-178) | ✅ | ✅ | Humano: o nome da conta. Bot: nome do mesmo gerador, no mesmo formato |

### A2.2 Implementação obrigatória

1. **Tipos distintos**: `PublicCardDto { bool FaceUp; int? Value; string? Origin }` é criado **só** por fábrica que recebe uma carta já aberta. Para carta fechada alheia existe `HiddenCardDto { bool FaceUp = false }`, um tipo **sem** campo `Value`. `OwnCardDto` existe só em `Limiar.Contracts.Private`.
2. **Projector puro**: `Project(TableState state, DomainEvent evt, int? recipientSeat) → EventEnvelope`. É a única porta de saída para o hub. O hub não serializa `TableState` nem `DomainEvent` diretamente.
3. **Teste de arquitetura** (NetArchTest): `Limiar.Server.Hubs` não pode referenciar `Limiar.Engine.Hand` nem `Limiar.Engine.Cards`, sem exceção (P-04, #202): a tradução do comando do cliente e a leitura do `handId` atual moram em `Tables/ClientHandCommands`, e do motor o hub só alcança `Limiar.Engine.Table`, conferido no IL e nas assinaturas do que ele chama (`Review202SecurityTests`). `Limiar.Contracts.Public` não pode referenciar `Limiar.Contracts.Private`.
4. **Envio**:
   - Evento sem dado privado → projetado 1 vez com `recipientSeat = null` → `Clients.Group(tableId)`.
   - Evento com dado privado (`CardsDealt`, `TurnStarted`, `TableSnapshot`, `CardsRevealed`) → projetado **por assento** → `Clients.Client(connectionIdDoAssento)`.
   - A decisão é estática por tipo de evento (tabela `EventRouting`), coberta por teste.
5. **Registro de conexões**: `ConnectionRegistry: userId → connectionId` (última conexão vence). Na reconexão, a nova conexão só recebe projeções do próprio assento. A conexão antiga é removida antes do `TableSnapshot`.

```csharp
// Esboço do Projector para cartas (regra única e central)
static CardDtoBase ProjectCard(Card card, CardState st, int ownerSeat, int? recipientSeat, TablePhase phase)
{
    if (st.FaceUp)                                   // revelada ou comprada
        return PublicCardDto.Open(card.Value, st.Origin);
    if (recipientSeat == ownerSeat)                  // carta fechada do próprio destinatário
        return OwnCardDto.Closed(card.Value, st.Slot);
    return HiddenCardDto.Instance;                   // carta fechada alheia: sem valor, sem slot, sem id
}
```

### A2.3 Canais laterais (side channels) proibidos

| Risco | Mitigação |
|---|---|
| `busted`/`total` enviados antes do showdown revelam as fechadas | Só existem no payload `ShowdownRevealed` |
| `legal` mudando conforme cartas ocultas | `LegalActions` depende só de stacks e apostas (teste PROJ-05) |
| Ids de carta derivados da posição no baralho | Cartas não têm id. No dono, o slot é 0..2 local |
| Ordem de chegada da revelação | `CardsRevealed` é um único evento com todas as escolhas |
| Tempo de decisão dos bots revela a força da mão | Atraso uniforme de 2–4 s, independente da decisão |
| Mensagens de erro detalhadas (`"carta 5 inválida"`) | Erros têm só `code` e texto genérico |
| Logs com cartas | Cartas só em `hand_history.summary` (banco). Logs de app em nível ≥ Info nunca contêm valores de carta fechada |
| `hand_history` exposto | Sem endpoint público na v1.0. Fica 30 dias no banco (`HandHistoryRetentionService`, P-80, #185) e até mais 30 no backup remoto, que só sai da VPS cifrado (P-118, #200) e fica no Google Cloud Storage, `us-east1` (D-192). Quem apaga é a regra de ciclo de vida do bucket; a credencial da VPS cria e lê, mas não apaga nem sobrescreve (SEC-R231-01). O Google pode levar até 180 dias para remover de vez o que foi apagado, sempre cifrado. O banco recusa apagar mão com menos de 7 dias, também para a api (P-432, #191) |
| Contagem de jogadores online só de humanos (`GET /api/rooms` `playersOnline`): quem está sentado compara com os assentos ocupados, ou com a contagem antes e depois de um oponente sair, e descobre quem é bot | Toda contagem pública conta **assentos ocupados** (humanos + bots); nenhuma resposta separa humano de bot (SEC-M4L2-02, D-064) |
| Nome de bot que nunca reaparece: como o do humano se repete entre mesas, reencontrar um nome provaria que é humano | Os bots usam um elenco fixo de nomes, estável entre reinícios, e o mesmo nome de bot nunca está em duas mesas ao mesmo tempo (SEC-R226-01, D-179). Aceito: a frequência com que um nome reaparece não é idêntica |

## A3. RNG e embaralhamento
- Produção: `CryptoRandomSource` sobre `RandomNumberGenerator.GetInt32`. Fisher-Yates com rejeição implícita (sem viés de módulo).
- O baralho é gerado e embaralhado **por mão**, dentro do `TableActor`, e nunca é serializado para fora do processo, exceto em `hand_history` **após** o fim da mão.
- `SeededRandomSource` (xoshiro256**) só existe nos assemblies de teste e simulador. Teste de arquitetura: `Limiar.Server` não referencia `SeededRandomSource`.
- Semente dos bots (`01` §9.1): `handId`, `seat` e `turnId` são públicos, então a semente é `HMAC-SHA256(segredo, handId ‖ seat ‖ turnId)`. Sem o segredo, um cliente que conheça o gerador prevê o ruído e os blefes do bot e deduz a força da mão dele.
- O segredo dos bots tem ≥ 32 bytes, sai do CSPRNG e é **novo a cada processo** (SEC-T12-10). Ele não vem da configuração, não é gravado nem logado e nunca vai ao cliente, então ninguém o conhece, nem quem opera o servidor. O `TableActorServices` recusa segredo ausente ou com menos de 32 bytes, em qualquer ambiente. Consequência aceita: depois de um restart, as decisões de um bot não podem ser reproduzidas a partir do log. O simulador e os testes usam segredo próprio, para serem reprodutíveis.

## A4. Autenticação e sessão
- Guest-first: `POST /api/auth/guest` cria `users` + `auth_identities(provider='guest')` + carteira com bônus de cadastro (se o `device_hash` for inédito).
- JWT de 15 min; refresh de 180 dias, rotativo, guardado com hash. Reuso de refresh revogado → revoga **todos** os tokens do usuário (detecção de roubo).
- **Janela de tolerância do reuso (D-053, P-74):** se o refresh apresentado foi revogado **por rotação** há ≤ 60 s e o sucessor dele (emitido naquela rotação) ainda não foi usado nem revogado, é a repetição da mesma rotação (resposta perdida na rede, pedido duplo): o servidor revoga o sucessor e emite um novo par, e a família continua com um só refresh válido. Fora disso (> 60 s, sucessor já usado, ou revogado por reuso/banimento) vale a regra acima. Motivo: a conta guest não tem outra credencial, e revogar tudo por uma falha de rede custa a conta e as fichas. Quem usa um token roubado dentro da janela é cortado no próximo uso do dono legítimo (o sucessor revogado dispara a detecção).
- **Conta `banned`:** o refresh responde `403` sem revogar a chave (P-565, D-197). O access JWT ainda válido de conta suspensa, saindo ou excluída leva `401` no REST e no hub, e a conexão cai, em até 15 s (`AccountGate`, P-566 a); débito, compra e prêmio leem o status na própria transação.
- Refresh revogado por outro motivo não derruba o access JWT de 15 min no REST (aceito, P-75), mas a conexão do hub fecha quando o JWT vence (`CloseOnAuthenticationExpiration`, SEC-M4L-04).
- **Conta salva na loja e exclusão** (`03` §3.8 e §5.1, D-177; código no #240, M4-T33, **conferido pelo Security**, D-204). Regras que o código tem de manter: (a) `link`, `switch` e `delete` pedem o refresh da conta, porque só o JWT, que vai na URL do WebSocket, daria acesso permanente a quem o copiasse (SEC-R222-01); (b) vincular, entrar ou trocar nunca cria, soma nem move ficha; (c) duas contas não dividem mesa se o par {aparelho do cadastro, aparelho da sessão} de uma cruza com o da outra (SEC-R222-03); (d) quem emite sessão trava `users` antes do token e recusa conta que não está `active` (SEC-R222-04); (e) no pedido de exclusão pela web só valem fatos que a mesa não mostra, e a resposta é sempre a mesma (SEC-R222-02); (f) a exclusão roda por função do `limiar_owner`: o `limiar_app` segue sem `DELETE` na conta e na carteira.
- Rate limit REST (ASP.NET `RateLimiter`, depois da autenticação e da autorização): auth 10/min/IP; rewards, shop e cosméticos num balde só de 30/min por usuário (`sub` do JWT; política `user-api`); `/api/ads/session` no próprio balde de 30/min por usuário; pedido sem JWT leva `401` e não consome balde; excesso → `429 RATE_LIMITED` (`03` §3.7). SSV sem limite, mas com verificação de assinatura antes de qualquer acesso ao banco. Lobby (`/api/rooms`, `/api/me`, `/api/wallet`) num balde próprio de 120/min por usuário (política `lobby-api`), que não divide com o `user-api` nem com o de `/api/ads/session` (SEC-M4L2-08, SEC-R141-03; D-163, #201). (D-073)
- **Saldo em cache** (D-163, #201): serve só para exibir (`RebuyOffer.walletBalance`); nenhum débito o lê. Toda operação tira a marca **antes** de ir ao banco (o login diário não tira, e então o saldo é relido), e resultado que se cruzou com outro é relido, nunca aplicado (`03` §5 regra 8). Leitor novo do cache precisa de revisão do Security (`Review201SecurityTests`).
- **Limites do hub** (P-03, P-08, D-136; números em `03` §3.1, §3.3 e §4). Além do limite por conexão, há limites por usuário (comandos, `Rebuy`, conexões por minuto) e por IP (conexões por minuto; IPv6 por /64), que não zeram na reconexão. Conexão acima do limite recebe `429` antes do WebSocket, sem tocar hub, mesa nem snapshot. O IP é o que o `ForwardedHeaders` resolve: com `KnownProxies` errado, todos os jogadores dividem o limite do IP do proxy. Todo estado por usuário ou IP tem teto de chaves e varredura. Log 4109 (conexões demais): no máximo uma linha por minuto e por chave, sem o IP.
- **Filas e idempotência** (D-136): só o que vem do cliente tem teto na fila da mesa; mensagem interna nunca é recusada nem descartada. No teto da idempotência, comando novo é recusado e nenhuma entrada viva é expulsa. Com a área comum cheia, cada usuário ainda tem a própria reserva, então poucas contas não travam os comandos das outras (SEC-R176-01, P-377, D-139).
- **Mesa lenta** (D-136): o Matchmaker espera uma mesa no máximo 2 s, e a desistência é atômica. Comando abandonado nunca é aplicado, e o débito dele é estornado. Se a mesa já está aplicando o comando, ele espera sem prazo, porque estornar ali criaria fichas (P-362, aceita). Passados 4 s, sai o alerta 4405 (A7.3; #187, D-150).

## A5. Anti-colusão e anti-farming (jobs a cada 1 h sobre `hand_history`)

| Sinal | Regra de flag (`security_flags`) |
|---|---|
| Chip dumping | Par ordenado (A → B) em que A deu fold diante da aposta de B (B foi o último a aumentar a rodada) ≥ 5 vezes em 24 h com `H_estimado(A) ≥ 0,8` no showdown hipotético. `H_estimado` é o `H` de `01` §9.2 calculado com o que **A** via no instante do fold (as fechadas dele, as compradas e as abertas dos outros). Folds automáticos (tempo) contam e vão marcados no detalhe (`autoFolds`). Flag na conta de A, com B no detalhe |
| Soft play | Par (A,B) que divide mesa ≥ 20 mãos/24 h e nunca aumentou um contra o outro. Flag na conta de menor id, com o par no detalhe |
| Multi-conta | > 3 contas em 7 dias no mesmo grupo. Por **aparelho** (`device_hash`): contas **criadas** (o bônus de cadastro é 1× por aparelho, então da 2ª conta em diante ninguém mais recebe; o sinal é a tentativa). Por **rede** (IPv4 /24, IPv6 /64, `signup_net_hash`): contas que **receberam** o bônus. Flag de grupo (sem `user_id`), contas no detalhe |
| SSV inválido | Assinatura inválida (log 4201) ou assinatura válida sem crédito (4202: nonce desconhecido, usado, vencido ou de outro usuário; `ad_unit` fora da lista). Contadas em memória e gravadas **agregadas por hora**: uma flag por chave e janela, no máximo 256 chaves por janela (o resto vira `overflow`). O pedido do SSV nunca grava no banco por causa de uma recusa (D-081) |
| AFK farming de pote | Conta com **≥ 10 mãos** em 7 dias e > 30% delas terminadas por remoção AFK, olhando os dois lados, cada um numa flag à parte (`role`): `removed` (a própria conta caiu por tempo) e `beneficiary` (a conta levou o pote de uma mão encerrada por W.O. em que alguém saiu por tempo: fold automático ou remoção AFK). Sem o mínimo de mãos, 1 mão perdida por tempo já seria 100% |
| Repasse de ficha comprada, `purchase_transfer_suspect` (**ainda sem código**, M4-T39) | Conta A comprou nos últimos 7 dias e, desde a compra mais antiga da janela, perdeu para **um mesmo humano B** um líquido ≥ 5.000 fichas **e** ≥ 50% do que comprou. Segundo gatilho: no reembolso de A, a conta é refeita sobre as mãos de A desde a compra que ainda existam (até 30 dias). O cálculo do par está em `02` §8.7. Bot entra na divisão dos ganhos, mas nunca é B. Flag em A, com B no detalhe. No reembolso, havendo B, o PO é avisado na hora. A flag guarda as contas em `from` e `to`, que o comando de suspender confere |
| Reembolso em série, `refund_abuse` (**ainda sem código**, M4-T39) | 3 reembolsos em 180 dias na conta ou no aparelho (`02` §8.7). É a única regra com efeito automático: suspende **compra nova**, nunca a conta nem o jogo, até a revisão. "Aparelho" é um identificador que o app informa, então segura o golpe comum, não o app adulterado (SEC-R220-03). A marca do reembolso entra na mesma transação da retirada das fichas (`03` §3.9.8) |
| Compra que fugiu das travas, `purchase_guard_bypass` (**ainda sem código**, M4-T39) | A dívida, a suspensão ou a trava do comprador novo recusaria a compra, **e** o pagamento veio depois do vencimento da abertura ou, na Apple, ela já tinha outro (`03` §3.9.6). No Google, o 2º pagamento da mesma abertura nem credita, e o dinheiro volta (D-211, IAP-48). O resto é creditado, com flag e aviso ao PO na hora. Na Apple, um "pedir para comprar" aprovado tarde pode marcar à toa: a flag só pede revisão (SEC-R244-01) |

Só conta ↔ conta: bots ficam fora de todas as regras (as fichas deles são da banca). Os limiares são `SecurityJobs:*` (os padrões são os desta tabela); a mesma flag (tipo e sujeito) não se repete dentro da janela da regra. O job roda dentro da api, de hora em hora (a 1ª rodada 5 min depois do boot), e só com PostgreSQL (`Security/Jobs/*`, M4-T13, D-081).

Na v1.0, flags **não** aplicam ban automático: geram fila de revisão manual. A revisão segue o §9 do roteiro `docs/release/ajuste-manual-de-fichas.md` (P-156, D-169, #211): a decisão é uma linha nova de `security_flags` (`kind = flag_review`, com `flag_id`, decisão, revisor e motivo), a última vale e a flag original não muda. `flag_review` e `manual_adjust` (A7.3) são registros, não sinais: nenhum job, consulta de flags ou alerta os conta. "Procedente" sozinho não suspende a conta nem tira ficha: suspender é um passo manual à parte, com três itens de prova e o de acordo do Security (roteiro §11, P-509, D-189, #229). A suspensão muda só `users.status`, pelo `limiar_owner`; a api não tem esse privilégio. As fichas ficam paradas na carteira. O acesso em uso cai em até 15 s, e reativar devolve a mesma conta (D-197).

**Prazo da revisão** (D-150): a flag guarda só os ids de até 20 mãos, e as mãos saem do banco 30 dias depois de terminarem (`03` §5, P-80). Chip dumping e soft play têm cerca de 29 dias a partir da flag; AFK farming, cerca de 23, porque a janela dele é de 7 dias. Quem precisar da prova por mais tempo copia as mãos citadas antes disso. A retenção nunca fica abaixo de 7 dias, a maior janela desta tabela: a api recusa subir com menos, e desde o #191 o banco recusa apagar mão com menos de 168 horas (P-432, D-155).

## A6. Checklist de release (Security aprova)
- [x] PROJ-01..PROJ-07 verdes no CI. (M2-T12, `main` em `469a759`; ver `docs/reviews/m2-t12-security-review.md` §7)
- [x] Teste de arquitetura (tipos públicos/privados, RNG seeded fora do servidor) verde. (M2-T12: `Limiar.Contracts.Tests/ArchitectureTests` + `Limiar.Server.Tests/Security/ArchitectureSecurityTests`; a exceção Hubs→`Engine.Hand` da época, SEC-T12-01, acabou na P-04, #202)
- [x] Captura de frames de WebSocket de uma mão completa revisada manualmente (1 por fase). (M2-T12: `docs/reviews/m2-t12/frames/`, revisão em `docs/reviews/m2-t12-security-review.md` §5)
- [x] `CHECK (balance >= 0)` e todos os UNIQUE de `02` §7 presentes na migração. (M4-T1 #84 + M4-T2 #89: `wallets_balance_check`, `chip_ledger_balance_after_check`, `chip_ledger_idempotency_key_key`, `daily_rewards_log_user_id_reward_date_kind_slot_key`, `daily_rewards_log_slot_check` e o índice único `daily_rewards_log_ad_transaction_id_key` (P-69: mesma semântica de constraint), conferidos com PostgreSQL real pelos `SchemaTests` e pelo `LedgerPgSecurityVerificationTests.P_69_…`; ver `docs/reviews/m4-lote-t2-t3-t19-security-review.md` §10)
- [ ] Verificação SSV testada com assinatura válida, inválida, replay e nonce expirado.
- [ ] Logs de produção amostrados: nenhuma carta fechada, nenhum token.
- [ ] TLS somente; WebSocket sem fallback para long polling (`HttpTransportType.WebSockets`). (Parcial, D-029: a parte "WebSocket sem fallback" está comprovada na API (PR #34: `negotiate` só oferece `WebSockets`; GET de long polling e SSE dão `404`; o upgrade dá `101`) e na borda (`Caddyfile`). A parte "TLS somente" está configurada (a api só usa `expose` na rede interna; o Caddy faz HTTPS automático, redireciona 80 → 443 e manda HSTS), mas falta comprovar: o item só é marcado com a saída do `infra/smoke.sh` verde contra o staging. Ver `docs/reviews/m2-t8-security-review.md` §4)
- [ ] Endpoint `/admin/*` acessível só pela rede interna do Docker.
- [ ] `DevAuth:Enabled` desligado e `ASPNETCORE_ENVIRONMENT` ≠ `Development` em produção/staging; `POST /dev/token` responde `404` (a api também recusa subir com a flag ligada fora de Development). (SEC-T12-08)
- [ ] Tokens de tester (`Limiar.MintToken`, M3-T16): vida ≤ 30 dias (a ferramenta recusa acima disso), rotacionar o `Jwt__Key` revoga todos, nenhum no repositório (nem token nem chave; `MintTokenTests` varre o repositório atrás de JWT). Só com o `Jwt__Key` do staging: a produção não tem token de tester, o acesso é o auth guest (A4, M4-T3). O `Jwt__Key` de produção é gerado à parte (nunca o do staging; conferir por hash, sem expor a chave) e o build `prod` do app ignora `ACCESS_TOKEN` (M3-T4). (SEC-T16-05)
- [x] Papéis do banco no repositório (SEC-M4L-05, D-058): a api conecta como `limiar_app` (não é dona de tabela, sem `ALTER`/`DROP`/`TRUNCATE`/`CREATE`, `UPDATE` só nas colunas de `infra/postgres/grants.sql`); `limiar_owner` só no passo `migrate` do deploy; o compose liga `Persistence__EnforceProductionProfile=true` (a api recusa subir com migração na partida, sem crash recovery, ou conectada como superusuário/dona). (M4-T15 #96 + M4-T25 #97 + M4-T9 #99: `DbRolesTests` com PostgreSQL real prova `DISABLE TRIGGER`, `TRUNCATE`, `DELETE`/`UPDATE` no ledger e `CREATE` recusados e a matriz de grants sem tabela sem decisão; o `DELETE` em `hand_history`, da retenção (P-80, #185), foi **aceito pelo Security** na D-150, sem `UPDATE` nem `TRUNCATE`, com o limite por idade no banco desde o #191 (P-432, D-155: o trigger `hand_history_keep_recent`, do `limiar_owner`, recusa mão com menos de 7 dias); `PersistenceProfileGuard`; `pg_hba.conf` só SCRAM pela rede. Ver `docs/reviews/m4-lote-t4-t9-t11-t15-t25-security-review.md` §4)
- [ ] Papéis do banco no ambiente real: `infra/postgres/verify-roles.sh` verde na VPS de produção e `Persistence__EnforceProductionProfile=true` no ambiente que roda a api (o guard é opt-in, P-97). Conferir no release (M4-T16)
- [ ] **Backup cifrado no ambiente real** (P-98, P-118). O `pg_dump.sh` só envia para um remoto `crypt` do rclone (#200, **conferido pelo Security**, D-165). Marca com a evidência de produção: a saída de uma rodada na VPS com o provedor real, a senha e o sal guardados fora da VPS, e o `restore-test.sh` verde em outra máquina, com o `crypt` recriado só a partir deles (`infra/README.md`). Também: o bucket conferido no console (região `us-east1`, acesso público impedido, acesso uniforme, exclusão reversível desligada, sem versões, regra de ciclo de vida que exclui aos 29 dias); a conta de serviço sem papel no projeto e só com `objectCreator` e `objectViewer` no bucket; a prova de que a VPS não apaga (`rclone deletefile` numa cópia de teste recebe 403); e o monitor (`BACKUP_PING_URL`) ligado. A Política §9 só é publicada depois disso (D-192, SEC-R231-01 e SEC-R231-02)
- [ ] Reação à violação da INV-02 (A7, D-079): `Inv02ReactionTests` (INV02-R1..R5, violação injetada → mesa suspensa, devolução pelo escrow e alerta 4401/4402/4404) verdes no CI; os contadores de A7.4 expostos em `GET /admin/integrity` (só rede interna, `03` §7; #127) e o alerta (EventId 4401, 4402 e 4404 em `Critical` e os contadores "sempre 0" que sobem) ligado no host de produção: `infra/monitor/integrity-watch.sh` no cron, com o bot do Telegram do PO (`TELEGRAM_BOT_TOKEN` e `TELEGRAM_CHAT_ID` no `infra/.env`; M4-T36, D-186). **Marca só com a evidência do alerta disparado no staging** (P-190, roteiro em `infra/README.md`). Revisão do Security do #127 sem veto (D-095); SEC-R127-01..03 corrigidos no #137 e **conferidos pelo Security** (D-109). P-257 corrigida no #151 e **conferida pelo Security** (D-117): alerta pendente reenviado e violação avisada com a api fora do ar. P-288 e P-289 corrigidas no #160 e **conferidas pelo Security** (D-124), também com o `docker compose` real. P-217 (#164) e P-317 (#165) **conferidas pelo Security** (D-129); P-337 e P-338 (#169) **conferidas pelo Security** (D-134): a evidência da P-190 sai com o monitor do #169. Conferir no release (M4-T16)
- [x] Findings da revisão C4 do #112 que bloqueiam o release fechados, com o teste invertido: **SEC-R112-01** (P-146: assento retido por recompra incerta fora do escrow; o crash recovery no meio da retenção cria ou perde fichas), `Security/PostMerge112SecurityReviewTests.SEC_R112_01_*` passando a provar Σ fichas = concedido depois do crash recovery com o assento retido. Marca o `fix/` da P-146 (ver `docs/reviews/m4-t18-112-security-review.md` §8). (`fix/assento-retido-escrow`, D-084: assento retido gravado por delta no fim de mão; `SEC_R112_01_*` invertidos no PostgreSQL real, com e sem o débito incerto gravado; `RetainedSeatEscrowTests` cobre a gravação do fim de mão que falha com e sem commit. Conferência do Security pedida no PR)
- [x] **P-162 (SEC-R117-02)** fechada; ou, no mínimo, o gatilho 3 com escrow sabidamente atrás da mesa sai com o 4404 da diferença (nenhuma ficha some sem alerta). `SEC_R117_02_*` invertido. (P-182; #128, `fix/escrow-atrasado`, D-090: escrow atrasado regravado antes de qualquer cash-out e cash-out em quarentena até a regravação, A7.1.1; o atraso não vira mais gatilho 3, `SEC_R117_02_failed_hand_persist_*` invertido em memória e no PostgreSQL, com e sem commit e com a leitura do ledger que falha; o atraso que o Matchmaker não conhece sai no 4404 de encerramento da mesa suspensa, `SEC_R117_02_escrow_behind_without_*`. **Conferido pelo Security** na revisão pós-merge do #128, D-095: sem veto; SEC-R128-01..03 na M4-T29, nenhum bloqueia o release; ver `docs/reviews/m4-t27-t128-security-review.md`)
- [x] Findings da revisão pós-merge P-111 que bloqueiam o release fechados, com os testes de `Security/PostMergeLote2SecurityVerificationTests.cs` invertidos: **SEC-M4L2-01 (veto, D-065)**, SEC-M4L2-02 (`playersOnline` sem separar bots) e SEC-M4L2-03 (rate limit de A4 em rewards e shop). (#107, D-068: buy-in com replay incerto estorna e recusa, `SEC_M4L2_01_*` invertidos em memória e no PostgreSQL + 3 testes novos; #106, D-070: `playersOnline` = assentos ocupados e política `user-api` por `sub`, `SEC_M4L2_02/03` invertidos; conferido com `Security/PostMergeFixes106107SecurityVerificationTests.cs`. **Veto D-065 retirado (D-073).** Ver `docs/reviews/m4-fixes-106-107-security-review.md`)
- [ ] **Build de produção sem ID de teste do AdMob e só Rewarded no binário** (P-196, SEC-R121-02; P-113; P-195). Todas as barreiras, cada uma com evidência: (a) o app em `prod` recusa qualquer bloco do publisher de teste `3940256099942544` e, sem `--dart-define` real, fica sem vídeo (`rewardedAdUnitId`; `SEC_R121_02_*` invertidos na M4-T28, #132; **conferido pelo Security**, D-099); (b) `tools/check_release_defines.sh` exige `ADMOB_REWARDED_ANDROID` e `ADMOB_REWARDED_IOS` no release e recusa o publisher de teste, com autoteste no CI (#135; **conferido pelo Security**, D-109); as formas de define que ele não lê são recusadas (P-258, #150; **conferido pelo Security**, D-117); ele só protege o `flutter build`, então o release não sai por `./gradlew` nem por um Archive feito à mão no Xcode; (c) `tools/check_ads_formats.sh --self-test` e `--source` no `ci-mobile.yml` (#135; **conferido pelo Security**, D-109); (d) o release roda `tools/check_ads_formats.sh --binary <apk|aab|ipa> --release` sobre o build **sem** `--obfuscate`, com a saída anexada e a do `--self-test` na mesma máquina; a guarda exige ver `RewardedAd` no snapshot (P-258, #150; **conferido pelo Security**, D-117): nenhum formato fora do escopo no snapshot Dart e nenhum ID de **app** de teste no manifesto/`Info.plist` (o iOS sem `ios/Flutter/AdMob.xcconfig` sai com o de teste em silêncio, e só esta busca o pega; P-172, P-209 c; **M4-T16**). O binário é conferido pelos métodos do canal que carregam cada formato e pelas classes que só aparecem com ele, e o `--source` proíbe tudo (P-276, D-117; feito no #159 e **conferido pelo Security** em APK e AAB de release reais, D-124, `docs/reviews/m4-159-160-security-review.md` §2; autoteste com os 10 métodos do canal por extenso e SDK de nova geração recusado no `--source`: P-318, #175, **conferido pelo Security**, D-144). O projeto Android compila com o Flutter estável 3.50.4 e JDK 21, e o CI compila o APK de release (P-287, #161). **Falta a evidência do build oficial** (M4-T16); (e) o Gradle recusa `assembleRelease`/`bundleRelease` com o ID de app de teste, conferido no 1º build real (P-209 c, M4-T16); (f) o servidor de produção com `Ads__AdMob__AdUnitIds__0` e `__1` = os 2 blocos Rewarded reais (sem a chave, a produção recusa todo anúncio; **P-113**, PO). O Google manda no SSV só o número final do bloco, e o servidor compara por ele desde o #236 (P-560, **conferido pelo Security**, D-204). Evidência: a partida da api sem os logs `4208` (ambiente de teste, que aceita qualquer bloco), `4210` (item inválido) e `4211` (chave ausente), e um vídeo real creditado em cada loja; (g) o bloco do experimento da P-173 apagado ou desativado no console (SEC-R223-01); (h) as categorias de aposta e cassino social bloqueadas no console do AdMob, com a tela anexada: no iOS o teto de classificação do app é `MA`, e só esse bloqueio as barra (P-530, SEC-R237-01, D-204). Marca quando (a)–(h) tiverem evidência. Ver `docs/reviews/m4-t10-t28-131-132-security-review.md` §3.3, `docs/reviews/m4-135-137-security-review.md` §2 e `docs/reviews/m4-150-151-security-review.md` §2 e §4
- [ ] **Consentimento dos anúncios** (P-170, D-096; revisões D-099, D-107, D-113 e D-117). (a) O UMP roda antes da sessão do servidor e do primeiro `MobileAds.initialize`/`RewardedAd.load`, e sem `canRequestAds` não há pedido (falha fechada; `consent_test.dart`; **conferido pelo Security**, D-099); (b) pedido com `nonPersonalizedAds: true` em todo estado diferente de `obtained` (`notRequired`, `required`, `unknown`), e com `obtained` a personalização segue a escolha gravada pelo UMP (TC string do IAB TCF, que o SDK lê): `obtained` só diz que o jogador respondeu, não que aceitou (SEC-R132-01). Provado em aparelho com a região EEA forçada: o formulário aparece, **recusar tudo** leva a pedido não personalizado, o ATT só aparece com a mensagem do IDFA configurada (P-207, **P-215**); o texto do `05` §4.6 e de `docs/release/formulario-de-dados.md` diz isso (P-214, #142; **conferido pelo Security**, D-107); (c) o botão `Privacidade dos anúncios` no Perfil onde o UMP exige (`PrivacyOptionsRequirementStatus.required`), com o requisito lido depois de atualizar o consentimento na sessão, sem formulário nem pedido de anúncio (P-216, #142; código **conferido pelo Security**, D-107; botão do #135 **conferido pelo Security**, D-109; uma atualização bem-sucedida vale 24 h para o Perfil, nenhuma num build sem bloco de anúncio, e o vídeo atualiza sempre, dividindo com o Perfil a que estiver em voo: P-249, #147, e P-272, #156, **conferidos pelo Security**, D-113 e D-117; falta a prova em aparelho, **P-215**); (d) a mensagem GDPR configurada no AdMob; a de explicação do IDFA **não** é publicada enquanto só houver anúncio não personalizado (proposta do #227; publicá-la muda o rótulo da App Store e a Política) e a política da LGPD decidida (**P-206**, PO), batendo com a Política de Privacidade (P-64), que também diz que **abrir o Perfil** já contata o Google, antes de qualquer resposta ao consentimento, com os dados e a base legal desse contato (SEC-R142-03, **P-250**: a parte do Mobile foi feita no #147 e **conferida pelo Security**, D-113; falta a Política). O `formulario-de-dados.md` já descreve todo esse contato (#156, **conferido pelo Security**, D-117); falta o §13 dos Termos (SEC-R147-04, **P-274**, PO e advogado). Marca quando (b)–(d) tiverem evidência
- [ ] **Conta salva na loja e exclusão** (M4-T33 e M4-T34; D-179). ACC-01..14 e DEL-01..10 (`03` §3.8.11) verdes, código conferido pelo Security, prova real em iPhone e Android com o formato do `teamPlayerId` fixado (P-540), restauração de backup com a lista de exclusões reaplicada e nunca de cópia com mais de 40 dias, inclusive as da hospedagem (P-541; a Política promete isso). O código do servidor (#240) foi **conferido pelo Security** em `5a6f551` (D-204, `docs/reviews/lote-d196-security-review.md`). O app (#243) foi **conferido pelo Security**, com o iOS só por leitura (D-210, `docs/reviews/lote-d206-security-review.md`): conta que já existe só é vinculada com toque do jogador, porque o vínculo não se desfaz. Falta: a prova em aparelho nas duas lojas (P-630, com a entrada automática, recuperar, conflito e excluir), o 1º build do iOS (P-631), a Política e o formulário dizendo que o kit do Play Games liga na abertura e envia dados de uso e de diagnóstico, mesmo de quem não salva a conta (P-632), e a lista de exclusões ligada no cron de produção, com o monitor e uma restauração feita com ela
- [ ] **Compra de fichas** (M4-T38 a M4-T40; D-179). A venda sai **ligada** no lançamento (decisão do PO, P-567), então tudo isto é exigido: IAP-01, IAP-06..33 (`02` §8.9) e IAP-34..48 (`03` §3.9.15) verdes, código conferido pelo Security (a spec foi, em `a800e94`, D-210), uma compra e um reembolso reais de ponta a ponta em cada loja, com o que o `03` §3.9.14 lista como não provado (P-621), a chave de desligar a venda testada em produção, a chave do sandbox desligada depois da revisão da Apple, os alertas 4802 a 4812 chegando ao PO pelo monitor, a conta de serviço do Google própria da compra e com permissão só no app Limiar, o staging sem as chaves das lojas e sem a assinatura do Pub/Sub, a lista dos comandos do PO saindo da VPS de hora em hora, e P-568 (idade), P-569 (dados do vendedor), P-570 e P-624 (Política: o registro da compra de conta excluída é pseudonimizado, não anônimo; P-623) resolvidas

## A7. Reação à violação da INV-02 (M4-T20, D-079)

A INV-02 (regra de ouro 6) é conferida em produção por dois detectores, e o Matchmaker vê mais dois sinais da mesma classe (dinheiro da mesa sem lastro no ledger). Os quatro levam à mesma reação. Princípio: **o ledger é a verdade** (regra de ouro 5); quando a mesa e o dinheiro de fora divergem, a mesa para e cada assento recebe o que o escrow tem, nunca o número da mesa. Isso não cria fichas, mesmo com o detector errado, **nas mãos conferidas**: no gatilho 2 o lado do ledger é conferido **antes** de gravar o fim da mão (P-160, D-084), e a mesa é suspensa com o escrow sem ela. Com assento em quarentena ou retido **nada fica adiado** (SEC-M4L2-07, D-167, #212): o lado do ledger é conferido antes de gravar contra o livro **mais o que está em voo** (cada operação sem resposta pode ou não ter sido aplicada; P-181, D-090), então um excesso sem débito também não é gravado nem pago; e, depois de gravar, `Σ escrow == ledger`, porque cada operação em voo mexe nos dois na mesma transação. A exceção é o lado do escrow do gatilho 2 (o ledger bateu e o escrow gravado não): aí o escrow já tem a mão, e a diferença `ledger − escrow` sai no 4404 da mesa (A7.2, A7.3). E nenhuma ficha some sem alerta: a mesa suspensa, ao ser encerrada, confere **sempre** o ledger dela e alerta o que sobrou além do que os 4404 anteriores já disseram (P-182, P-202; A7.3).

### A7.1 Gatilhos

| # | Gatilho | Onde | Quando | O que indica |
|---|---|---|---|---|
| 1 | **INV-02 da mesa** (`TableCashBook`) | `TableActor` | cada lote aplicado | o engine mexeu em stack ou pote sem evento de dinheiro (fichas criadas ou perdidas na mesa) |
| 2 | **`INV-02-LEDGER`** (SEC-T8-02, `03` §5 regra 6) | Matchmaker | cada `PotsAwarded` e cada regravação do escrow atrasado (A7.1.1) | mesa ≠ ledger ou escrow (ex.: recompra aplicada sem débito, débito que a mesa nunca recebeu); ou o escrow **recusou** a gravação (delta negativo, `CHECK (stack >= 0)`: o espelho do escrow do Matchmaker diverge do banco; P-183, D-090) |
| 3 | **Cash-out recusado** pela carteira (SEC-T8-03) | Matchmaker | resposta do cash-out de um `PlayerRemoved`, no laço ou na repetição da quarentena | `INVALID_AMOUNT`: a mesa paga mais do que o escrow tem (bug; o escrow atrasado por uma gravação que falhou **não** chega aqui: A7.1.1); `NOT_SEATED`: o assento não tem escrow (no laço; na quarentena `NOT_SEATED` continua sendo "já pago" ou "não havia escrow", `03` §5 regra 7); outro código: escrow órfão. Vale também para o estorno de um buy-in que não sentou ninguém: `INVALID_AMOUNT` se o stack do escrow não é mais o do buy-in (só por bug; P-137, D-144) |
| 4 | **Estorno de recompra recusado** pela carteira (SEC-T8-07, desfecho "estorno pendente" da C3) | Matchmaker | a carteira responde e recusa o `revert:{chave}`, no laço ou na repetição de um assento retido | o débito está no ledger (e no escrow) e a mesa não recebeu nada |

A falha **sem resposta** da carteira não é gatilho: continua na quarentena e na retenção de `03` §5 regra 7 (a `INV-02-LEDGER` da mesa segue valendo, contando o que está em voo; mais de 5 min no mesmo assento vira alerta, A7.4).

**Trava de instância** (SEC-M4L2-06, D-167, #212; `03` §5 regra 4): sem ela outra api pode ter subido e devolvido os escrows destas mesas. Todo débito do Matchmaker confere no banco, antes e depois, que a mesma sessão ainda a segura; perdida antes, recusa sem gravar; perdida durante, estorna e a mesa não recebe as fichas. A devolução de escrow órfão também a exige. Cash-out, estorno e gravação de mão seguem. A janela que resta, a trava que cai depois da 2ª conferência, é pega pelo gatilho 2: o `crash_refund` da outra api baixa o ledger, e a mesa é suspensa antes de gravar. A trava é reconhecida pelo `pid` da sessão (SEC-R212-01, Info, aceito).

**Fora da A7:** o crash no meio de uma retenção (SEC-R112-01) não passa por nenhum gatilho e não precisa: desde a P-146 (D-084) o escrow do assento retido acompanha a mesa **por delta**, na mesma instrução e na mesma mão das outras cadeiras (`03` §5 regras 2 e 7), então o crash recovery do boot paga o stack da mesa do retido (mais o débito incerto, se ele foi gravado e não estornado) e Σ fichas = concedido. Na mesa suspensa, o escrow do retido congela junto com o das outras cadeiras.

#### A7.1.1 Escrow atrasado (P-162, SEC-R117-02, D-090)

Quando a gravação de um fim de mão fica sem resposta (ou a leitura do ledger antes dela, SEC-R122-03), o escrow da mesa fica **atrasado**: inteiro na mão anterior, ou inteiro nesta se gravou sem resposta (`03` §5 regra 7). O Matchmaker sabe disso pelo espelho do escrow (cada assento com mais de uma mão-base possível) e não deixa o atraso virar o gatilho 3:

1. **Regravação antes de qualquer cash-out da mesa.** Antes de pagar quem sai, o Matchmaker regrava, numa instrução só e na mesma mão, cada assento atrasado com o que a mesa diz que ele tem (a última mão liquidada mais as recompras depois dela; quem saiu: o que a mesa deve). Tudo vem do espelho, que é por ocupante (o buy-in o recomeça e o assento solto o apaga), então a regravação nunca alcança o escrow de outro ocupante e a mesa nunca fica com o vencedor numa mão e o perdedor noutra. Antes de gravar, confere o lado do ledger com o livro daquele momento (P-160; o cash-out que está saindo ainda não foi pago), e depois o lado do escrow, como no fim de mão: divergência é o gatilho 2.
2. **Sem banco, o cash-out espera.** Se a regravação fica sem resposta, o cash-out vai para a quarentena (`03` §5 regra 7) **sem ir à carteira**: a cada repetição o Matchmaker tenta a regravação no laço, e só depois dela o cash-out é pago, com o valor da mesa. Nenhum cash-out é pago contra o escrow atrasado (nem o de quem perdeu a mão, que caberia nele).
3. **A mão seguinte também põe em dia.** A gravação do fim de mão seguinte leva junto as linhas atrasadas de quem não está na mão (saiu e espera o cash-out com a linha ainda no escrow).
4. **`INVALID_AMOUNT` com o escrow atrasado não é gatilho 3.** Um cash-out em quarentena que volta `INVALID_AMOUNT` enquanto o escrow está atrasado espera a regravação e repete com a mesma chave (a recusa não gravou nada).
5. **Mesa suspensa com o escrow atrasado** (outro gatilho, inclusive a conferência da própria regravação): o escrow congela atrasado e cada assento recebe o escrow sem a mão não gravada (A7.2 item 4). Como nenhum cash-out foi pago contra o escrow atrasado, a mão é anulada para todos, como no crash recovery; os cash-outs que esperavam a regravação saem como devolução pelo escrow, não como gatilho 3.

Escrow atrás da mesa **sem** o Matchmaker saber (bug no espelho) continua caindo no gatilho 3; a ficha que a devolução não acerta sai no 4404 de encerramento (A7.3, P-182).

### A7.2 Reação: mesa suspensa

1. **Sem mão nova.** A mesa para de iniciar mãos: no gatilho 1, no próprio lote (o `TableActor` liga o modo drain dele mesmo); nos outros, assim que o Matchmaker reage. A mão em curso vai até o fim e no `HandCleanup` seguinte todos saem, como no drain de `03` §9, só desta mesa; entre mãos, saem já.
2. **Sem dinheiro novo.** Nenhum assento novo (humano, fila ou bot: a troca bot → humano pendente vai para outra mesa); a recompra é recusada com `SERVER_DRAINING` antes de qualquer débito (a repetição de uma chave já processada continua devolvendo o desfecho gravado); bots não recompram.
3. **Escrow congelado.** O Matchmaker não grava mais stacks no escrow da mesa (nem o delta de um assento retido, P-94/P-146) nem confere a `INV-02-LEDGER` dela. Quando o estorno de um retido responde, nada é gravado: o escrow dele já está no mesmo ponto das outras cadeiras.
4. **Devolução pelo escrow.** O cash-out de cada `PlayerRemoved` da mesa suspensa paga o **stack do escrow** do assento (fim da última mão gravada + recompras debitadas depois), não o `PlayerRemoved.CashOut`, com a chave de sempre (`cashout:{mesa}:{assento}:{versão}`). É o crash recovery (`03` §5 regra 4) de uma mesa só: toda mão cujo fim não foi gravado no escrow é anulada no dinheiro (a da violação e, se o fim da anterior ainda estava na fila do Matchmaker, também ela), e quem saiu no meio dela antes da suspensão perde a contribuição no pote, como no LED-05 (P-79); essas fichas não voltam para ninguém e saem no 4404 (do gatilho 2, ou o de encerramento da mesa, A7.3). Escrow atrasado (A7.1.1): a mão não gravada é anulada para todos. Assento sem escrow: nada a pagar, alerta 4404. Carteira sem resposta: quarentena (`03` §5 regra 7), que lê o escrow e paga fora do laço.
5. **Fim.** A mesa é destruída quando o último assento esvazia (quarentena e retenção seguram o assento como hoje). O jogador fica livre para entrar noutra mesa assim que o escrow dele volta (`ALREADY_SEATED` só enquanto houver escrow). Sem ban e sem flag automática (A5); a mesa não fica parada esperando um operador.

Por gatilho:

| # | Além da suspensão |
|---|---|
| 1 | A mesa suspende antes de o Matchmaker gravar o fim da mão da violação: o escrow fica no último fim de mão bom e as fichas criadas não são pagas. |
| 2 | **Lado do ledger, antes de gravar** (P-160): o ledger da mesa diverge do livro + pendentes → a mesa é suspensa **sem gravar** a mão da divergência, e a devolução paga o escrow do último fim de mão bom mais os débitos depois dele. Ledger menor que a mesa (fichas na mesa sem débito; o caminho conhecido foi fechado pela M4-T19): o excesso não sai da mesa (INV02-R2). Ledger maior (débito que a mesa não recebeu): o escrow ainda tem o débito e a devolução o paga de volta (`SEC_R117_01_*`). **Lado do escrow, depois de gravar**: o ledger bateu e o escrow gravado não (ex.: escrow sem débito, INV02-R7); a devolução paga esse escrow. Com assento em quarentena ou retido, o lado do ledger compara com o livro mais o que está em voo (cash-out em quarentena: 0 ou o valor; recompra incerta: 0 ou o débito; cash-out esperando a retenção: o valor; P-181, `SEC_R122_02_*`), e o lado do escrow exige `Σ escrow == ledger` na mesma consulta (SEC-M4L2-07, `HeldSeatAuditTests`, `Review212SecurityTests`). Limite dessa tolerância (SEC-R128-03): um débito sem mesa de valor **igual** a uma dessas somas passa pelo lado do ledger. Num assento **na** mão, a gravação absoluta do fim da mão o apaga do escrow, o lado do escrow acusa nessa mesma mão e ele volta pelo 4404 da mesa (ajuste manual), não pela devolução; num assento **fora** da mão o escrow ainda o guarda, a conferência acusa quando a operação em voo se resolve, e a devolução o paga. A regravação do escrow atrasado (A7.1.1) passa pelas mesmas duas conferências. **Recusa do escrow** (P-183): a gravação que o `CHECK (stack >= 0)` recusa (delta negativo, bug no espelho) não é repetida (erro não transitório) e suspende a mesa sem gravar a mão. Nos dois lados, se `ledger ≠ escrow` na leitura, sai o 4404 da mesa com `ledger − escrow` (positivo: fichas debitadas que a devolução não paga, inclusive o que quem saiu no meio da mão anulada deixou no pote; negativo: excesso pago). O 4401 leva ledger, escrow e livro. Falso positivo do detector custa só o drain da mesa. |
| 3 | O assento recusado devolve o escrow na hora, com a chave `{chave do cash-out}:e` (antes o escrow ficava órfão e o usuário preso em `ALREADY_SEATED` até reiniciar). `NOT_SEATED` no laço: nada a devolver (alerta 4404: as fichas da mesa não tinham lastro). |
| 4 | **No laço** (a mesa recusou e o estorno volta com erro): a suspensão vem antes do próximo fim de mão, então o escrow do assento ainda tem o débito e a devolução o paga de volta (as fichas do débito não somem mais). A chave continua com o desfecho "estorno pendente" em memória (C3, P-141): a repetição devolve a recusa enquanto o jogador está sentado e `NOT_SEATED` depois que a suspensão o tira; nos dois casos é recusa, nunca "aplicada", e sem débito novo. **Na repetição fora do laço** (assento retido cujo estorno, sem resposta antes, volta com erro; P-161): o escrow do retido acompanhou a mesa por delta e ainda guarda o débito confirmado (`stack da mesa + débito`), tenha ou não terminado uma mão na retenção: a devolução pelo escrow paga o débito de volta e não sai 4404 (INV02-R6). |

### A7.3 Alerta

O alerta é o log estruturado com `EventId` fixo (`Limiar.Server.Tables.IntegrityLog`), com a mensagem começando por `ALERTA INV-02`:

| EventId | Nome | Nível | Quando | Campos |
|---|---|---|---|---|
| 4401 | `IntegrityViolation` | `Critical` | cada gatilho de A7.1 | gatilho, mesa, mão/versão, números (mesa, livro, ledger, escrow, chave, código) |
| 4402 | `IntegrityTableSuspended` | `Critical` | uma vez por mesa suspensa | mesa, gatilho |
| 4403 | `IntegrityEscrowRefund` | `Warning` | cada devolução pelo escrow | mesa, assento, chave, valor pago, valor da mesa |
| 4404 | `IntegrityManualAdjust` | `Critical` | fichas que a reação não acerta: assento sem escrow, devolução recusada (gatilhos 1, 3 e 4); no gatilho 2, `ledger ≠ escrow` da mesa (P-160); **mesa suspensa encerrada** (todo assento pago ou devolvido): o servidor confere **sempre** o ledger da mesa, tenha ou não havido 4404 antes nela, e dá o 4404 da mesa com `ledger final − Σ 4404 já dados na mesa` quando isso não for 0 (P-182; P-202, SEC-R128-02, D-099). A soma conta só os 4404 medidos no ledger da mesa: o da mesa no gatilho 2 (`ledger − escrow`) e o de devolução pelo escrow recusada (o escrow fica para o crash recovery). O 4404 de assento sem escrow (fichas da mesa sem lastro, nunca debitadas) não entra, porque não mexeu no ledger. Positivo = fichas debitadas que ninguém recebeu de volta e que nenhum alerta anterior contou; negativo = pagas a mais (ou um alerta anterior maior que a perda). **Crash recovery** (P-186, #137; P-256, #155): logo depois da última devolução de cada mesa, o 4404 da mesa se o ledger dela é diferente do escrow que resta nela (0, no caso comum), com `ledger − escrow` (P-418, #192). A soma dos 4404 anteriores se perde no reinício, então este valor **substitui** os que a mesa já deu; não se soma a eles. Uma recuperação interrompida já alertou as mesas que esvaziou; a que ficou com escrow é conferida no boot que a terminar. **Janela aceita** (P-297, D-117): se o processo morre entre o último commit da mesa e o log, ou se um commit sem resposta só termina depois da verificação, o 4404 não sai, mas a diferença continua no ledger e a consulta de `docs/reviews/m4-155-156-security-review.md` §2.3 a acha. **Ledger não conferido** (P-217, SEC-R128-04 e SEC-R155-01, #164; conferido na D-129): se a leitura fica sem resposta, no encerramento da mesa suspensa ou no crash recovery, sai um 4404 da mesa **sem valor**, com o texto "ledger não conferido, diferença desconhecida". Ele diz que ninguém mais vai conferir aquela mesa, não que falta ou sobra ficha. No crash recovery há um caso em que o boot seguinte ainda pode conferi-la (a devolução falhou e não deu para saber se a mesa ficou sem escrow): aí um segundo 4404, com valor, **substitui** o primeiro. Como agir: "Conferir a mesa à mão", abaixo | mesa, assento e chave (ou a mesa inteira, no gatilho 2 e no encerramento), valor (nenhum em "ledger não conferido") |
| 4405 | `TableStuck` | `Critical` | uma mesa trava **aplicando** um comando do Matchmaker, que espera por ela sem prazo (P-362, #187; `03` §4): ninguém entra, sai nem recompra em mesa nenhuma. Uma vez por travamento, 4 s depois do envio. Não é violação da INV-02, e nenhuma ficha está em risco | mesa, pedido (texto fixo), tempo de espera |
| 4406 | `TableUnstuck` | `Warning` | a mesa do 4405 respondeu | mesa, pedido, tempo de espera |

**Conferir a mesa à mão** (4404 "ledger não conferido"; D-129):

1. **Esperar a mesa não ter mais escrow.** Depois de um crash recovery que caiu, isso é depois do próximo boot completo. Antes disso, o ledger sozinho mostra a diferença **mais** o escrow que ainda vai voltar, e ajustar por ele pagaria em dobro.
2. **A diferença é `ledger da mesa − escrow da mesa`** (consulta em `docs/reviews/m4-164-165-security-review.md` §2.4, conferida em teste). Deu 0: nada a ajustar.
3. **Um valor só por mesa.** A diferença lida no ledger já inclui os 4404 da mesa inteira que saíram antes, e um 4404 com valor que saia depois a repete: não somar um ao outro. Descontar só o que **já foi ajustado** à mão nessa mesa.
4. **O 4404 do crash recovery traz só a diferença real** (P-418, SEC-R187-02, #192; conferido na D-155): `ledger − escrow que resta na mesa`. O escrow que resta sai num `Warning` à parte ("ainda tem N fichas em escrow") e **não se ajusta**: volta no próximo pedido do jogador, de mesa ou de anúncio, e à banca no boot seguinte. Quem devolver esse escrow confere a mesa de novo e pode repetir a **mesma** diferença num segundo 4404, mesmo depois do ajuste, porque o `admin_adjust` não entra no ledger da mesa: vale a regra 3. **Valor negativo** = fichas pagas a mais. A causa conhecida era a P-437 (SEC-R192-01): o banco ainda **executava** a gravação do fim de mão quando o boot pagou, e um assento saiu pelo stack antigo. Desde o #196 o boot espera essas escritas por até 5 s antes de listar o escrow (`03` §5 regra 4; D-160), e desde o #245 (P-581) o fim de mão trava os assentos na mesma ordem do boot. A mistura só acontece num caso raro, aceito como Info: a escrita **começa** depois da espera, sem `Warning`; também pode dar valor positivo. A escrita que já executava e passa dos 5 s não mistura mais: sai o `Warning` "uma escrita do processo anterior em table_escrow não terminou", o boot cai sem pagar a mão dela, e o seguinte paga a mão inteira, sem 4404. **Como reconhecer:** a chave `crash:{mesa}:{assento}:{mão}:…` leva a mão paga, e na mistura os assentos da mesa saem com mãos diferentes (quem sentou depois da última mão sai com 0, e isso é normal). Guardar o log e comparar com a última mão da mesa no `hand_history`, se ela chegou a gravar, antes de ajustar. Valor negativo **sem** mãos diferentes é outro bug: abrir finding.
5. **O 4404 de um escrow órfão devolvido** (P-402, #187) já desconta o escrow que resta na mesa. Vale a regra 3: o do crash recovery da mesma mesa pode incluir a mesma diferença.
6. **O 4404 de assento sem escrow não entra na conta**: essas fichas nunca foram debitadas e, se tivessem sido, já apareceriam na diferença do ledger. O alerta de encerramento aponta para esta regra (SEC-R164-01, P-337, #169; conferido na D-134).

**Leitura do escrow sem resposta depois de gravar a última mão** (P-322, **aceita**, D-129): se a mesa fecha sem ter sido suspensa, ninguém repete essa conferência e sai só um `Critical` sem EventId. Não precisa de 4404, porque o lado do ledger daquela mão já foi conferido antes de gravar e o cash-out paga o valor da mesa, não o do escrow. Escrow a mais some com a linha dele, sem pagar ninguém; escrow a menos faz a carteira recusar o cash-out, que é o gatilho 3 (4401, 4402 e o 4404 de encerramento). Se o processo cai antes de a mesa fechar, o crash recovery confere o ledger dela (`P_322_*`).

Página o operador: qualquer 4401, 4402, 4404 ou 4405. No 4405, se não vier o 4406, guardar o log e reiniciar a api à mão (`infra/README.md`). O ajuste manual usa `admin_adjust` (`03` §5) e segue **só** o roteiro `docs/release/ajuste-manual-de-fichas.md` (P-152, D-169, #211; conferido na D-170): os SQL de `docs/qa/ajuste-manual*.sql` rodam como `limiar_app`, que não altera nem apaga linha do ledger; recusam mesa que ainda tem escrow; e só aceitam conta que operou na mesa, com valor até o **pendente** dela (`ledger − escrow − Σ admin_adjust da mesa`) e no sinal dele. Motivo e operador ficam em `security_flags` (`kind = manual_adjust`), que não é flag de abuso e não entra na fila de A5. O pendente é da mesa inteira: se um assento recebeu a mais o que faltou a outro, ele dá 0 e o roteiro não acerta as contas; o sinal disso é o da regra 4 (mãos diferentes nas chaves `crash:`), e o caso vem ao Security. O Security revisa todo ajuste e todo encerramento sem ajuste. Logs do alerta não levam carta nem token (A2.3).

### A7.4 Contadores

| Contador | Onde | Tipo | Sinal |
|---|---|---|---|
| `ConservationViolations` | `TableActor` (por mesa) e Matchmaker (acumulado, P-192) | total | gatilho 1 (sempre 0) |
| `LedgerViolations` | Matchmaker | total | gatilho 2 (sempre 0) |
| `CashOutRefusals` | Matchmaker | total | gatilho 3 (sempre 0) |
| `SuspendedTables` | Matchmaker | total | mesas suspensas (sempre 0) |
| `CashOutReplays` | Matchmaker | total | SEC-M4L-02 (sempre 0) |
| `UncertainRebuys` | Matchmaker | total | recompra incerta (P-94); conta também o gatilho 4 |
| `UncertainBuyIns` | Matchmaker | total | buy-in incerto (D-068) |
| `QuarantinedSeats`, `RetainedSeats` | Matchmaker | agora | carteira sem resposta |
| `LongHeldSeats` | Matchmaker | total | assento há mais de 5 min em quarentena ou retido pela **mesma** operação (SEC-M4L2-07, D-167): alerta, mas não é violação da INV-02 |

Os "sempre 0" diferentes de 0 são bug crítico e já saem como 4401. O `LongHeldSeats` também **página** o operador (log `Critical` sem EventId e o monitor): as fichas do jogador esperam a carteira, que não responde ou recusa sempre. Não se ajusta à mão: elas ainda voltam sozinhas. Conta uma vez por operação e só zera no reinício. Os outros são **observação** (não página): crescendo, ou `QuarantinedSeats`/`RetainedSeats` > 0 por muito tempo, é carteira instável. O `UncertainBuyIns` conta também o replay **não `Ok`** depois de uma tentativa que lançou (SEC-FX-01, P-138): chave antiga repetida (o `commandId` do cliente na chave do buy-in, até a P-136) ou de outra conta. Ele sobe sem débito e sem perda de fichas; só preocupa junto com erros da carteira no log.

**Fora do processo** (M4-T27, #127, D-091): `GET /admin/integrity` devolve estes contadores em JSON, só números (nenhuma mesa, usuário, carta ou token), só para a rede interna (`404` vazio de fora; `03` §7). O gatilho 1 aparece duas vezes: `conservationViolations`, acumulado desde o boot (P-192), e `conservationViolationsActiveTables`, a soma das mesas **ainda ativas**, que cai quando a mesa suspensa é encerrada (só observação). Os totais valem desde o boot e voltam a 0 no reinício; `bootedAtMs` diz quando o processo subiu. O alerta de produção é o `infra/monitor/integrity-watch.sh`, no cron do host a cada minuto: lê o log da api atrás de 4401, 4402, 4404 e 4405 (fonte principal) e compara os contadores "sempre 0" e o `longHeldSeats` (#212) **um a um** com a rodada anterior (para log perdido; `bootedAtMs` novo zera a base), e notifica o PO pelo Telegram (`sendMessage`, M4-T36, D-186; P-190) só com EventId, contagens e nomes de contador; mesa, chave e valor ficam no log local. `QuarantinedSeats`/`RetainedSeats` > 0 por 5 rodadas viram um aviso no log do cron, sem acordar ninguém: podem ser quarentenas curtas em sequência. O **mesmo** assento parado por mais de 5 min é o `longHeldSeats`, que alerta. O alerta que o Telegram recusa fica pendente e é reenviado, sem heartbeat, até a entrega; com a api fora do ar, a violação lida no log é avisada sem os contadores (P-257, D-115; conferido na D-117). **Limites:** a entrega é pelo menos uma vez; o que o log mostrar depois da última rodada se perde se o container for recriado, por isso o deploy roda o monitor entre o drain e a troca (`infra/README.md`, "Atualizar"); cada leitura tem prazo de até 10 s, só `2xx` com `"ok":true` é entrega e o pendente fica guardado sem Telegram configurado (P-288 e P-289, #160; conferido na D-124); com o disco cheio e o canal no ar, o mesmo alerta sai a cada minuto até haver espaço; se a leitura do **log** falha ou passa do prazo, os contadores são lidos assim mesmo e o que subiu é avisado (SEC-R160-01, P-317, #165; conferido na D-129); a rodada sai **2**, sem heartbeat, também quando avisou ou só reenviou um alerta pendente (SEC-R165-01, P-338, #169; conferido na D-134), porque o log não foi lido e o deploy não pode trocar o container; a janela do log não anda, então a mesma violação pode dar um segundo aviso quando o log volta. O 4405 também não tem contador (P-362). O 4404 não tem contador: o do encerramento e o do crash recovery só existem no log, e enquanto ele não puder ser lido só a falta do heartbeat (`ALERT_HEARTBEAT_URL`) e o log do cron mostram que algo está errado.

### A7.5 Testes (`Limiar.Server.Tests/Security/Inv02ReactionTests.cs`)

| ID | Cenário (violação injetada) | Esperado |
|---|---|---|
| INV02-R1 | Gatilho 1: 10 fichas criadas no stack de um assento no meio da mão | Nenhuma mão nova; todos saem no cleanup; cada um recebe o escrow do último fim de mão bom; `Σ carteiras + bancas + escrow` = concedido; 4401 e 4402 no log; a mesa é destruída |
| INV02-R2 | Gatilho 2: recompra aplicada na mesa sem débito | Suspensão no fim da mão, **sem gravar** a mão (P-160); devolução pelo escrow anterior; recompra seguinte recusada com `SERVER_DRAINING` sem débito; `Σ` = concedido; 4401 e 4402, sem 4404 |
| INV02-R3 | Gatilho 3: a carteira recusa o cash-out (`INVALID_AMOUNT`) | O assento devolve o escrow com `{chave}:e`; o usuário entra noutra mesa (sem `ALREADY_SEATED`); mesa suspensa; 4401 e 4402 |
| INV02-R4 | Gatilho 4 no laço: débito → mesa recusa → estorno recusado | A repetição da chave devolve a recusa; mesa suspensa antes do próximo fim de mão; o débito volta pela devolução do escrow (`Σ` = concedido); 4401 e 4402 |
| INV02-R5 | Quarentena: cash-out sem resposta e, na repetição, recusado (`INVALID_AMOUNT`) | Devolução do escrow fora do laço, assento solto, mesa suspensa; 4401 e 4402 |
| INV02-R6 | Gatilho 4 fora do laço (P-161): débito gravado sem resposta (assento retido), mãos jogadas na retenção, estorno recusado com o débito confirmado | Escrow do retido = stack da mesa + débito, na mão das outras cadeiras; mesa suspensa; o débito volta pela devolução (`Σ` = concedido); 4401 e 4402, sem 4404 |
| INV02-R7 | Gatilho 2, lado do escrow (P-160): escrow de um assento com fichas sem débito | Suspensão depois de gravar a mão; 4401 e 4404 da mesa com `ledger − escrow = −50`; a devolução paga o escrow |
| INV02-R8 | Gatilho 3 pelo estorno do buy-in (P-137): débito gravado sem resposta e stack do escrow mudado antes do estorno (`PgReview180SecurityTests.SEC_R180_revert_with_a_different_stack_*`) | Mesa suspensa; o escrow **inteiro** volta ao dono com `{chave}:e` (`Σ` = concedido); o jogador entra noutra mesa |

Escrow atrasado e assento em quarentena ou retido (D-090, D-167; `Security/StaleEscrowTests.cs`, `Review117SecurityTests.SEC_R117_02_*`, `Review122SecurityTests.SEC_R122_02_*`):

| ID | Cenário | Esperado |
|---|---|---|
| ESC-01 | Gravação do fim de mão sem resposta (sem e com commit) ou leitura do ledger sem resposta; os humanos saem no cleanup dessa mão (`SEC_R117_02_failed_hand_persist_*`, também no PostgreSQL) | Regravação antes do 1º cash-out; cada um recebe o valor da mesa; sem gatilho 3 nem suspensão; `Σ` = concedido |
| ESC-02 | Escrow fora do ar no fim da mão e na saída (`Cash_outs_wait_in_quarantine_*`) | Nenhum cash-out pago enquanto atrasado; quarentena; o escrow volta → regravação no laço → valor da mesa; `Σ` = concedido |
| ESC-03 | Quem saiu no meio da mão espera o cash-out e a gravação dessa mão falha (`The_next_hand_brings_the_blocked_leaver_*`) | A gravação da mão seguinte leva a linha dele, com o que a mesa deve, na mão das outras cadeiras |
| ESC-04 | Assento solto e ocupado de novo com o escrow atrasado (`Rewrite_never_reaches_a_new_occupant_*`) | A regravação não toca o buy-in do novo ocupante; `Σ` = concedido |
| ESC-05 | Débito sem mesa injetado com o escrow atrasado (`Rewrite_checks_the_ledger_first_*`) | A regravação acusa antes de gravar (gatilho 2); devolução pelo escrow sem a mão, para todos; sem gatilho 3; `Σ` = concedido |
| ESC-06 | Escrow atrás da mesa sem o Matchmaker saber (`SEC_R117_02_escrow_behind_without_*`) | Gatilho 3; `Σ` = concedido − 50 e 4404 de 50 no encerramento da mesa |
| ESC-07 | Fichas sem débito com um assento em quarentena (`SEC_R122_02_*`) | O lado do ledger acusa antes de gravar; mesa suspensa; `Σ` = concedido; sem 4404 |
| ESC-08 | O escrow recusa a gravação (`P_183_*`; no PostgreSQL, `Pg_negative_delta_is_an_escrow_refusal`) | Uma tentativa só; 4401 do gatilho 2; mesa suspensa com o escrow da mão anterior; `Σ` = concedido |

---

# Parte B — QA

## B1. Testes unitários do motor (`Limiar.Engine.Tests`)

Framework: xUnit + FluentAssertions + FsCheck. Todo teste usa `SeededRandomSource` ou baralho "armado" (`RiggedDeckProvider(params sbyte[])`), ambos no projeto `Limiar.Engine.Testing`. Cobertura mínima: 90% no engine, 100% em `Betting/`, `Pots/` e `Showdown/`.

| ID | Área | Cenário | Resultado esperado |
|---|---|---|---|
| DECK-01 | Baralho | Composição | 35 cartas, contagens de `01` §2, soma 77 |
| DECK-02 | Baralho | Uniformidade do shuffle (1e6 embaralhamentos, seed fixa) | Qui-quadrado posição×valor com p > 0,01 |
| LIM-01 | Limite | 80.000 sorteios | Cada valor de 5..12 com 12,5% ± 0,5% |
| DEAL-01 | Distribuição | 6 jogadores | 3 cartas cada, ordem a partir do primeiro a agir, `deckCount` = 17 |
| REV-01 | Revelação | Todos escolhem antes do deadline | `CardsRevealed` imediato com todas as escolhas |
| REV-02 | Revelação | 1 jogador não escolhe | Slot aleatório (seed), +1 strike |
| REV-03 | Revelação | Jogador troca a escolha 2× | Vale a última |
| BET-01 | Apostas | Ante dinheiro morto | `currentBet` = 0 no início da rodada 1 |
| BET-02 | Apostas | Fold com check disponível | `ILLEGAL_ACTION` |
| BET-03 | Apostas | Bet abaixo do ante | `INVALID_AMOUNT` |
| BET-04 | Apostas | Raise mínimo após bet de 30 | `minRaiseTo` = 60 |
| BET-05 | Apostas | All-in incompleto (raise < incremento) | Não reabre para quem já agiu |
| BET-06 | Apostas | All-in completo | Reabre a ação |
| BET-07 | Apostas | Todos all-in no ante | Rodadas 1 e 2 puladas, compras acontecem |
| BET-08 | Apostas | Sobra 1 não desistente na rodada 1 | Payout por W.O., sem compras, sem showdown |
| BET-09 | Apostas | Aposta não paga (POT-03) | 180 devolvidos antes do `BuildPots` |
| BET-10 | Apostas | Stack < ante | All-in no ante, elegível só ao pote principal |
| HIT-01 | Compras | Ordem das voltas | Primeiro a agir → sentido horário, pulando quem parou ou desistiu |
| HIT-02 | Compras | Jogador all-in | Participa das compras |
| HIT-03 | Compras | Estourado pode puxar | Aceito; −1 o salva (RANK-01) |
| HIT-04 | Compras | Stay trava | Hit posterior → `ILLEGAL_ACTION` |
| HIT-05 | Compras | Baralho acaba no meio da volta | Fase termina e quem não parou vira Stay |
| RANK-01 | Ranking | Exemplo 4 de `01` | X vence por quantidade de cartas |
| RANK-02 | Ranking | Válida 3 × estourada +1 | Válida vence |
| RANK-03 | Ranking | `L = 8`, todos estouram com 10 e 9 | 10 vence (maior soma). Com 10 × 10, vence quem tem mais cartas; mesmas cartas → divide |
| RANK-04 | Ranking | Total e cartas iguais | Divide |
| RANK-05 | Ranking | Total negativo (−1, −1, 1 = −1) | Válida; perde para qualquer válida maior |
| POT-01 | Potes | Exemplo 1 de `01` §10 | Potes 240/300/200; pagamentos A 240, B 300, D 200 |
| POT-02 | Potes | Exemplo 2 de `01` §10 | Potes 205/225/160; A 103, B 327, C 160 |
| POT-03 | Potes | Exemplo 3 de `01` §10 | Devolução de 180 |
| POT-04 | Potes | Ficha ímpar com 3 empatados, pote 100 | 34/33/33 na ordem de ação |
| POT-05 | Potes | Níveis de all-in iguais | Potes consecutivos com os mesmos elegíveis são mesclados |
| POT-06 | Potes | Propriedade (FsCheck): contribuições aleatórias | `Σ pots == Σ contrib` e `Σ pagamentos == Σ pots` |
| AFK-01 | Timer | Timeout com `toCall = 0` | Check + strike |
| AFK-02 | Timer | Timeout com `toCall > 0` | Fold + strike |
| AFK-03 | Timer | 2 timeouts seguidos (atravessando mãos) | Remoção, fold, cash-out do stack |
| AFK-04 | Timer | Timeout → ação voluntária → timeout | Strikes = 1 (zerou no meio) |
| AFK-05 | Timer | `TurnTimeout` com `turnId` antigo | Ignorado |
| CASH-01 | Mesa | Sair no meio da mão | Fold, cash-out, assento livre no cleanup |
| CASH-02 | Mesa | Recompra acima do máximo | `INVALID_AMOUNT` |
| CASH-03 | Mesa | Entrar no meio da mão | Status `waiting` até a próxima mão |
| CASH-04 | Mesa | Stack 0 sem recompra em 10 s | Removido (`broke`) |
| BOT-01 | Bots | Exemplo de `01` §9.4 | `P_bust` = 16/29, `H` ≈ 0,749, decisões por perfil |
| BOT-02 | Bots | Mesma entrada + mesma seed | Mesma decisão (stateless/determinístico) |
| BOT-03 | Bots | 100.000 contextos aleatórios | 0 ações ilegais (0 `BOT_FALLBACK`) |
| BOT-04 | Bots | Bot recebe só a `SeatView` | Compila sem acesso a `HandState` (teste de arquitetura) |

## B2. Testes de servidor (`Limiar.Server.Tests`)

| ID | Cenário | Esperado |
|---|---|---|
| PROJ-01 | Mão completa com 6 clientes SignalR reais (in-memory `WebApplicationFactory`); captura todos os frames de cada cliente | Para todo frame do cliente S, todo objeto carta de assento ≠ S com `faceUp:false` **não tem** `value` nem `slot`. Carta sem assento no frame (`CardsDealt.yourCards`) é do destinatário: quem está sentado e espera a próxima mão recebe `yourCards: null` (SEC-R167-01, P-339, `ProjectionLeakTests.CardsDealt_of_a_seated_player_waiting_*`) |
| PROJ-02 | Mesmo cenário; frames de S antes do `ShowdownRevealed` | Nenhuma ocorrência das chaves `total`, `busted`, `rank` |
| PROJ-03 | Mão terminada por W.O. | Nenhum frame contém valor de carta fechada do vencedor ou dos desistentes |
| PROJ-04 | Fold antes do showdown | `ShowdownRevealed` não inclui o desistente |
| PROJ-05 | Duas mãos idênticas em stacks/apostas, mas cartas diferentes | `legal` idêntico byte a byte |
| PROJ-06 | Reconexão no meio da mão (nova conexão) | `TableSnapshot` correto; a conexão antiga não recebe mais nada |
| PROJ-07 | `TableSnapshot` de S em `Dealing.ChoosingReveal` (`03` §3.6 `reveal`), com o mesmo estado público (mesmo `stateVersion` e `serverTime`) e escolhas diferentes dos outros assentos: (a) outro assento escolheu slot 0 × slot 2; (b) outro assento escolheu e trocou × só escolheu; (c) S ainda não escolheu × S escolheu | (a) e (b): snapshot de S idêntico byte a byte. `reveal.readySeats` = assentos com `PlayerReady` nesta mão; `reveal.deadline` = `RevealPhaseStarted.deadline`; `reveal.yourChoice` = `{slot:null}` → `{slot:n}` só para S; em qualquer outra fase `reveal: null` |
| HUB-01 | Comando com `tableId` de outra mesa | `NOT_SEATED` + log de segurança |
| HUB-02 | Mesmo `commandId` 2× | Mesmo ack, efeito aplicado 1 vez |
| HUB-03 | 50 comandos em 1 s | `RATE_LIMITED`; desconexão no 3º excesso |
| HUB-04 | Gap de `stateVersion` | O cliente de teste chama `Resync` e converge |
| LED-01 | 2 compras simultâneas com saldo para 1 | 1 sucesso, 1 `402`; saldo ≥ 0 |
| LED-02 | Callback SSV repetido 5× | 1 crédito |
| LED-03 | 4º anúncio no dia | Recusado pelo UNIQUE |
| LED-04 | Login diário às 23:59:59Z e às 00:00:01Z | 2 resgates válidos (dias diferentes), streak +1 |
| LED-05 | Crash simulado com mesas ativas | No boot, todo escrow volta à carteira; `Σ carteiras + house` = valor antes da 1ª mão anulada |

**Conta salva na loja e exclusão:** ACC-01..14 e DEL-01..10, definidos em `03` §3.8.11 (M4-T33, #240).

**Ainda sem código** (entram com ele; a definição fica num lugar só):

| IDs | Onde estão | Task |
|---|---|---|
| IAP-01, IAP-06..33 (compra de fichas; 02 a 05 não são usados) | `02` §8.9 | M4-T39, M4-T40 |
| IAP-34..48 (compra de fichas no servidor: avisos, exclusão, travas, privilégios, prazos, logs, fuga das travas, formato do recibo, 2º pagamento da mesma abertura) | `03` §3.9.15 | M4-T39 |

## B3. Simulador bot-vs-bot (`Limiar.Simulator`)

### B3.1 Execução
```
dotnet run --project backend/tests/Limiar.Simulator -- \
  --hands 10000 --seed 42 --tables 8 --players 4-6 --tier rookie \
  --profiles conservative:0.4,aggressive:0.3,bluffer:0.3 \
  --churn 0.02 --afk-rate 0.01 --out sim-report.json
```
- Roda o **mesmo** `HandEngine` + `BotPolicy` da produção, sem rede, sem delays (tempo virtual).
- `--churn`: probabilidade por mão de um assento sair e outro entrar (testa entrada e saída).
- `--afk-rate`: probabilidade de um "jogador" simulado não agir (testa timeouts e remoção AFK).
- Fichas de buy-in e recompra saem de um `VirtualHouse` contábil.
- Reprodutível: mesma `--seed` → mesmo `sim-report.json` byte a byte.
- `--seed random` sorteia a seed no CSPRNG e a imprime no log (mínimo por PR, B3.4). `--max-duration-ms N` faz o próprio simulador falhar se passar de N ms de parede. Saída: 0 ok, 1 violação/`delta ≠ 0`/tempo, 2 erro de uso.
- Fluxos de aleatoriedade separados por mesa (motor e simulador) derivados da seed; as mesas jogam uma mão por vez em rodízio. Bots decidem com `BotSeed.Compute(handId, seat, turnId, segredo)`, com segredo derivado da seed.

### B3.2 Invariantes verificadas após **cada** evento de domínio
Na prática, depois de cada comando aplicado à mesa: o estado resultante é conferido inteiro, e cada evento do lote que carrega potes, pagamentos ou stacks (`BettingRoundEnded`, `PotsAwarded`, `BetPlaced`, `PlayerRemoved`…) é conferido um a um (D-018). Exceção lançada pelo motor também é violação (`ENGINE`).

| ID | Invariante |
|---|---|
| INV-01 | **Conservação na mão**: `Σ stack_p + Σ handContrib_p == Σ stackInicioDaMão_p` |
| INV-02 | **Conservação global**: `Σ stacks em mesa + Σ potes abertos + Σ cash-outs == Σ buy-ins + Σ recompras` |
| INV-03 | `Σ pots.amount == Σ handContrib` (após `BuildPots`) e `Σ pagamentos == Σ pots.amount` |
| INV-04 | Nenhum stack, contribuição ou pote negativo |
| INV-05 | Cartas: `deckCount + Σ cartas em mãos == 35` e o multiconjunto total é igual à composição de `01` §2 |
| INV-06 | Todo pote tem ≥ 1 elegível; todo elegível é não desistente com `handContrib ≥ nível` |
| INV-07 | Ao fim da rodada de apostas: todo não desistente e não all-in tem `roundContrib == currentBet` |
| INV-08 | No máximo 1 `ToActSeat`; o jogador da vez não está folded, stayed (nas compras) nem all-in (nas apostas) |
| INV-09 | `L ∈ [5,12]` e cada jogador tem 3 cartas iniciais e exatamente 1 revelada após `ChoosingReveal` |
| INV-10 | Toda ação do bot é legal (0 `BOT_FALLBACK`) |
| INV-11 | Toda mão termina (no máximo 6 × 35 turnos de compra + rodadas de aposta finitas) |
| INV-12 | Projeções: para cada evento e cada assento, `PROJ-01/02` aplicadas sobre o JSON gerado (depende do `Projector` do servidor: entra em M2-T10) |

Violação → o simulador para, grava `failure-<seed>-<handNumber>.json` (estado completo + log de eventos) e sai com código 1.

### B3.3 Relatório (`sim-report.json`)
```json
{
  "seed": 42, "hands": 10000, "violations": 0, "botFallbacks": 0,
  "config": { "tier": "rookie", "ante": 10, "tables": 8, "players": "4-6", "churn": 0.02, "afkRate": 0.01 },
  "chips": { "totalBuyIns": 4120000, "totalCashOuts": 3987000, "onTables": 133000, "delta": 0 },
  "byProfile": {
    "conservative": { "handsPlayed": 16120, "winRate": 0.18, "netPerHandInAntes": -0.41, "foldRate": 0.52, "allInRate": 0.08, "hitRate": 0.31, "bustAtShowdown": 0.09 },
    "aggressive":   { "handsPlayed": 12090, "winRate": 0.22, "netPerHandInAntes":  0.37, "foldRate": 0.28, "allInRate": 0.07, "hitRate": 0.49, "bustAtShowdown": 0.21 },
    "bluffer":      { "handsPlayed": 12110, "winRate": 0.20, "netPerHandInAntes":  0.12, "foldRate": 0.35, "allInRate": 0.09, "hitRate": 0.40, "bustAtShowdown": 0.15 }
  },
  "hand": { "showdownRate": 0.71, "forfeitRate": 0.29, "avgPotInAntes": 14.8, "sidePotRate": 0.06, "allInHandRate": 0.22,
            "allBustedRate": 0.03, "deckExhaustedRate": 0.004, "avgTurnsPerHand": 17.2 },
  "limits": { "5": 0.124, "6": 0.126, "7": 0.125, "8": 0.125, "9": 0.124, "10": 0.126, "11": 0.125, "12": 0.125 },
  "activity": { "botCommands": 167735, "seated": 3125, "rebuys": 3139, "leaves": 287, "forfeitsMidHand": 123,
                "afkTimeouts": 1732, "afkRemovals": 20, "brokeRemovals": 2780 }
}
```
(Valores ilustrativos de formato; não são metas.)
- O tempo de parede (`durationMs`) **não** entra no relatório: sai no log do console. Assim a mesma seed gera o mesmo arquivo byte a byte (D-018).
- Definições: `handsPlayed` = participações em mãos; `winRate` = mãos em que recebeu parte de algum pote; `netPerHandInAntes` = Σ (stack final + cash-out no meio da mão − stack inicial) / ante / `handsPlayed`; `foldRate` = participações terminadas em fold (inclui sair/AFK); `allInRate` = participações em que o assento ficou all-in em algum momento da mão (ante, pagamento ou aposta que consome o stack; conta uma vez, mesmo que a parte não coberta volte depois) / `handsPlayed`; `hand.allInHandRate` = mãos com ao menos um assento all-in / mãos; `hitRate` = Puxar / (Puxar + Parar); `bustAtShowdown` = estourados / mãos no showdown; `chips.totalBuyIns` inclui recompras; `delta = totalBuyIns − totalCashOuts − onTables`.
- Falha grava `failure-<seed>-<mão global>.json` na pasta do `--out` (ou `--failure-dir`): violações, comando, `TableState` antes/depois, comandos e eventos da mão (incluindo os de entrada/saída antes do `StartHand`), perfis e a linha de comando de reprodução.

### B3.4 Critérios de aceite

| Critério | Limite |
|---|---|
| `violations` | 0 em 10.000 mãos × 5 seeds (CI noturno: 1.000.000 de mãos) |
| `chips.delta` | 0 exatamente |
| `botFallbacks` | 0 |
| Tempo no CI | 10.000 mãos < 60 s |
| Nenhum perfil dominante | `|netPerHandInAntes|` ≤ 1,5 para todos os perfis, medido na **média das 5 seeds** (o resultado de uma seed isolada tem desvio-padrão de ~1–2 só por sorte; ajuste em `bots.json` pelo Game Designer) |
| Mínimo obrigatório por PR em `Engine/`, `Bots/` ou `Pots/` | 1.000 mãos com seed aleatória registrada no log |

## B4. Carga e resiliência
- Ferramenta: `Limiar.LoadTest` (console .NET com N clientes SignalR que jogam com `BotPolicy`).
- Cenário: container `api` limitado a 900 MB, 1.000 conexões, 250 mesas, 30 min.
- Aceite: p95 comando→evento < 150 ms, RSS < 800 MB estável (sem crescimento > 5% nos últimos 15 min), 0 erros 5xx, INV-02 verificada via banco no fim.
- Caos: `docker kill api` no meio da carga → no boot, LED-05 verde.

## B5. Mobile (`mobile/test`)

| ID | Tipo | Cenário |
|---|---|---|
| MOB-01 | Unit | `HubClient` aplica `v == last+1`, ignora `v ≤ last`, chama `Resync` em gap |
| MOB-02 | Unit | `ServerClock`: mediana de 5 amostras; o timer usa `deadline − serverNow` |
| MOB-03 | Widget/golden | Mesa com 4, 5 e 6 jogadores em 360×640 e 430×932; botões na zona do polegar |
| MOB-04 | Integração (servidor fake) | App em background 8 s durante o turno → volta → snapshot → timer correto |
| MOB-05 | Integração | Sem rede por 20 s → reconecta → snapshot; sem ações duplicadas (mesmo `commandId`) |
| MOB-06 | Integração | Rewarded: `onUserEarnedReward` não muda o saldo local; só o `GET /rewards/status` muda |
| MOB-07 | Estático | Nenhum código em `lib/` calcula total de mão alheia, vencedor ou pote (revisão + lint de imports: `features/table` não importa nada com nome `rank`, `pot`, `evaluator`) |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000 | Versão inicial | Security & Anti-Cheat, QA & Simulador |
| 2026-12-04 | D-017 | Revisão do engine (M1-T15): A2.1 esclarece carta revelada de quem saiu na janela, slot oculto também no showdown e "cartas fechadas" de quem desistiu; A3 exige semente de bot com HMAC e segredo do servidor | Security & Anti-Cheat |
| 2026-12-04 | D-018 | B3: invariantes conferidas por comando + por evento de pote/stack; `durationMs` sai do relatório (reprodutibilidade byte a byte); `config` e `activity` no relatório; definições das métricas; INV-12 adiada para M2-T10 (M1-T12) | QA & Simulador |
| 2026-12-05 | D-022 | B3: critério "nenhum perfil dominante" passa a ser a média das 5 seeds, não cada seed (ruído por seed ~1–2; aprovado pelo PO) | QA & Simulador |
| 2026-12-05 | D-024 | B2: PROJ-07 (snapshot em `ChoosingReveal` não revela a escolha de outro assento; `reveal` de `03` §3.6); A2.1 cita `reveal.readySeats`/`yourChoice`; A6 passa a PROJ-01..07 | Backend & Engine Dev |
| 2026-12-06 | D-027 | A6: itens 1–3 marcados pela revisão M2-T12 (PROJ-01..07 e testes de arquitetura verdes na `main` `469a759`; captura de frames por fase revisada em `docs/reviews/m2-t12-security-review.md`). Findings: 0 Crítico/Alto, 5 Médio, 3 Baixo, 4 Info | Security & Anti-Cheat |
| 2026-12-06 | D-029 | Revisão pós-merge da M2-T8 (#35): 0 Crítico/Alto, 2 Médio, 2 Baixo, 2 Info, sem veto ao gate M2. O SEC-T8-01 (repetir a chave de recompra cria fichas sem débito; latente, sem caminho pelo fio) veta a M4-T18 sem `fix/recompra-replay-sem-debito`. #34 fecha SEC-T12-02/05. A6 item 7 segue desmarcado: o WebSocket-only está comprovado; o TLS-only depende do `smoke.sh` no staging. Ver `docs/reviews/m2-t8-security-review.md` | Security & Anti-Cheat |
| 2026-12-07 | SEC-T12-08 | A6: novo item de checklist (`DevAuth:Enabled` desligado e ambiente ≠ Development em staging/produção; `/dev/token` = 404). `/dev/token` passa a exigir `Development` + `DevAuth:Enabled`; a flag fora de Development falha a partida | Backend & Engine Dev |
| 2026-12-09 | D-040 | A6: item de tokens de tester (M3-T16) · aprovado pelo Security (`docs/reviews/m3-t16-security-review.md`) | Backend |
| 2026-12-09 | SEC-T16-05 | A6, item de tokens de tester: acrescenta a chave de produção gerada à parte (conferida por hash) e o build `prod` sem `ACCESS_TOKEN`, para o item poder ser conferido no release. Revisão da M3-T16: 0 Crítico/Alto/Médio, 3 Baixo, 5 Info, sem veto | Security & Anti-Cheat |
| 2026-12-16 | D-052 | A6 item 4 marcado (CHECK e UNIQUE de `02` §7 na migração, P-69 fechada). Revisão pós-merge de #83/#88/#89 (P-72): D-051 aprovada com condições; 0 Crítico/Alto, 1 Médio, 4 Baixo, 3 Info, sem veto. Ver `docs/reviews/m4-lote-t2-t3-t19-security-review.md` | Security & Anti-Cheat |
| 2026-12-16 | D-053 | A4: janela de tolerância de 60 s no reuso de refresh (P-74) e fechamento da conexão do hub no `exp` do JWT (P-75, SEC-M4L-04) | Security & Anti-Cheat |
| 2026-12-16 | D-058 | A6: item dos papéis do banco (`limiar_app`/`limiar_owner`, perfil de produção da api, `verify-roles.sh`; SEC-M4L-05, condição da D-052). Item novo, desmarcado: o Security marca na revisão da M4-T15 | Backend & Engine Dev |
| 2026-12-18 | D-064 | Revisão pós-merge de #93, #96, #97, #98 e #99 (P-111): A6 com o item dos papéis marcado na parte do repositório e dois itens novos (papéis na VPS; findings que bloqueiam o release); A2.3 com a contagem de online (o "é bot" de A2.1 vale para agregados). Findings: 0 Crítico, 1 Alto, 2 Médio, 1 Baixo, 6 Info. Ver `docs/reviews/m4-lote-t4-t9-t11-t15-t25-security-review.md` | Security & Anti-Cheat |
| 2026-12-18 | D-065 | **Veto** do SEC-M4L2-01 (replay de buy-in depois de falha transitória senta sem débito, regra de ouro 6): bloqueia o release (M4-T16) e o PostgreSQL em produção até `fix/buyin-replay-apos-falha`; não bloqueia o staging | Security & Anti-Cheat |
| 2026-12-18 | D-073 | Revisão pós-merge de #107 e #106 (P-133): os dois aprovados; **veto D-065 retirado** (SEC-M4L2-01 corrigido). A6: item dos findings que bloqueavam o release marcado (6 de 13). A4: rate limit descrito como implementado (balde único por `sub` em rewards, shop e cosméticos, depois da autenticação). Findings: 0 Crítico/Alto/Médio, 1 Baixo (anterior ao #107), 4 Info. P-124 decidida (D-074: o `commandId` não entra na chave do buy-in). Ver `docs/reviews/m4-fixes-106-107-security-review.md` | Security & Anti-Cheat |
| 2026-12-19 | D-079 | A7 (M4-T20): reação à violação da INV-02. Quatro gatilhos (INV-02 da mesa, `INV-02-LEDGER`, cash-out recusado SEC-T8-03, estorno de recompra recusado SEC-T8-07) → mesa suspensa: sem mão nova, sem dinheiro novo, escrow congelado e cash-out pago pelo escrow (crash recovery de uma mesa só); alerta por `EventId` 4401–4404; contadores e o `UncertainBuyIns` com replay não `Ok` (SEC-FX-01). A6: item da reação e item do **SEC-R112-01** (P-146, revisão C4 do #112: assento retido fora do escrow, condição de release que o `fix/` da P-146 marca); A7.1 registra que esse caso fica fora dos gatilhos. Condição C1 da revisão do #117 (D-082, P-163): a garantia "não cria fichas" vale para os gatilhos 1, 3 e 4 (no 2, P-160); o registro do ajuste no gatilho 2 é o 4401; gatilho 4 fora do laço grava o stack só se uma mão terminou na retenção; repetição `NOT_SEATED` depois da saída; `INVALID_AMOUNT` também pela gravação do fim de mão que falhou (P-162). Testes INV02-R1..R5 | Security & Anti-Cheat |
| 2026-12-19 | D-084 | A7 e A6 (`fix/assento-retido-escrow`; Backend & Engine Dev, Security revisa no PR): **P-160** (SEC-R117-01) gatilho 2 confere o ledger antes de gravar o fim da mão e suspende sem gravar; 4404 da mesa quando `ledger ≠ escrow`; a garantia "não cria fichas" passa a valer no lado do ledger do gatilho 2. **P-161** (SEC-R117-03) gatilho 4 fora do laço paga o débito confirmado pela devolução do escrow, sem 4404. **P-146** (SEC-R112-01) assento retido gravado por delta: o crash no meio da retenção sai da lista "fora da A7" e o item do A6 é marcado; SEC-R117-04 (retido sempre na mão das outras cadeiras). A7.5: INV02-R2 atualizado, INV02-R6 e INV02-R7 novos. Condição C3 da revisão do #122 (D-088): "não cria fichas" vale nas mãos conferidas; com a `INV-02-LEDGER` adiada, o excesso sem débito é pago e sai no 4404 (SEC-R122-02, P-181) | Backend & Engine Dev |
| 2026-12-20 | D-090 | A7 e A6 (`fix/escrow-atrasado`; Backend & Engine Dev, Security revisa no PR): **P-162** (SEC-R117-02) A7.1.1 nova: escrow atrasado (gravação do fim de mão ou leitura do ledger sem resposta) regravado do espelho, a mesa inteira na mesma mão, antes de qualquer cash-out, com as duas conferências; sem banco, o cash-out espera na quarentena; a mão seguinte leva as linhas atrasadas de quem saiu; `INVALID_AMOUNT` com escrow atrasado não é gatilho 3; mesa suspensa atrasada anula a mão para todos. **P-182**: item do A6 (marcado) e 4404 de encerramento da mesa suspensa com ledger ≠ 0 (A7.3). **P-181** (SEC-R122-02): com a auditoria adiada, o lado do ledger confere com o que está em voo; só o lado do escrow espera (abertura da A7 e gatilho 2). **P-183** (SEC-R122-05): recusa do escrow (delta negativo) é gatilho 2, sem repetir. A7.5: ESC-01..08. O `03` §5 (regras 2, 6 e 7) fica para a P-185 | Backend & Engine Dev |
| 2026-12-20 | D-095 | Revisão pós-merge do Security do #127 e do #128 (P-200), sem veto (`docs/reviews/m4-t27-t128-security-review.md`). **A7.4** (P-191): a exposição fora do processo deixa de ser "a P-150" e passa a ser `GET /admin/integrity` + `infra/monitor/integrity-watch.sh`, com os limites SEC-R127-01/03. **A6**: o item da reação ganha o texto novo e continua desmarcado até a evidência em staging (P-190); o item da P-162 fica conferido pelo Security. **A7.2** gatilho 2: limite da tolerância do P-181 (SEC-R128-03). **A5** (P-155): lado da conta e mínimo de 10 mãos no AFK farming, multi-conta por contas criadas (aparelho) e bonificadas (rede), SSV inválido agregado por hora (D-081), `H_estimado` da visão do próprio jogador com os folds automáticos marcados, só conta ↔ conta. Findings SEC-R128-01..03 e SEC-R127-01..03 → P-201..P-204 (M4-T29) | Security & Anti-Cheat |
| 2026-12-20 | D-099 | Revisão pós-merge do Security do #131 (M4-T10) e do #132 (M4-T28) (P-205): #131 aprovado, #132 aprovado com condições de release, sem veto (`docs/reviews/m4-t10-t28-131-132-security-review.md`). **A6**: dois itens novos, desmarcados: build de prod sem ID de teste do AdMob e só Rewarded no binário (P-196, P-113, P-195; fecham na M4-T30, M4-T16 e com o PO) e consentimento dos anúncios (UMP antes do primeiro `load`, `npa` fora de `obtained`, `obtained` segue o TCF, botão de privacidade; fecham com P-206..P-208 e P-214..P-216). **A7.3** e abertura da A7 (P-202, SEC-R128-02): o encerramento da mesa suspensa confere sempre o ledger e alerta `ledger final − Σ 4404 já dados na mesa` (só os 4404 medidos no ledger); o código é da M4-T29. Findings SEC-R131-01..02, SEC-R132-01..04 e SEC-R128-04 → P-214..P-217 | Security & Anti-Cheat |
| 2026-12-21 | D-107 | Revisão pós-merge do Security do #141 (`/api/me.equipped`, SEC-M4L2-05 a/b) e do #142 (consentimento no Perfil, `AuthException` no app): #141 aprovado, #142 aprovado com condições de release, sem veto (`docs/reviews/m4-141-142-security-review.md`). **A6**, item do consentimento (segue desmarcado): P-214 e P-216 conferidas; a Política de Privacidade passa a ter de cobrir o contato com o Google ao abrir o Perfil. Findings SEC-R141-01..03 e SEC-R142-01..04 → P-246..P-250 | Security & Anti-Cheat |
| 2026-12-21 | D-109 | Revisão pós-merge do Security do #135 (M4-T30), do #137 e do #138 (M4-T29) (P-229, P-230): os três aprovados, sem veto (`docs/reviews/m4-135-137-security-review.md`). **A6**: guardas de anúncio, botão de privacidade e monitor conferidos; condições de uso das guardas (P-258); nenhum item marcado. **A7.3**: o 4404 do crash recovery (P-186) traz o ledger inteiro da mesa e substitui os anteriores. **A7.4**: contador acumulado do gatilho 1, `bootedAtMs`, comparação um a um e limites novos do monitor. **B1/B3.3** (P-231): BOT-01 com `H` ≈ 0,749 (`01` §9.4, D-103); `byProfile.allInRate` e `hand.allInHandRate` descritos. Findings SEC-R135-01..03 e SEC-R137-01..04 → P-256..P-258 e P-260 | Security & Anti-Cheat |
| 2026-12-22 | D-113 | Revisão pós-merge do Security do #146 (`sku` malformado na loja e log do `503`) e do #147 (UMP no Perfil, erros nas Recompensas e na loja, textos de release) (P-261): #146 aprovado, #147 aprovado com condições de release, sem veto (`docs/reviews/m4-146-147-security-review.md`). **A6**, item do consentimento (segue desmarcado): P-249 e a parte do Mobile da P-250 conferidas; entra a P-274 (textos). Findings SEC-R146-01 e SEC-R147-01..04 → P-271..P-274 | Security & Anti-Cheat |
| 2026-12-22 | D-117 | Revisão pós-merge do Security do #150 (guardas de release de Ads) e do #151 (monitor da INV-02) (P-286): #150 aprovado com condições de release, #151 aprovado, sem veto (`docs/reviews/m4-150-151-security-review.md`). **P-276 decidida:** a busca no binário troca as 10 classes que o plugin sempre leva pelos métodos do canal que carregam cada formato. **A6**: item do build com as guardas da P-258 conferidas e as condições P-276 e P-287; item da INV-02 com a P-257 conferida; nenhum item marcado. **A7.4**: limites do monitor reescritos. Findings SEC-R150-01..04 e SEC-R151-01..04 → P-276, P-288 e P-289; P-287 (o projeto Android não compila com o Flutter estável). **Também o #155 e o #156** (`docs/reviews/m4-155-156-security-review.md`): os dois aprovados, sem veto. **A7.3**: 4404 do crash recovery por mesa (P-256), janela aceita (P-297) e a lacuna SEC-R155-01 (P-217). **A6**, consentimento (segue desmarcado): P-272, P-273 e o texto do Mobile na P-274 conferidos | Security & Anti-Cheat |
| 2026-12-22 | D-124 | Revisão do Security, antes do merge, do #159 (guarda do binário, P-276) e do #160 (monitor da INV-02, P-288 e P-289): os dois aprovados, sem veto (`docs/reviews/m4-159-160-security-review.md`). **A6**: item do build com a P-276 conferida em builds reais (falta o build oficial); item da INV-02 com a P-288 e a P-289 conferidas; nenhum item marcado. **A7.4**: limites do monitor reescritos. Findings SEC-R159-01, SEC-R159-02 e SEC-R160-01 → P-317 e P-318 | Security & Anti-Cheat |
| 2026-12-22 | D-129 | Revisão do Security, antes do merge, do #164 (4404 "ledger não conferido", P-217) e do #165 (monitor sem o log, P-317) (`docs/reviews/m4-164-165-security-review.md`). **A7.3**: a lacuna SEC-R155-01 sai; entram o 4404 sem valor, a regra para conferir a mesa à mão e a **P-322 aceita**. **A7.4**: limite do monitor sem o log reescrito e saída 2 confirmada. **A6**: item da INV-02 com a P-217 e a P-317 conferidas; nenhum item marcado. Findings SEC-R164-01 e SEC-R165-01 → P-337 e P-338 | Security & Anti-Cheat |
| 2026-12-22 | D-134 | Revisão do Security, antes do merge, do #169 (texto do 4404 de encerramento, P-337; saída 2 do monitor sem o log, P-338) e do #171 (testes de vazamento e de espera, P-339, P-333 e P-332): os dois aprovados, sem veto e sem pendência nova (`docs/reviews/m4-169-171-security-review.md`). **A7.3** e **A7.4**: saem o aviso do texto errado e a exceção da saída 1. **A6**: item da INV-02 com a P-337 e a P-338 conferidas; nenhum item marcado. **B2**: PROJ-01 cita quem espera a próxima mão | Security & Anti-Cheat |
| 2026-12-22 | D-139 | Revisão do Security do #174 (`415` na loja, P-271) e do #176 (limites de taxa, filas e espera do Matchmaker, P-03 e P-08): os dois aprovados, sem veto (`docs/reviews/m4-174-176-security-review.md`). **A4**: limites do hub, filas, idempotência e mesa lenta. SEC-R176-01 (P-377) corrigido no #176, antes do merge. P-362 confirmada como Baixo, fora do release | Security & Anti-Cheat |
| 2026-12-23 | D-144 | Revisão do Security do #179 (permissões do CI, P-260), do #175 (guarda de anúncios, P-318, pós-merge) e do #180 (estorno do buy-in × commit em voo, P-137; só o Matchmaker senta um humano, P-68): os três aprovados, sem veto (`docs/reviews/m4-175-179-180-security-review.md`). **A1**: entrada na mesa. **A6**: item do build com a P-318 conferida; nenhum item marcado. **A7.1** e **A7.5**: gatilho 3 no estorno do buy-in (INV02-R8). Finding SEC-R180-01 → P-402 (Baixo, fora do release) | Security & Anti-Cheat |
| 2026-12-23 | D-150 | Revisão do Security, antes do merge, do #185 (retenção de 30 dias do `hand_history`, P-80) e do #187 (escrow órfão, P-402; alerta de mesa travada, P-362): os dois aprovados, sem veto (`docs/reviews/m4-185-187-security-review.md`). **A2.3**: por quanto tempo a mão existe. **A4**: mesa lenta cita o 4405. **A5**: prazo da revisão manual. **A6**: `DELETE` do `hand_history` aceito; nenhum item marcado. **A7.3** e **A7.4**: 4405 e 4406, e como conferir o 4404 do crash recovery antes de ajustar (SEC-R187-02, P-418). Finding novo: SEC-R185-01 → P-432 (Baixo, fora do release) | Security & Anti-Cheat |
| 2026-12-23 | D-155 | Revisão do Security, antes do merge, do #191 (trava de idade no `hand_history`, P-432; teste do relógio, P-433) e do #192 (crash recovery que relê a linha, P-418; anúncio com escrow órfão, P-417): os dois aprovados, sem veto (`docs/reviews/m4-191-192-security-review.md`). **A2.3**, **A5** e **A6**: o banco recusa apagar mão com menos de 7 dias; nenhum item marcado. **A7.3**: o 4404 do crash recovery é `ledger − escrow`, e o item 4 foi refeito (o que não se ajusta, o alerta repetido e o valor negativo). Severidade da P-437 definida: Baixo (SEC-R192-01), fora do release | Security & Anti-Cheat |
| 2026-12-23 | D-160 | Revisão do Security, antes do merge, do #196 (o crash recovery espera o fim de mão ainda executando, P-437 = SEC-R192-01) e do #198 (testes da recompra, P-143 e P-447): os dois aprovados, sem veto (`docs/reviews/m4-196-198-security-review.md`). **A7.3**, regra 4: a P-437 deixa de ser causa em aberto do 4404 negativo; entram os dois casos que restam, aceitos como Info (SEC-R196-01), e como reconhecê-los pela chave `crash:`. Nenhum item do A6 marcado | Security & Anti-Cheat |
| 2026-12-23 | D-165 | Revisão do Security, antes do merge, do #200 (backup só cifrado, P-118), do #201 (cache de saldo e limite do lobby, P-119 em parte) e do #202 (tradução fora do hub, P-04 = SEC-T12-01): os três aprovados, sem veto (`docs/reviews/m4-200-201-202-security-review.md`). SEC-R200-01 (Baixo) corrigido no próprio #200. **A2.2** item 3 sem exceção; **A2.3**: o backup remoto só sai cifrado; **A4**: limite do lobby e regra do saldo em cache; **A6**: item novo, desmarcado, para o backup cifrado no ambiente real (P-98). Nenhum item marcado | Security & Anti-Cheat |
| 2026-12-24 | D-170 | Revisão do Security, antes do merge, do lote D-175: #208 (P-09, P-26), #210 (P-90, P-517), #211 (P-152, P-156) e #212 (P-119: SEC-M4L2-06 e SEC-M4L2-07), os quatro aprovados, sem veto (`docs/reviews/m4-lote-d175-security-review.md`). **A3** e B3.1 (SEC-P09-02): o segredo dos bots é aleatório e novo a cada processo, não vem da configuração. **A5** e **A7.3** (D-169): roteiro do ajuste manual e da fila de revisão; `manual_adjust` e `flag_review` são registros, não sinais. **A7** (D-167): nada fica adiado com assento em quarentena ou retido, trava de instância e `LongHeldSeats` (A7.4). SEC-R210-01 (Baixo) corrigido no próprio #210. Nenhum item do A6 marcado | Security & Anti-Cheat |
| 2026-12-24 | D-179 | Revisão do Security, antes do merge, do lote D-184: #220 (M4-T38), #221 (M4-T36), #222 (M4-T33), #223 (P-502, P-173), #225 (P-507, P-510), #226 (M4-T35), #227 (M4-T37) e #229 (P-509), sem veto (`docs/reviews/lote-d184-security-review.md`). **A1**, **A2** e **A4**: prova da loja, compra, nome na mesa e o que se exige do código da conta. **A5**: `purchase_transfer_suspect` e `refund_abuse`, ainda sem código. **A6**: itens novos da conta e da compra, desmarcados; o item do build ganha a P-560 e o bloco do experimento; nenhum item marcado. **A6** e **A7.4**: alerta pelo Telegram. **B2**: onde estão ACC, DEL e IAP | Security & Anti-Cheat |
| 2026-12-24 | D-192 | Cópia externa no Google Cloud Storage, `us-east1`: **A2.3** (quem apaga é o bucket, a VPS só cria e lê; até 180 dias do Google) e **A6** (o que conferir no bucket e na conta de serviço). Texto do Security na revisão do #231 (SEC-R231-01 a 04). Nenhum item marcado | Security & Anti-Cheat |
| 2026-12-24 | D-204 | Revisão do Security, antes do merge, do lote D-196: #236 (P-560), #240 (M4-T33, código) e #237 (P-530), sem veto (`docs/reviews/lote-d196-security-review.md`). **A4**: conta suspensa e acesso em uso (P-565, P-566 a, D-197); as regras da conta salva passam a ter código. **A5**: a suspensão corta o acesso em até 15 s, e reativar devolve a conta. **A6**: item da conta sem a P-565 e com o que falta; item dos anúncios sem o bloqueio da P-560, com a evidência da lista de blocos e a letra (h). **B2**: ACC e DEL com código. Nenhum item marcado. P-27 conferida. SEC-R236-01 e 02 e SEC-R240-01 a 05 corrigidos antes do merge; SEC-R237-01 virou evidência no A6 | Security & Anti-Cheat |
| 2026-12-25 | D-210 | Revisão do Security, antes do merge, do lote D-206 (`docs/reviews/lote-d206-security-review.md`). #244 (spec da M4-T39) sem veto em `a800e94`. **A5**: sinal `purchase_guard_bypass` e a marca de reembolso na mesma transação. **A6**: item da compra com IAP-34..48, alertas, conta de serviço, staging sem chaves, lista de comandos e P-624. **B2**: IAP-34..48. P-623 aceita com condições. #245 (P-581) sem veto. **A7.3**, regra 4: resta um só caso de mistura de duas mãos no crash recovery. #243 (M4-T34, parte de auth) sem veto. **A6**: item da conta com o app conferido e o que falta. Nenhum item marcado | Security & Anti-Cheat |
