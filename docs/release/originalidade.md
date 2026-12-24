# Revisão de originalidade (M4-T17)

Data: 2026-12-15. Escopo: `AGENTS.md` (topo e regra de ouro 12), textos de UI em `mobile/lib/**`, `docs/**`, `README`s, `art/`, `tools/`, assets (`mobile/assets/**`), shader e rascunho da ficha da loja (`ficha-da-loja.md`). Não é parecer jurídico.

## 1. Resultado

- **Nenhum nome, texto, arte ou asset cita programa de TV, série, emissora ou marca de terceiros nos textos do produto.** Varredura com `grep -rIn -i` (código, docs, tools, art, assets, exceto binários) por: poker, blackjack, vinte-e-um, texas, hold'em, cassino/casino, Vegas, jackpot, bingo, roleta, caça-níquel, "dinheiro real", marcas de operadores (bet365, Zynga, PokerStars), emissoras e programas (Netflix, Globo, SBT, "show do"), franquias (Pokémon, Mario, Nintendo, Disney, Marvel, Squid).
- **Achados menores (termos genéricos de jogo, sem marca), todos de baixo risco** (§2). Nenhum exige mudança antes da publicação; alguns merecem cuidado na loja.
- **Pendências de licença** (§3): 1 de severidade Média (licença do LoRA de pixel art sem declaração visível) e 1 Média já conhecida (P-18, registro Stability AI). Nenhuma impede o merge; ambas bloqueiam a publicação.
- **Pendência de nome** (INPI/jogos): ver `busca-de-marca.md`. É o ponto de maior risco.

## 2. Achados da varredura de termos (arquivo:linha)

| # | Onde | Texto | Avaliação | Ação |
|---|---|---|---|---|
| 1 | `mobile/assets/sfx/sources.json:10` e `tools/sfx-pipeline/sfx_manifest.json:27` | prompt do SFX do baralho: "…casino table" | Termo genérico, só em prompt interno (fora do bundle de textos do app). | Nenhuma. Opcional: trocar por "card table" se o manifesto for regerado. |
| 2 | `mobile/assets/sfx/sources.json:52,66,108`; `tools/sfx-pipeline/sfx_manifest.json:54,63,92` | prompts: "ceramic poker chip(s)" | "Poker chip" é o nome genérico do objeto. Só prompt interno. | Nenhuma. |
| 3 | `mobile/assets/sprites/sources.json:113,134,145` | prompts dos ícones: "gold poker chips" | Idem (descritivo, arquivo fora do bundle). | Nenhuma. |
| 4 | `docs/02-economy-and-ads.md:22` | sala "High Roller" | Expressão comum, sem marca; mas o app usa "Alta" (`mobile/lib/features/lobby/rooms.dart:55`). Divergência de nome entre doc e app, não de originalidade. | Registrar como dívida de doc (o doc 02 vence: o Game Designer decide qual nome vale). |
| 5 | `docs/02-economy-and-ads.md:20` vs `mobile/lib/features/lobby/rooms.dart:40` | "Iniciante" (doc) × "Novato" (app) | Idem. | Idem. |
| 6 | `AGENTS.md:70` | UI menciona `Fold`, `Check/Call`, `Bet/Raise`, `all-in` | Vocabulário genérico de apostas em cartas; nos textos visíveis ao jogador em PT-BR o app usa "Puxar", "Parar", "Mostrar". Confirmar que os rótulos dos botões de aposta visíveis (`mobile/lib/features/table/widgets/action_bar.dart`, `bet_sheet.dart`) também estão em PT-BR original. | Verificar na revisão visual do gate de release. |
| 7 | `docs/01-game-design.md:5` | "regra de referência pública de um jogo de cartas de apostas… Nenhum texto do produto cita a origem da regra." | Correto e coerente com a regra 12. Regras de jogo em si não são protegidas, mas a **origem não pode aparecer** em loja, tutorial ou marketing. | Ficha da loja (`ficha-da-loja.md`) já evita qualquer comparação. |
| 8 | `art/PROMPTS-M3-T13.md:14` | "sem brilho de cassino" | Frase negativa de direção de arte. | Nenhuma. |
| 9 | `mobile/ios/Runner/Info.plist` | `CFBundleDisplayName` = "Limiar" | Nome do produto; sujeito ao resultado de `busca-de-marca.md`. | Se o nome mudar, atualizar. |

Cuidados editoriais para a loja e o marketing (regra 12): **não** usar "poker", "blackjack", "cassino", "aposta valendo dinheiro", "ganhe dinheiro", "jackpot" nem "como no programa X" em título, subtítulo, descrição, capturas de tela ou vídeos.

## 3. Assets: origem e licenças

