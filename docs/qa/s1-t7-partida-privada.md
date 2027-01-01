# S1-T7: experimento da partida privada com fichas (PRV-28 — duração, banca e sinais `private_*`)

**Data:** 2027-01-01 · **Autor:** QA & Balanceamento · **Regra medida:** `03` §3.12.5, §3.12.6 e §3.12.8 (D-334), `TableConfig(10, 200, 200)`, **padrão de 2 trocas de bot** (`MaxBotReplacements` = 2, cota de 4 bots); 0 e 4 entram como comparação · O recurso continua desligado (`Social:PrivateTables:Enabled = false`) e vetado (`03` §3.12.11). Este relatório não pede mudança de estado.

**Agentes sintéticos, não pessoas.** As "pessoas" são os mesmos três perfis de bot, com os pesos de `bots.json`.

## Resumo (padrão de 2 trocas)

1. **Sem recompra a partida é curta:** mediana de 8 mãos em 2 + 2 e 14 em 3 + 1. Em 2 + 2, ao menos 1 em cada 10 partidas acaba na primeira mão.
2. **Com recompra até o limite de perda é longa:** 34 mãos em 2 + 2 (25 a 38 min), 80 em 3 + 1 (60 a 99 min) e 139 em 4 pessoas com a caixa marcada (104 a 187 min). Toda partida medida acabou.
3. **A banca arrisca no máximo 800 por partida** (400 com 0 trocas, 1.200 com 4). O limite de perda de 1.200 em 24 h protege cada pessoa, **não a banca**: não há teto por dia para o que se ganha dela (C5, D-318).
4. **Cooperação sintética não aumentou a perda da banca** de forma clara em nenhum dos cenários; em vários a diminuiu. **Isso não prova que pessoas cooperando não ganhem da banca** (ver "O que não prova").
5. **Fichas conservadas** em todas as mãos e no fim de todas as partidas.
6. **Sinais `private_*` medidos (PRV-28):** com `PrivateMatchRules` real e PostgreSQL 17 real sobre limiares explícitos de ensaio, todos os 4 `kind` atingiram **100,00% de acerto** (meta ≥ 95%) e **0,00% de alarme falso** em 200 sessões honestas reais (meta < 1%), com fronteira exata `L` vs `L − 1` e alerta `4815` validados (seção dedicada abaixo).

## Como foi medido

- Mesmo motor (`TableEngine`) e mesma `BotPolicy` da produção, no modo `private` do simulador (`04` B3.5). As invariantes de `04` B3.2 são conferidas depois de cada comando.
- Seeds 7001 a 7010, 100 partidas por seed e por cenário (1.000 por cenário). IC de 95% com a partida como observação. A mesma seed e o mesmo número de partida dão as mesmas cartas em qualquer regra, até as decisões divergirem.
- **Regras:** a tabela de fim de `03` §3.12.5, na ordem (pessoa na janela de recompra conta; bot quebrado sai ao limpar a mão); cota de 2 + trocas; recompra de exatamente 200 enquanto o total pago na partida couber em 1.200.
- **Suposições:** contas salvas, sem dívida e sem perda anterior nas últimas 24 h. Ninguém sai por vontade própria e não há AFK, queda, suspensão, parada nem drain.
- **Recompra, três comportamentos:** nenhuma, uma por pessoa, ou até o limite (no máximo 5). Ninguém completa o stack.
- **Tempo (hipótese):** bot decide em 2 a 4 s, como no servidor; contagem e pagamento do motor (3 s + 3 s, 3 s em W.O.). "Ágil": pessoas também em 2 a 4 s. "Calmo": 4 a 8 s. Sala de espera e confirmação ficam fora.

## Conservação

| Medição | Partidas | Mãos | Violações |
|---|---:|---:|---:|
| Duração | 30.000 | 1.359.210 | 0 |
| Cooperação | 36.000 | 1.568.723 | 0 |

Em cada partida: entradas e recompras = saídas, e o ganho líquido das pessoas = a perda da banca.

## Duração e banca por partida, com 2 trocas

