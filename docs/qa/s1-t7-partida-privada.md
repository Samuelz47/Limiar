# S1-T7: experimento da partida privada com fichas (PRV-28, parte de duração e banca)

**Data:** 2027-01-01 · **Autor:** QA & Balanceamento · **Regra medida:** `03` §3.12.5, `TableConfig(10, 200, 200)` · O recurso continua desligado e vetado (`03` §3.12.11). Este relatório não pede mudança de estado.

**Agentes sintéticos, não pessoas.** As "pessoas" são os mesmos três perfis de bot, com os pesos de `bots.json`.

## Resumo

1. **A partida do contrato é curta.** Com 2 ou 3 pessoas e bots, a mediana vai de 5 a 8 mãos sem recompra (4 a 10 min) e de 8 a 17 com recompra sempre (6 a 22 min). Com 2 pessoas, ao menos 1 em cada 10 partidas acaba na primeira mão.
2. **Trocar o bot quebrado só alonga a partida se as pessoas recompram.** Em 2 + 2 com recompra sempre, a mediana é 8, 20, 35 e 66 mãos com 0, 1, 2 e 4 trocas; sem recompra, fica entre 5 e 8.
3. **A banca arrisca no máximo 400 por partida no contrato** (600, 800 e 1.200 com 1, 2 e 4 trocas). O limite é por partida; não há teto por dia (C5 dispensado, D-318).
4. **Cooperação sintética não aumentou a perda da banca** na maior parte dos cenários; em vários ela diminuiu. **Isso não prova que pessoas cooperando não ganhem da banca** (ver "O que não prova").
5. **Fichas conservadas** em todas as mãos e no fim de todas as partidas medidas.
6. **Não medido:** os quatro sinais `private_*` (acerto e alarme falso). O código deles ainda não existe.

## Como foi medido

- Mesmo motor (`TableEngine`) e mesma `BotPolicy` da produção, no modo `private` do simulador. As invariantes de `04` B3.2 são conferidas depois de cada comando. As projeções (INV-12) ficam fora da medição grande e entram num teste.
- Seeds 7001 a 7010, 100 partidas por seed e por cenário (1.000 por cenário). IC de 95% com a partida como observação. A mesma seed e o mesmo número de partida dão as mesmas cartas em qualquer regra, até as decisões divergirem.
- **Recompra:** só ao zerar, de 200: nenhuma, uma por pessoa ou sempre. Ninguém completa o stack.
- **Ninguém sai por vontade própria** e não há AFK, queda nem suspensão.
- **Tempo (hipótese):** bot decide em 2 a 4 s, como no servidor; contagem e pagamento do motor (3 s + 3 s, 3 s em W.O.). "Ágil": pessoas também em 2 a 4 s (cerca de 45 s por mão). "Calmo": 4 a 8 s (66 a 85 s). Sala de espera e confirmação ficam fora.
- **Troca N** (alternativa em estudo, não está no contrato): o bot quebrado dá lugar a outro de 200, no máximo N vezes por partida.
- **Contrato com pessoa e bot quebrando na mesma mão:** a partida acaba sem cobrar a recompra.

## Conservação

| Medição | Partidas | Mãos | Violações |
|---|---:|---:|---:|
| Duração | 34.000 | 1.502.660 | 0 |
| Cooperação | 48.000 | 1.993.221 | 0 |

Em cada partida: entradas e recompras = saídas, e o ganho líquido das pessoas = a perda da banca.

## Duração e banca por partida

"Perda da banca" = entradas de bots menos o que voltou. Negativo: a banca ganhou. Com recompra sempre em 3 + 1, use a mediana e o máximo: a partida só acaba quando o único bot quebra; em 2 a 13 de cada 1.000 isso não aconteceu em 5.000 mãos (teto do experimento), e esses poucos casos dominam a média.

### Duração: Sem recompra