| Asset | Origem registrada (`mobile/assets/LICENSES.md`) | Uso comercial | Atribuição | Pendência |
|---|---|---|---|---|
| Fontes Pixelify Sans e Silkscreen | Pastas `ofl/` do repositório `google/fonts`; textos OFL em `mobile/assets/fonts/OFL-*.txt` | Sim (SIL OFL 1.1; não vender a fonte isolada) | Manter o texto da OFL no repositório/app; **incluir os avisos de direitos autorais de cada fonte na tela "Licenças" do app** | Verificar se o app tem tela de licenças (M4-T14/T18?). |
| Sprites gerados por IA (faces, versos, avatares, ícones, versos extras) | SDXL Base 1.0 + VAE `sdxl-vae-fp16-fix` + LoRA `nerijs/pixel-art-xl`; pós-processamento próprio | **SDXL: sim**, sob a licença CreativeML Open RAIL++-M (com restrições de uso, por exemplo não gerar conteúdo ilegal ou enganoso). **LoRA: sim**, CreativeML Open RAIL-M | Pela RAIL++-M, quem distribui os **pesos** repassa as restrições; distribuir só as saídas (imagens) não exige isso, mas convém manter o texto da licença nos documentos | Nenhuma. Correção de 2026-12-24: o [card do LoRA](https://huggingface.co/nerijs/pixel-art-xl) declara `creativeml-openrail-m`. Pela §6 da [licença](https://huggingface.co/spaces/CompVis/stable-diffusion-license/raw/main/license.txt), o licenciante não reivindica direitos sobre as imagens geradas; elas só não podem contrariar as restrições de uso. |
| Ícone do app e arte de marca (`app_icon_*`, `wordmark_limiar.png`) | IA (trilha C) e código (trilha B) | Idem | Idem | Sujeitos ao nome final (`busca-de-marca.md`). |
| Imagens geradas por IA: autoria | — | — | — | **Revisão jurídica:** a proteção por direito autoral de imagens geradas por IA é incerta no Brasil e nos EUA (pode não haver titularidade exclusiva). Isso não impede o uso, mas o Limiar pode não conseguir impedir cópia. Decisão do PO; sem ação técnica. |
| Pipeline de sprites e "quantização" de paleta | Scripts do pipeline externo `cardgame_assets_pipeline` (fora do repositório) | — | — | Confirmar que o pipeline externo é do PO/original (nada de código de terceiros embutido nas saídas). |
| SFX (15 `.ogg`) | Stable Audio 3 Small-SFX (Stability AI Community License), GPU do PO | Sim, **com registro comercial** na Stability AI e receita anual < US$ 1 milhão | Sem NOTICE nem "Powered by Stability AI" (conforme leitura da licença registrada em `LICENSES.md`) | **P-18 (aberta):** o PO precisa fazer o registro em stability.ai/community-license antes de publicar. Se a receita passar de US$ 1 milhão, é preciso licença Enterprise. |
| Shader `felt_waves.frag` | Código original (5 senos + 1 `atan`), sem referência a Shadertoy ou terceiros (grep sem achados) | Sim | — | — |
| Código | Dependências Flutter/.NET com licenças permissivas (pubspec: `flutter_riverpod`, `signalr_netcore`, `audioplayers`) | Sim (confirmar com um relatório de licenças) | Licenças de dependências devem aparecer na tela "Licenças" (o Flutter gera isso com `showLicensePage`) | Fazer o relatório de licenças no hardening (M4). |
| AdMob / Google Mobile Ads | SDK do Google | Sim (termos do AdMob) | Política de dados e consentimento (UMP) | Ver pendências em `README.md` (Privacidade). |

## 4. Conferência dos nomes dos itens da loja (`docs/02` §4)

Foram lidos os 18 SKUs: Grafite, Néon Noturno, Cobre & Carvão, Aurora Austral, Liso, Losangos, Ondas, Constelação, Vitral, Ouro Fosco, Raposa, Coruja, Gato de Óculos, Autômato, Lobo, Dragão de Papel, Astronauta, Fênix. São nomes comuns do português, sem marca de terceiros nem personagem protegido. "Dragão de Papel" e "Astronauta" são genéricos; nenhuma ação.

## 5. Pendências novas (para o `STATUS.md`, registradas pelo Orquestrador depois)

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| 1 | Colidência do nome "Limiar" com INPI 942421230 (cl. 9) e 940006421 (cl. 28) e com o estúdio Limiar Studios (`busca-de-marca.md`) | Alta | PO + agente de PI | publicação |
| 2 | Consulta manual USPTO/EUIPO/WIPO e lojas no dia do envio | Média | PO | publicação |
| 3 | ~~Licença do LoRA `nerijs/pixel-art-xl`~~ resolvida em 2026-12-24: declarada como CreativeML Open RAIL-M (§3) | — | — | — |
| 4 | Tela de "Licenças" no app (fontes OFL, dependências) | Baixa | Mobile (M4) | publicação |
| 5 | Nomes de sala divergem entre `docs/02` (Iniciante/High Roller) e o app (Novato/Alta) | Baixa | Game Designer | nada |