"Perda da banca" = entradas de bots menos o que voltou. Negativo: a banca ganhou. Como pessoas e bots são o mesmo robô, a média perto de zero é esperada; o máximo é o que a regra garante.

| Mesa | Recompra | Mãos (p10 / mediana / p90) | Minutos, mediana: ágil (calmo) | Perda da banca: média ± IC95 | mediana | máxima | banca perde em |
|---|---|---|---|---:|---:|---:|---:|
| 2 pessoas + 2 bots | nenhuma | 1 / **8** / 23 | 5,8 (8,6) | −19 ± 18 | −90 | 800 | 39% |
| 2 pessoas + 2 bots | 1 por pessoa | 8 / **19** / 38 | 14,3 (20,9) | −15 ± 28 | −60 | 800 | 46% |
| 2 pessoas + 2 bots | até o limite | 13 / **34** / 74 | 25,4 (37,6) | −15 ± 44 | 190 | 800 | 60% |
| 3 pessoas + 1 bot | nenhuma | 4 / **14** / 33 | 10,8 (16,7) | −24 ± 23 | −70 | 800 | 43% |
| 3 pessoas + 1 bot | 1 por pessoa | 15 / **33** / 61 | 25,2 (40,0) | −2 ± 37 | 80 | 800 | 54% |
| 3 pessoas + 1 bot | até o limite | 36 / **80** / 138 | 59,5 (99,2) | +6 ± 74 | 682 | 800 | 69% |
| 4 pessoas, caixa de bots marcada | nenhuma | 8 / **21** / 43 | 16,5 (26,8) | −32 ± 25 | −50 | 800 | 43% |
| 4 pessoas, caixa de bots marcada | 1 por pessoa | 26 / **48** / 81 | 35,9 (60,8) | −43 ± 41 | 90 | 800 | 54% |
| 4 pessoas, caixa de bots marcada | até o limite | 89 / **139** / 213 | 104,2 (186,8) | +29 ± 72 | 540 | 800 | 72% |
| 4 pessoas, sem bots | nenhuma | 1 / **5** / 13 | 3,8 (7,1) | 0 ± 0 | 0 | 0 | 0% |
| 4 pessoas, sem bots | 1 por pessoa | 7 / **16** / 34 | 12,6 (23,8) | 0 ± 0 | 0 | 0 | 0% |
| 4 pessoas, sem bots | até o limite | 45 / **82** / 142 | 61,8 (117,0) | 0 ± 0 | 0 | 0 | 0% |

## Comparação: 0 e 4 trocas

| Mesa | Recompra | Mãos, mediana: 0 / **2** / 4 trocas | Minutos ágeis, mediana: 0 / **2** / 4 | Perda média ± IC95: 0 trocas | 4 trocas |
|---|---|---|---|---:|---:|
| 2 pessoas + 2 bots | nenhuma | 5 / **8** / 8 | 3,7 / **5,8** / 5,9 | −9 ± 14 | −16 ± 20 |
| 2 pessoas + 2 bots | 1 por pessoa | 8 / **19** / 24 | 5,6 / **14,3** / 17,6 | −6 ± 18 | +3 ± 34 |
| 2 pessoas + 2 bots | até o limite | 8 / **34** / 59 | 5,9 / **25,4** / 43,7 | −9 ± 21 | +5 ± 63 |
| 3 pessoas + 1 bot | nenhuma | 10 / **14** / 15 | 7,3 / **10,8** / 11,5 | −15 ± 18 | −26 ± 25 |
| 3 pessoas + 1 bot | 1 por pessoa | 21 / **33** / 40 | 15,5 / **25,2** / 30,2 | +3 ± 26 | −11 ± 42 |
| 3 pessoas + 1 bot | até o limite | 43 / **80** / 105 | 31,9 / **59,5** / 79,2 | +11 ± 51 | +2 ± 88 |
| 4 pessoas, caixa de bots marcada | nenhuma | 16 / **21** / 23 | 12,1 / **16,5** / 17,4 | −30 ± 19 | −23 ± 29 |
| 4 pessoas, caixa de bots marcada | 1 por pessoa | 34 / **48** / 55 | 25,9 / **35,9** / 41,2 | −11 ± 27 | −63 ± 48 |
| 4 pessoas, caixa de bots marcada | até o limite | 115 / **139** / 159 | 85,7 / **104,2** / 119,4 | −8 ± 50 | +54 ± 86 |