| Cenário | Regra do bot | Mãos p10 / mediana / p90 | Min, ágil (p10 / med / p90) | Min, calmo | Perda da banca: média ± IC95 | mediana | máxima | banca perde em |
|---|---|---|---|---|---:|---:|---:|---:|
| 2 pessoas + 2 bots | contrato | 1 / **5** / 13 | 1,0 / **3,7** / 9,3 | 1,4 / **5,4** / 13,7 | -9 ± 14 | -5 | 400 | 48% |
| 2 pessoas + 2 bots | troca 1 | 1 / **7** / 18 | 1,4 / **5,2** / 13,6 | 1,9 / **7,6** / 20,2 | -11 ± 17 | -70 | 600 | 42% |
| 2 pessoas + 2 bots | troca 2 | 1 / **8** / 23 | 1,4 / **5,8** / 16,9 | 2,0 / **8,6** / 24,6 | -19 ± 18 | -90 | 800 | 39% |
| 2 pessoas + 2 bots | troca 4 | 1 / **8** / 26 | 1,4 / **5,9** / 19,5 | 2,0 / **8,8** / 28,6 | -16 ± 20 | -100 | 1.200 | 38% |
| 3 pessoas + 1 bot | contrato | 2 / **8** / 20 | 1,5 / **6,5** / 14,6 | 2,5 / **10,4** / 23,3 | -16 ± 17 | 90 | 400 | 58% |
| 3 pessoas + 1 bot | troca 1 | 4 / **12** / 27 | 3,0 / **9,5** / 20,1 | 4,8 / **14,9** / 31,9 | -28 ± 21 | -40 | 600 | 46% |
| 3 pessoas + 1 bot | troca 2 | 4 / **14** / 32 | 3,4 / **10,8** / 23,2 | 5,0 / **16,7** / 36,9 | -23 ± 23 | -68 | 800 | 44% |
| 3 pessoas + 1 bot | troca 4 | 4 / **15** / 37 | 3,4 / **11,5** / 27,7 | 5,0 / **18,0** / 42,8 | -26 ± 25 | -88 | 1.200 | 41% |
| 4 pessoas, sem bots | não há bot | 1 / **5** / 13 | 1,1 / **3,8** / 9,4 | 1,9 / **7,1** / 17,7 | 0 ± 0 | 0 | 0 | 0% |
| 4 pessoas, caixa de bots marcada | contrato | 6 / **15** / 30 | 4,6 / **11,2** / 21,6 | 7,8 / **18,7** / 36,2 | -25 ± 18 | 50 | 400 | 55% |
| 4 pessoas, caixa de bots marcada | troca 1 | 8 / **19** / 37 | 6,2 / **14,3** / 27,1 | 10,3 / **24,0** / 45,0 | -25 ± 23 | 0 | 600 | 48% |
| 4 pessoas, caixa de bots marcada | troca 2 | 8 / **21** / 43 | 6,8 / **16,4** / 31,7 | 10,9 / **26,8** / 51,2 | -32 ± 25 | -50 | 800 | 43% |
| 4 pessoas, caixa de bots marcada | troca 4 | 8 / **23** / 50 | 6,8 / **17,4** / 36,6 | 11,2 / **28,3** / 57,8 | -22 ± 29 | -60 | 1.200 | 42% |

### Duração: 1 recompra

