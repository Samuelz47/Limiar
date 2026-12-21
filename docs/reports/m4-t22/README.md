# M4-T22 — Bots menos agressivos (P-56)

2026-12-21. Game Designer & Economista. Relatórios do simulador em `antes/` (`bots.json` da `main`, `cde0780`) e `depois/` (este PR), 5 seeds × 10.000 mãos por sala.

## Como reproduzir

```bash
cd backend
dotnet build -c Release
for tier in rookie mid high; do for seed in 1 2 3 4 5; do
  dotnet run --project tests/Limiar.Simulator -c Release --no-build -- \
    --hands 10000 --seed $seed --tables 8 --players 4-6 --tier $tier \
    --churn 0.02 --afk-rate 0.01 --out ../docs/reports/m4-t22/depois/$tier-$seed.json
done; done
```

Para o "antes", passar `--bots <bots.json da main>`.

## Métrica nova

O relatório não trazia taxa de all-in. Entraram `byProfile.<perfil>.allInRate` (participações em que o assento ficou all-in) e `hand.allInHandRate` (mãos com pelo menos um all-in). Contam ante, call, bet, raise e all-in; saem dos eventos, porque a devolução da aposta não coberta desliga o `AllIn` do estado final.

## Alvo (Novato, média das 5 seeds)

- **Mãos com all-in ≤ 25%** (1 em cada 4; antes eram mais de 4 em 5).
- **All-in por perfil ≤ 10%** das participações.

O all-in continua existindo (é parte do jogo: stack curto, pote grande, call de quem está forte), mas deixa de ser o padrão da mesa.

## Causa

Instrumentação temporária do `BotPolicy` (não commitada), sala Novato, seed 1, 3.000 mãos, só decisões de aposta que acabaram em all-in:

| Origem | Parte dos all-ins |
|---|---|
| Atalho `H ≥ allInMinH` (stack inteiro, qualquer que seja o pote) | 63% |
| Call que consome o stack (resposta a esses shoves) | 28% |
| Regra dos 50% do stack (bet/raise) | 9% |

`H ≥ 0,90` acontecia em 16% das decisões, e o stack mediano era de 115 antes contra um pote de 17. Subir `allInMinH` para 1,00 não bastava: `H = 1` exato aparece em 6% das decisões (mãos com all-in ainda em 51%). Como o esquema não aceita limiar acima de 1, o atalho foi desligado pelo peso de `Beat` (0,6 → 0,59), que leva o máximo de `H` a 0,99. A lógica de `Limiar.Bots` não mudou.

## Valores

| Parâmetro | Cons. antes → depois | Agr. antes → depois | Blef. antes → depois |
|---|---|---|---|
| `allInMinH` | 0,90 → 1,00 | 0,94 → 1,00 | 0,88 → 1,00 |
| `bet.minH` | 0,55 → 0,62 | 0,88 / 0,68 → 0,90 / 0,72 | 0,55 → 0,62 |
| `bet.potFraction` | ½ → ¼ | 1 / ¾ → ½ / ⅜ | ¾ → ⅜ (e `bluffBet`) |
| `raise.minH` | 0,75 → 0,93 | 0,88 → 0,95 | 0,75 → 0,93 |
| `raise.multiplier` | 2,5 → 2 | 3 → 2 | 3 → 2 (e `bluffRaise`) |
| `callMargin` | 0,00 → 0,25 | 0,12 → 0,30 | −0,02 → 0,22 |

Comum: `strength.weightBeat` 0,6 → 0,59. `allInStackCommitFraction` fica em 0,50.

## Antes × depois (média das 5 seeds)

| Novato | Antes | Depois | Alvo |
|---|---|---|---|
| Mãos com all-in | 82,7% | **21,4%** | ≤ 25% |
| All-in conservador | 35,6% | **7,8%** | ≤ 10% |
| All-in agressivo | 28,8% | **7,0%** | ≤ 10% |
| All-in blefador | 40,2% | **8,4%** | ≤ 10% |
| Pote médio (antes) | 388 | 86 | — |
| Mãos com pote paralelo | 37% | 11% | — |
| Mãos com showdown | 75% | 68% | — |
| Remoções sem fichas | 3.083 | 780 | — |
| `netPerHandInAntes` cons / agr / blef | +0,08 / +0,18 / −0,31 | −0,35 / +0,05 / +0,41 | `|x|` ≤ 1,5 |

Violações: 0; `chips.delta`: 0 e `botFallbacks`: 0 nas 30 execuções. Cerca de 15 s por execução de 10.000 mãos; a mesma seed gera o mesmo arquivo byte a byte.

**Folga:** em 13 seeds (1–13, Novato) a média de mãos com all-in é 20,8% (pior seed 24,6%), e o pior all-in de perfil numa seed é 9,2%.

## Efeito em Média e Alta

`bots.json` vale para as três salas, e os buy-ins são proporcionais ao ante (20 a 100 antes), então o efeito é o mesmo:

| Sala | Mãos com all-in | All-in cons / agr / blef | Pote médio (antes) | `net` cons / agr / blef |
|---|---|---|---|---|
| Novato | 82,7% → 21,4% | 35,6 / 28,8 / 40,2 → 7,8 / 7,0 / 8,4 | 388 → 86 | −0,35 / +0,05 / +0,41 |
| Média | 82,7% → 21,5% | 35,6 / 28,8 / 40,2 → 7,9 / 7,0 / 8,3 | 389 → 86 | −0,39 / +0,09 / +0,41 |
| Alta | 82,7% → 21,4% | 35,6 / 28,8 / 40,2 → 7,8 / 7,0 / 8,3 | 389 → 86 | −0,38 / +0,12 / +0,36 |

Se o PO quiser salas com temperamentos diferentes (Alta mais agressiva que a Novato), isso exige parâmetros por sala, ou seja, código.

## Limites

- Tudo foi medido bot contra bot. A sensação de jogo (G5) só se confirma num playtest.
- Os bots aumentam só com mão quase perfeita (`H ≥ 0,93`), e um jogador atento pode aprender a largar diante de um raise. O blefe de raise (15%) continua.
- Pote médio de 86 antes ainda é 860 fichas na Novato: os stacks crescem porque quem ganha não sai da mesa.