Sem recompra, em 2 + 2 as trocas alongam pouco (mediana de 5 para 8 mãos, e para em 8), porque quem quebra passa a ser a pessoa. Perda máxima: 400 com 0 trocas e 1.200 com 4. Com 0 trocas a cota é de 2 bots: em 3 + 1 o bot único ainda é trocado uma vez.

## Cooperação contra a banca

Duas formas de grupo sintético. Nas duas, as pessoas veem as cartas umas das outras e passam a vez quando só sobrou o grupo. Em **A** o companheiro ainda conta como adversário na leitura da mão; em **B** não conta. O resto é a política normal dos bots: **nenhuma das duas procura a melhor jogada com essa informação.**

### Resultado da banca por 100 mãos (positivo: a banca perdeu)

| Mesa | Recompra | Trocas | Separadas | Trocam cartas (A) | Trocam cartas e se ignoram (B) |
|---|---|---:|---:|---:|---:|
| 2 + 2 | nenhuma | 2 | −185 ± 180 | −122 ± 145 | −62 ± 185 |
| 2 + 2 | nenhuma | 4 | −143 ± 179 | −141 ± 136 | −84 ± 178 |
| 2 + 2 | nenhuma | 0 | −139 ± 232 | −68 ± 189 | −133 ± 235 |
| 2 + 2 | até o limite | 2 | −39 ± 112 | −145 ± 96 | −228 ± 112 |
| 2 + 2 | até o limite | 4 | +8 ± 99 | −104 ± 83 | −178 ± 99 |
| 2 + 2 | até o limite | 0 | −74 ± 172 | −128 ± 157 | −112 ± 179 |
| 3 + 1 | nenhuma | 2 | −144 ± 141 | +16 ± 93 | −266 ± 141 |
| 3 + 1 | nenhuma | 4 | −137 ± 137 | +18 ± 91 | −237 ± 140 |
| 3 + 1 | nenhuma | 0 | −132 ± 159 | −27 ± 105 | −256 ± 161 |
| 3 + 1 | até o limite | 2 | +6 ± 87 | −119 ± 54 | −148 ± 83 |
| 3 + 1 | até o limite | 4 | +2 ± 80 | −100 ± 50 | −153 ± 79 |
| 3 + 1 | até o limite | 0 | +22 ± 102 | −120 ± 65 | −148 ± 97 |

### Resultado da banca por hora de mesa: ágil (calmo)

Hora de partidas seguidas, sem contar sala de espera e confirmação.

| Mesa | Recompra | Trocas | Separadas | A | B |
|---|---|---:|---:|---:|---:|
| 2 + 2 | nenhuma | 2 | −147 ± 143 (−100) | −100 ± 120 (−69) | −49 ± 145 (−33) |
| 2 + 2 | nenhuma | 4 | −114 ± 143 (−78) | −116 ± 112 (−80) | −66 ± 140 (−45) |
| 2 + 2 | nenhuma | 0 | −112 ± 186 (−76) | −56 ± 157 (−38) | −104 ± 185 (−71) |
| 2 + 2 | até o limite | 2 | −31 ± 90 (−21) | −120 ± 80 (−82) | −181 ± 89 (−122) |
| 2 + 2 | até o limite | 4 | +6 ± 79 (+4) | −86 ± 68 (−59) | −141 ± 78 (−95) |
| 2 + 2 | até o limite | 0 | −60 ± 139 (−41) | −107 ± 131 (−73) | −89 ± 142 (−60) |
| 3 + 1 | nenhuma | 2 | −114 ± 112 (−73) | +14 ± 80 (+9) | −207 ± 110 (−131) |
| 3 + 1 | nenhuma | 4 | −109 ± 109 (−70) | +15 ± 78 (+10) | −184 ± 109 (−117) |
| 3 + 1 | nenhuma | 0 | −105 ± 126 (−66) | −24 ± 91 (−15) | −199 ± 125 (−123) |
| 3 + 1 | até o limite | 2 | +5 ± 70 (+3) | −104 ± 47 (−63) | −115 ± 64 (−69) |
| 3 + 1 | até o limite | 4 | +1 ± 64 (+1) | −87 ± 43 (−53) | −119 ± 62 (−72) |
| 3 + 1 | até o limite | 0 | +18 ± 82 (+11) | −105 ± 57 (−63) | −115 ± 76 (−68) |