| Cenário | Regra do bot | Mãos p10 / mediana / p90 | Min, ágil (p10 / med / p90) | Min, calmo | Perda da banca: média ± IC95 | mediana | máxima | banca perde em |
|---|---|---|---|---|---:|---:|---:|---:|
| 2 pessoas + 2 bots | contrato | 1 / **8** / 20 | 1,2 / **5,6** / 14,8 | 1,7 / **8,3** / 21,8 | -6 ± 18 | 40 | 400 | 54% |
| 2 pessoas + 2 bots | troca 1 | 6 / **15** / 30 | 4,3 / **11,2** / 21,7 | 6,5 / **16,5** / 32,1 | -7 ± 24 | 20 | 600 | 51% |
| 2 pessoas + 2 bots | troca 2 | 8 / **19** / 38 | 6,1 / **14,3** / 27,7 | 9,0 / **20,9** / 40,9 | -15 ± 28 | -60 | 800 | 46% |
| 2 pessoas + 2 bots | troca 4 | 9 / **24** / 51 | 7,1 / **17,6** / 37,0 | 10,4 / **25,9** / 54,0 | 3 ± 34 | -120 | 1.200 | 42% |
| 3 pessoas + 1 bot | contrato | 3 / **14** / 35 | 2,2 / **10,7** / 26,0 | 3,6 / **17,9** / 42,0 | -4 ± 23 | 200 | 400 | 71% |
| 3 pessoas + 1 bot | troca 1 | 10 / **25** / 51 | 7,7 / **19,1** / 37,1 | 12,8 / **30,8** / 58,9 | -10 ± 31 | 210 | 600 | 59% |
| 3 pessoas + 1 bot | troca 2 | 14 / **32** / 60 | 11,7 / **24,3** / 44,1 | 18,9 / **38,9** / 70,4 | -4 ± 36 | 100 | 800 | 54% |
| 3 pessoas + 1 bot | troca 4 | 18 / **40** / 74 | 14,0 / **29,9** / 55,2 | 22,5 / **47,3** / 87,7 | -11 ± 42 | -25 | 1.200 | 48% |
| 4 pessoas, sem bots | não há bot | 7 / **16** / 34 | 5,5 / **12,6** / 24,5 | 10,2 / **23,8** / 46,3 | 0 ± 0 | 0 | 0 | 0% |
| 4 pessoas, caixa de bots marcada | contrato | 15 / **30** / 57 | 11,5 / **22,6** / 42,3 | 20,6 / **40,6** / 73,5 | -1 ± 24 | 200 | 400 | 70% |
| 4 pessoas, caixa de bots marcada | troca 1 | 21 / **39** / 70 | 16,7 / **30,0** / 52,6 | 28,7 / **51,5** / 89,1 | -26 ± 34 | 166 | 600 | 60% |
| 4 pessoas, caixa de bots marcada | troca 2 | 25 / **47** / 80 | 20,2 / **35,4** / 58,1 | 33,7 / **59,5** / 98,3 | -40 ± 40 | 100 | 800 | 54% |
| 4 pessoas, caixa de bots marcada | troca 4 | 28 / **55** / 93 | 22,1 / **41,1** / 69,1 | 37,5 / **68,7** / 113,5 | -64 ± 48 | -60 | 1.200 | 47% |

### Duração: Recompra sempre

| Cenário | Regra do bot | Mãos p10 / mediana / p90 | Min, ágil (p10 / med / p90) | Min, calmo | Perda da banca: média ± IC95 | mediana | máxima | banca perde em |
|---|---|---|---|---|---:|---:|---:|---:|
| 2 pessoas + 2 bots | contrato | 1 / **8** / 27 | 1,2 / **5,9** / 19,2 | 1,7 / **8,7** / 28,6 | -12 ± 22 | 70 | 400 | 56% |
| 2 pessoas + 2 bots | troca 1 | 7 / **20** / 58 | 5,2 / **14,9** / 41,9 | 7,5 / **22,0** / 62,1 | -14 ± 36 | 150 | 600 | 60% |
| 2 pessoas + 2 bots | troca 2 | 13 / **35** / 83 | 10,1 / **25,6** / 63,5 | 15,1 / **38,1** / 94,1 | -41 ± 53 | 200 | 800 | 61% |
| 2 pessoas + 2 bots | troca 4 | 29 / **66** / 143 | 21,6 / **48,5** / 107,3 | 32,3 / **71,6** / 159,8 | 4 ± 79 | 480 | 1.200 | 64% |
| 3 pessoas + 1 bot | contrato | 3 / **17** / 106 | 2,2 / **13,0** / 79,6 | 3,6 / **21,8** / 134,9 | 43 ± 250 | 200 | 200 | 100% |
| 3 pessoas + 1 bot | troca 1 | 12 / **45** / 220 | 8,5 / **32,9** / 166,5 | 14,2 / **55,1** / 281,9 | -70 ± 434 | 400 | 400 | 100% |
| 3 pessoas + 1 bot | troca 2 | 24 / **75** / 390 | 18,3 / **56,0** / 292,8 | 30,9 / **93,7** / 495,5 | -57 ± 508 | 600 | 600 | 99% |
| 3 pessoas + 1 bot | troca 4 | 56 / **140** / 561 | 42,7 / **104,3** / 429,3 | 72,4 / **175,7** / 722,3 | -112 ± 670 | 1.000 | 1.000 | 99% |

## Cooperação contra a banca

Duas formas de grupo sintético. Nas duas, as pessoas veem as cartas umas das outras e passam a vez quando só sobrou o grupo. Em **A** o companheiro ainda conta como adversário na leitura da mão; em **B** não conta. O resto é a política normal dos bots: **nenhuma das duas procura a melhor jogada com essa informação.**

Nesta medição a partida é interrompida em 200 mãos (hipótese de que alguém sai), para a cauda das partidas sem fim não dominar o resultado. Por isso os números de 3 + 1 com recompra sempre diferem dos da tabela de duração.

### Resultado da banca por 100 mãos (positivo: a banca perdeu)

| Mesa | Recompra | Regra | Separadas | Trocam cartas (A) | Trocam cartas e se ignoram (B) |
|---|---|---|---:|---:|---:|
| 2 + 2 | nenhuma | contrato | −139 ± 232 | −68 ± 189 | −133 ± 235 |
| 2 + 2 | nenhuma | troca 1 | −129 ± 193 | −92 ± 158 | −142 ± 193 |
| 2 + 2 | nenhuma | troca 2 | −185 ± 180 | −122 ± 145 | −62 ± 185 |
| 2 + 2 | nenhuma | troca 4 | −143 ± 179 | −141 ± 136 | −84 ± 178 |
| 2 + 2 | sempre | contrato | −97 ± 181 | −126 ± 158 | −127 ± 181 |
| 2 + 2 | sempre | troca 1 | −42 ± 128 | −181 ± 111 | −143 ± 126 |
| 2 + 2 | sempre | troca 2 | −84 ± 116 | −149 ± 96 | −187 ± 108 |
| 2 + 2 | sempre | troca 4 | −4 ± 100 | −111 ± 82 | −147 ± 95 |
| 3 + 1 | nenhuma | contrato | −157 ± 169 | −71 ± 117 | −268 ± 170 |
| 3 + 1 | nenhuma | troca 1 | −193 ± 147 | −7 ± 101 | −224 ± 149 |
| 3 + 1 | nenhuma | troca 2 | −141 ± 141 | +27 ± 96 | −264 ± 142 |
| 3 + 1 | nenhuma | troca 4 | −138 ± 137 | +15 ± 91 | −238 ± 139 |
| 3 + 1 | sempre | contrato | −33 ± 161 | −155 ± 84 | −223 ± 148 |
| 3 + 1 | sempre | troca 1 | −9 ± 119 | −152 ± 67 | −229 ± 110 |
| 3 + 1 | sempre | troca 2 | −4 ± 103 | −138 ± 58 | −217 ± 95 |
| 3 + 1 | sempre | troca 4 | −6 ± 88 | −131 ± 52 | −207 ± 84 |

### Resultado da banca por hora de mesa: ágil (calmo)

Hora de partidas seguidas, sem contar sala de espera e confirmação.

| Mesa | Recompra | Regra | Separadas | A | B |
|---|---|---|---:|---:|---:|
| 2 + 2 | nenhuma | contrato | −112 ± 186 (−76) | −56 ± 157 (−38) | −104 ± 185 (−71) |
| 2 + 2 | nenhuma | troca 1 | −103 ± 154 (−70) | −76 ± 131 (−52) | −111 ± 151 (−75) |
| 2 + 2 | nenhuma | troca 2 | −147 ± 143 (−100) | −100 ± 120 (−69) | −49 ± 145 (−33) |
| 2 + 2 | nenhuma | troca 4 | −114 ± 143 (−78) | −116 ± 112 (−80) | −66 ± 140 (−45) |
| 2 + 2 | sempre | contrato | −79 ± 147 (−53) | −105 ± 132 (−72) | −101 ± 144 (−68) |
| 2 + 2 | sempre | troca 1 | −34 ± 103 (−23) | −150 ± 92 (−102) | −113 ± 99 (−76) |
| 2 + 2 | sempre | troca 2 | −67 ± 93 (−46) | −123 ± 79 (−84) | −147 ± 85 (−99) |
| 2 + 2 | sempre | troca 4 | −3 ± 80 (−2) | −91 ± 68 (−62) | −116 ± 75 (−78) |
| 3 + 1 | nenhuma | contrato | −125 ± 134 (−79) | −62 ± 101 (−38) | −209 ± 133 (−130) |
| 3 + 1 | nenhuma | troca 1 | −154 ± 117 (−98) | −6 ± 87 (−4) | −174 ± 116 (−109) |
| 3 + 1 | nenhuma | troca 2 | −112 ± 112 (−72) | +23 ± 82 (+15) | −205 ± 111 (−130) |
| 3 + 1 | nenhuma | troca 4 | −110 ± 109 (−71) | +13 ± 78 (+8) | −185 ± 108 (−118) |
| 3 + 1 | sempre | contrato | −27 ± 129 (−16) | −136 ± 73 (−82) | −173 ± 114 (−102) |
| 3 + 1 | sempre | troca 1 | −7 ± 95 (−4) | −133 ± 58 (−80) | −177 ± 85 (−104) |
| 3 + 1 | sempre | troca 2 | −3 ± 83 (−2) | −121 ± 51 (−72) | −168 ± 73 (−99) |
| 3 + 1 | sempre | troca 4 | −5 ± 71 (−3) | −115 ± 46 (−69) | −160 ± 65 (−94) |