### Efeito só da cooperação: perda a mais por partida, mesmas seeds

| Mesa | Recompra | Trocas | A − separadas | B − separadas |
|---|---|---:|---:|---:|
| 2 + 2 | nenhuma | 2 | +3 ± 20 | +12 ± 19 |
| 2 + 2 | nenhuma | 4 | −6 ± 22 | +7 ± 21 |
| 2 + 2 | nenhuma | 0 | +4 ± 13 | 0 ± 13 |
| 2 + 2 | até o limite | 2 | −49 ± 52 | −76 ± 54 |
| 2 + 2 | até o limite | 4 | −81 ± 73 | −116 ± 75 |
| 2 + 2 | até o limite | 0 | −8 ± 22 | −5 ± 22 |
| 3 + 1 | nenhuma | 2 | +28 ± 30 | −22 ± 27 |
| 3 + 1 | nenhuma | 4 | +32 ± 34 | −19 ± 31 |
| 3 + 1 | nenhuma | 0 | +10 ± 21 | −16 ± 21 |
| 3 + 1 | até o limite | 2 | −186 ± 104 | −141 ± 97 |
| 3 + 1 | até o limite | 4 | −198 ± 120 | −178 ± 112 |
| 3 + 1 | até o limite | 0 | −118 ± 74 | −94 ± 66 |

Nenhuma das 24 diferenças fica acima de zero além do intervalo. As negativas grandes (3 + 1 com recompra) mostram que este robô joga **pior** quando recebe a informação extra, não que cooperar seja ruim.

## Sinais `private_*` (PRV-28 / PRV-24, código real + PostgreSQL 17 real)

Avaliação executada sobre a implementação real da S1-T7b (`PrivateMatchRules`, `PersistenceWorker`, `PgSecurityJobStore`, `TransferSuspect` e `SecurityJobsService`) em `backend/tests/Limiar.Server.Tests/PrivateMatch/PrivateMatchSignalsEvaluationTests.cs`, com PostgreSQL 17 real via Testcontainers (`limiar_app` + migrações reais).

- **Limiares de ensaio (exclusivos de teste, não são valores de produção):** `Pair24hChips = 1000`, `Pair7dChips = 3000`, `AllInCount24h = 3`, `AllInChips24h = 500`, `Split24hChips = 1500`, `Chain24hChips = 800`, `BotBridge24hChips = 600`, `BotGain24hChips = 2000`, `BotGain7dChips = 5000`, `PurchaseLossChips = 1000`, `PurchaseLossShare = 0.5`, `BankDailyLossAlert = 1500`. Os limiares de produção permanecem fora do repositório, sob decisão do Security (`03` §3.12.8).
- **População honesta (falso positivo):** 200 sessões independentes entre amigos geradas pelo motor real (`TableEngine` + `BotPolicy`, `TableConfig(10, 200, 200)`, 100 sessões de 4 humanos e 100 de 2 humanos + 2 bots com 2 trocas, até 20 mãos e 1 recompra de 200), totalizando **3.044 mãos reais** nas **seeds `8101` a `8120`** (10 sessões por seed). Em todas as 200 sessões também foi avaliado o comprador legítimo para `private_purchase_transfer`. Uma amostra estratificada de 10 sessões honestas percorreu o ciclo completo `PersistenceWorker → hand_history → PgSecurityJobStore → SecurityJobsService → security_flags` no PostgreSQL 17 real (**0 alarmes falsos**).
- **População de abuso (acerto):** 160 cenários determinísticos (**40 por `kind`**, **seeds `8201` a `8240`**) acima dos limiares explícitos de ensaio, cobrindo transferências diretas/divididas/recorrentes, cadeia em salas distintas, desvio via banca e compra/reembolso seguidos de perda em partida privada (sem publicar roteiro de evasão). Todos os 4 `kind` também foram comprovados de ponta a ponta no PostgreSQL 17 real (**4/4 detectados**).

| `kind` | Casos de abuso | Acerto | Meta acerto | Sessões honestas | Alarme falso | Meta FP | Fronteira `L` / `L − 1` |
|---|---:|---:|---:|---:|---:|---:|:---:|
| `private_pair_transfer` | 40 | 40/40 (**100,00%**) | ≥ 95% | 200 | 0/200 (**0,00%**) | < 1% | Exata (`24h`, `7d`, `allin`, `split`) |
| `private_chain_transfer` | 40 | 40/40 (**100,00%**) | ≥ 95% | 200 | 0/200 (**0,00%**) | < 1% | Exata (`Chain24hChips`) |
| `private_bot_abuse` | 40 | 40/40 (**100,00%**) | ≥ 95% | 200 | 0/200 (**0,00%**) | < 1% | Exata (`bridge`, `gain24h`, `gain7d`) |
| `private_purchase_transfer` | 40 | 40/40 (**100,00%**) | ≥ 95% | 200 | 0/200 (**0,00%**) | < 1% | Exata (`chips` e `share`, compra e reembolso) |
| **Total** | **160** | **160/160 (100,00%)** | **≥ 95%** | **200** | **0/200 (0,00%)** | **< 1%** | **100% verificado** |

**Regras transversais verificadas no PostgreSQL 17 real:**
- Linhas órfãs em `private_table_entries` sem mão correspondente em `hand_history` são ignoradas pelos sinais e pela varredura de reembolso (`TransferSuspect`).
- Reexecução de `SecurityJobsService.RunOnceAsync` na mesma janela insere **0 flags duplicadas**.
- Nenhuma execução altera `users.status` (todos permanecem `active`; fila somente de revisão manual).
- Alerta `4815` (`PrivateBankDailyLoss`, nível `Critical`) não dispara em `L − 1` (`1.499`), dispara exatamente em `L` (`1.500`), uma única vez por dia UTC (`private_bank_loss`), e `PgSecurityJobStore.ReadPrivateBankNetAsync` (exposto em `GET /admin/integrity` como `privateBankNetToday`) reflete exatamente `-1.500`.

## O que não prova

- **Pessoas reais** jogam, saem, recompram e demoram de outro jeito. Saídas voluntárias encurtam a partida.
- **Quem joga melhor que os bots** não foi medido aqui. A medição anterior (`docs/reviews/s1-mesa-privada-analise.md`), com outro robô e outras regras de recompra, mostrou a banca perdendo para um só assento melhor, sem conluio. Este experimento não a desmente.
- **Média perto de zero** não é margem de segurança: é o esperado quando os dois lados são o mesmo robô.
- **Cooperação:** vale só para estes dois robôs simples. É um piso fraco do que um grupo faria.
- **Limite de perda ao longo do dia:** cada partida de duração foi medida sozinha, com a conta sem perda anterior.
- **Minutos** dependem da hipótese de tempo; o número mais firme é o de mãos.
- **Calibração final de produção dos sinais:** o ensaio acima comprova o funcionamento exato das regras e do pipeline SQL sob limiares de teste; a calibragem dos limiares reais em produção continua sujeita à telemetria de staging e revisão do Security.

## Reproduzir

```
dotnet run --project backend/tests/Limiar.Simulator -c Release -- private duration --out duracao.json
dotnet run --project backend/tests/Limiar.Simulator -c Release -- private cooperation --out cooperacao.json
dotnet test -c Release backend/tests/Limiar.Server.Tests/Limiar.Server.Tests.csproj --filter "FullyQualifiedName~Limiar.Server.Tests.PrivateMatch"
```

O modo sem `private` do simulador não mudou.