### Efeito só da cooperação: perda a mais por partida, mesmas seeds

| Mesa | Recompra | Regra | A − separadas | B − separadas |
|---|---|---|---:|---:|
| 2 + 2 | nenhuma | contrato | +4 ± 13 | 0 ± 13 |
| 2 + 2 | nenhuma | troca 1 | +1 ± 17 | −1 ± 17 |
| 2 + 2 | nenhuma | troca 2 | +3 ± 20 | +12 ± 19 |
| 2 + 2 | nenhuma | troca 4 | −6 ± 22 | +7 ± 21 |
| 2 + 2 | sempre | contrato | −5 ± 23 | −4 ± 24 |
| 2 + 2 | sempre | troca 1 | −44 ± 42 | −29 ± 41 |
| 2 + 2 | sempre | troca 2 | −35 ± 57 | −50 ± 63 |
| 2 + 2 | sempre | troca 4 | −90 ± 91 | −113 ± 95 |
| 3 + 1 | nenhuma | contrato | +5 ± 20 | −12 ± 20 |
| 3 + 1 | nenhuma | troca 1 | +26 ± 26 | −5 ± 25 |
| 3 + 1 | nenhuma | troca 2 | +31 ± 30 | −22 ± 27 |
| 3 + 1 | nenhuma | troca 4 | +31 ± 34 | −19 ± 31 |
| 3 + 1 | sempre | contrato | −76 ± 75 | −86 ± 87 |
| 3 + 1 | sempre | troca 1 | −138 ± 97 | −176 ± 114 |
| 3 + 1 | sempre | troca 2 | −167 ± 116 | −229 ± 136 |
| 3 + 1 | sempre | troca 4 | −208 ± 136 | −293 ± 159 |

Das 32 diferenças, duas ficam acima de zero por muito pouco (3 + 1 sem recompra, forma A, trocas 1 e 2: +26 ± 26 e +31 ± 30). Com 32 comparações isso pode ser acaso. As diferenças negativas grandes (3 + 1 com recompra sempre) mostram que este robô joga **pior** quando recebe a informação extra, não que cooperar seja ruim.

## O que não prova

- **Pessoas reais** jogam, saem, recompram e demoram de outro jeito. Saídas voluntárias encurtam a partida.
- **Quem joga melhor que os bots** não foi medido aqui. A medição anterior (`docs/reviews/s1-mesa-privada-analise.md`), com outro robô e outras regras de recompra, mostrou a banca perdendo para um só assento melhor, sem conluio. Este experimento não a desmente.
- **Média perto de zero** é o esperado quando os dois lados são o mesmo robô. Não é margem de segurança.
- **Cooperação:** o resultado vale só para estes dois robôs simples. É um piso fraco do que um grupo faria.
- **Minutos** dependem da hipótese de tempo; o número mais firme é o de mãos.
- **Sinais de abuso:** nada foi medido. O alvo de PRV-28 (acerto ≥ 95% e alarme falso < 1%) segue em aberto até o código existir e os limites chegarem pelo ambiente.

## Reproduzir

```
dotnet run --project backend/tests/Limiar.Simulator -c Release -- private duration --out duracao.json
dotnet run --project backend/tests/Limiar.Simulator -c Release -- private cooperation --max-hands 200 --out cooperacao.json
```

O modo sem `private` do simulador não mudou.
