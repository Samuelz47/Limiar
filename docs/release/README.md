# docs/release: textos da loja, documentos legais e o que falta para publicar

Os textos para o público estão prontos (M4-T37, D-180). **Publicar no site e enviar às lojas é ação do PO.** **Não houve revisão jurídica** (D-176; o PO não tem advogado): cada ponto foi respondido com fonte oficial ou virou um **risco conhecido, decisão do PO** (abaixo). Isto **não é parecer jurídico**.

| Arquivo | O que é | Vai para o público? |
|---|---|---|
| `termos.md` | Termos de Uso | Sim |
| `politica-de-privacidade.md` | Política de Privacidade | Sim |
| `faq.md` | Perguntas frequentes | Sim |
| `ficha-da-loja.md` | Textos das lojas, faixa etária e capturas que faltam | Copiar para os consoles |
| `formulario-de-dados.md` | Segurança dos dados (Play), App Privacy (Apple) e questionário de idade | Copiar para os consoles |
| `politica-das-lojas.md` | O que as lojas, o AdMob e a lei pedem (M4-T12 e M4-T38) | Não |
| `atendimento-idade.md` | Roteiro e respostas prontas para quem contesta a idade por e-mail (P-650) | Não |
| [`teste-fechado-android.md`](teste-fechado-android.md) | Roteiro do PO: chave de upload, AAB de staging (`--teste-fechado`), teste fechado no Play, SHA-1, convite e passagem para a produção (P-537, P-905, P-906) | Não |
| [`moderacao.md`](moderacao.md) | Roteiro do PO para as denúncias de Amigos: ver, decidir em até 2 dias, desfazer e responder ao jogador (S1-T10) | Não |
| `busca-de-marca.md`, `originalidade.md`, `ajuste-manual-de-fichas.md` | Marca, originalidade e roteiro do operador | Não |

## Endereços do site (para a M4-T31)

| Endereço | Conteúdo | De onde sai |
|---|---|---|
| `https://limiar.mastsoft.tech/` | Apresentação do jogo | `ficha-da-loja.md`, "Descrição longa" |
| `…/termos` | Termos de Uso | `termos.md` |
| `…/privacidade` | Política de Privacidade | `politica-de-privacidade.md` |
| `…/faq` | Perguntas frequentes | `faq.md` |
| `…/excluir-conta` | Como excluir a conta (o Play exige uma página própria) | `politica-de-privacidade.md`, "Excluir a conta" (§11) |
| `…/contato` | Nome do estúdio e **mastsoftware.contato@gmail.com** | `termos.md`, abertura |
| `…/app-ads.txt` | Arquivo do AdMob | M4-T31 |

As páginas estão em [`site/`](../../site/README.md), geradas destes arquivos por `python3 site/build.py`: **quem mudar um documento desta tabela roda o script e leva `site/public/` no mesmo commit** (`--check` acusa página desatualizada). Publicação: M4-T41.

Regras para gerar as páginas: os comentários HTML (`<!-- … -->`) não aparecem; nada mais é cortado. Há marcadores que **bloqueiam a publicação** (abaixo) e dois campos que se preenchem **na hora de publicar**.

## Marcas dentro dos textos

- **`{{DOCUMENTO_DO_VENDEDOR}}` e `{{ENDERECO_DO_VENDEDOR}}`** (Termos §5; **obrigatórios para o lançamento**): **o repositório é público**, então CPF, CNPJ e endereço **nunca** entram em arquivo, commit, PR ou mensagem. São preenchidos só na página publicada, fora do git, depois da decisão pessoa física ou empresa (P-569). `site/verificar.py` recusa publicar enquanto sobrar `{{`, e o HTML já preenchido (`site/preencher.py`, fora do repositório) não volta para ele.
- **`{{ID_DO_EDITOR_ADMOB}}`** (`app-ads.txt`): preenchido do mesmo jeito. A lista dos três marcadores fica em [`site/marcadores.json`](../../site/marcadores.json).
- **Cópia externa no Google Cloud Storage** (D-192; Política §9): a seção diz região, prazo e proteções. **Só publicar com o bucket configurado como em `infra/README.md`** (região `us-east1`, sem exclusão reversível, sem acesso público, regra de ciclo de vida aos 29 dias). Se o destino mudar, a §9 muda junto.
- **⏳ Em construção** (`<!-- M4-Txx -->`): descreve função que o app ainda não tem (hoje, só os dois prazos das listas enviadas de hora em hora, P-541). Quem entrega a task tira o ⏳. **Antes de enviar às lojas (M4-T16), procurar `⏳` e `Em construção`: não pode sobrar nada que o build não faça.**
- **A venda de fichas é lançada ligada** (decisão do PO, 2026-12-24). Por isso os dois campos do vendedor, acima, são **obrigatórios para o lançamento**. Existe uma chave no servidor para desligar a venda (`02` §8.9); se ela for usada de forma duradoura, os textos precisam ser revistos.
- **`politica-das-lojas.md` e `docs/02` §8 são da M4-T38** e os prazos e a exclusão, da M4-T33 (`03` §3.8). Se esses PRs mudarem antes do merge, os textos mudam junto.

## Respostas com fonte (o que era `[REVISÃO JURÍDICA]` e `[PO]`)

Fontes citadas: [LGPD](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/lei/l13709.htm) · [CDC](https://www.planalto.gov.br/ccivil_03/leis/l8078compilado.htm) · [Decreto 7.962/2013](https://www.planalto.gov.br/ccivil_03/_ato2011-2014/2013/decreto/d7962.htm) · [Marco Civil](https://www.planalto.gov.br/ccivil_03/_ato2011-2014/2014/lei/l12965.htm) · [ECA Digital](https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2025/lei/l15211.htm) · [CTN](https://www.planalto.gov.br/ccivil_03/leis/l5172compilado.htm) · [ANPD, Res. 2/2022](https://www.gov.br/anpd/pt-br/documentos-e-publicacoes/regulamentacoes-da-anpd/resolucao-cd-anpd-no-2-de-27-de-janeiro-de-2022) · [Res. 15/2024](https://www.in.gov.br/en/web/dou/-/resolucao-cd/anpd-n-15-de-24-de-abril-de-2024-556243024) · [Res. 19/2024](https://www.gov.br/anpd/pt-br/acesso-a-informacao/institucional/atos-normativos/regulamentacoes_anpd/resolucao-cd-anpd-no-19-de-23-de-agosto-de-2024) · [ANPD, legítimo interesse](http://www.gov.br/anpd/pt-br/centrais-de-conteudo/materiais-educativos-e-publicacoes/guia_legitimo_interesse.pdf/@@display-file/file) · [Play: dados do usuário](https://support.google.com/googleplay/android-developer/answer/10144311?hl=en) · [Play: exclusão de conta](https://support.google.com/googleplay/android-developer/answer/13327111?hl=en) · [Apple: exclusão de conta](https://developer.apple.com/support/offering-account-deletion-in-your-app/) · [Apple: diretrizes](https://developer.apple.com/app-store/review/guidelines/) · [Play: merchant of record](https://support.google.com/googleplay/android-developer/answer/7645364?hl=en) · [Google: termos entre controladores](https://business.safety.google/controllerterms/) ([AdMob incluído](https://business.safety.google/adsservices/)).

| Ponto | Resposta adotada | Fonte | Sobra risco? |
|---|---|---|---|
| Quem é o responsável | Samuel Gomes, pessoa física, estúdio Mast Studio, e-mail público | PO (D-183); LGPD art. 9º, III e IV | Sim: R1 (CPF e endereço na venda) |
| Encarregado (DPO) | Não há; o e-mail é o canal | Res. ANPD 2/2022, art. 11: agente de pequeno porte, inclusive pessoa natural, é dispensado e mantém canal | Sim, pequeno: perde-se a dispensa se o tratamento virar de alto risco (arts. 3º e 4º, por exemplo larga escala) |
| Idade mínima | 18 anos, em qualquer faixa da loja; o app não abre com sinal de menor (M4-T43); conta que soubermos ser de menor é apagada | PO (D-176); LGPD art. 14; ECA Digital | Sim: R3 (autodeclaração) |
| Bases legais | Contrato (art. 7º, V), legítimo interesse (IX e art. 10) no anti-fraude, na segurança e no anúncio não personalizado, obrigação legal (II) e defesa (VI) nas compras | LGPD art. 7º; guia da ANPD de legítimo interesse | Sim, pequeno: R5 |
| Contato com o Google antes do consentimento | Legítimo interesse, não consentimento; dito na Política §7.1 e nos Termos §15 | LGPD art. 7º, IX | Sim, pequeno: R5 |
| Anúncio personalizado no Brasil (P-206) | Não personalizado; **não publicar a mensagem do IDFA** | PO; código (`05` §4.6) | Não, se a mensagem continuar em rascunho |
| Prazos (P-64, P-78, P-525) | Tabela abaixo, a mesma da `03` §3.8.8 | LGPD arts. 15 e 16 | Sim: R6 |
| Direitos e prazo de resposta | Lista do art. 18; **15 dias** | LGPD arts. 18 e 19; agente de pequeno porte tem prazo em dobro, mas prometemos 15 | Não (promessa a cumprir) |
| Decisões automáticas | Só marcam; uma pessoa decide; revisão por e-mail | LGPD art. 20; `04` A5 | Não |
| Incidente de segurança | Comunicar ANPD e afetados | LGPD art. 48; Res. 15/2024 (3 dias úteis, em dobro para pequeno porte) | Não (o PO precisa saber o prazo) |
| Transferência internacional | Servidor e cópias automáticas da hospedagem no Brasil (painel visto pelo PO em 2026-12-24; o bloco de IP do servidor é registrado no Brasil). Google fora: cláusulas-padrão da LGPD nos dados de anúncio. Cópia externa cifrada no Google Cloud Storage, Estados Unidos (PO, D-192): cláusulas-padrão da LGPD do aditivo de dados do Google Cloud; o que o art. 17, §2º, manda publicar está na Política §9 | LGPD art. 33, II, "b"; Res. 19/2024, arts. 9º e 17; [aditivo](https://cloud.google.com/terms/data-processing-addendum) (Apêndice 3, Brasil); [cláusulas](https://cloud.google.com/sccs/br-p2p-intra-group?hl=pt-br); [quem contrata no Brasil](https://cloud.google.com/terms/google-entity) | Sim, pequeno: as cláusulas são assinadas entre a Google Cloud Brasil e a Google LLC, e o PO é o controlador em nome de quem elas operam. É leitura dos textos, sem parecer |
| Aviso de bots | Nos Termos, FAQ e loja; sem selo na mesa | D-176; CDC art. 6º, III (informação) | Sim, pequeno: quem não lê a loja pode dizer que não sabia; uma linha na tela de salas resolveria |
| Suspensão e contestação | Só acompanhar ou suspender, sempre por uma pessoa; fichas não são tiradas como punição; contestar em 30 dias, primeira resposta em 5 e decisão em 10 (prazos aprovados pelo PO, P-509) | Procedimento da P-509 (#229); CDC art. 51, IV; Decreto 7.962, art. 4º (resposta em até 5 dias) | Sim: suspensão sem prazo é contestável, e em conta convidada o acesso pode se perder |
| Limitação de responsabilidade | Só o que a lei permite (perda de conta não salva, falha externa), sem afastar direitos | CDC arts. 14, §3º, 25 e 51, I | Pequeno: cláusula que atenue indenização é nula |
| Foro | Lei brasileira, domicílio do consumidor | CDC art. 101, I | Não |
| Arrependimento e reembolso | Regra da M4-T38 (`docs/02` §8.6): em até 7 dias, devolve sempre; depois, só fichas não gastas; falha nossa, sempre (decisão do PO) | CDC art. 49; Decreto 7.962, arts. 4º e 5º | Sim: R2 (dívida de fichas) |
| Fichas compradas não vencem e não têm saque | Termos §4 e §5 | Apple 3.1.1; Play Payments | Não |
| Exclusão de conta | No app e por página; o que fica está escrito | Apple 5.1.1(v); Play; LGPD art. 16, I | Não |
| Loja de cosméticos e pacotes são caixa de recompensa? | Não: preço e item/quantidade fixos, escolhidos antes | ECA Digital; `politica-das-lojas.md` §1.5 | Não |
| Faixa etária (J4, P-528) | 18+ na Apple; no Play, o que o IARC der (esperado 18) | `politica-das-lojas.md` §1.2 e §2.2 | Não (depende do questionário) |
| Apostas de quota fixa (J5) | Não alcança: sem multiplicador nem prêmio em dinheiro | MP 1.394/2026; `politica-das-lojas.md` §7.5 | Sim: a MP tramita até 2027-03-04 e pode mudar |
| Jogo de azar (J1) e "equivalentes" do ECA Digital (J2) | Sem resposta oficial | Lei das Contravenções, art. 50; Decreto 12.880 | **Sim: R3 e R4** |
| Guarda de registros de acesso | Pessoa física não é obrigada | Marco Civil, art. 15 (só pessoa jurídica) | Sim: com CNPJ passa a valer 6 meses, e o app não guarda esse registro hoje (task) |

## Riscos que sobram (para o PO decidir)

| # | Risco | Gravidade | O que reduz |
|---|---|---|---|
| R1 | **Vender no Brasil como pessoa física publica dados seus.** O Decreto 7.962, art. 2º, pede nome, CPF ou CNPJ e **endereço físico** em quem vende por meio eletrônico. No Brasil, **o vendedor é o PO nas duas lojas** ([Google](https://support.google.com/googleplay/android-developer/answer/7645364?hl=en): o Brasil não está na lista em que o Google vende; [Apple](https://developer.apple.com/support/downloads/terms/exhibits/Exhibits-to-Schedule-2-and-3-Portuguese-Brazil.pdf): age como agente do desenvolvedor, conforme a M4-T38), e o Play mostra o endereço completo de quem monetiza (P-538, P-569) | Alta | CNPJ com endereço comercial (perguntar a um contador qual tipo). Com a venda ligada no lançamento, decidir isso **antes** dele. Com CNPJ, ver a linha do Marco Civil |
| R2 | **A dívida de fichas**, a trava de 3 compras por dia do comprador novo e a suspensão após 3 reembolsos podem ser vistas como ônus ou restrição ao consumidor (CDC arts. 39 e 49). Sem revisão jurídica | Média | Regra escrita nos Termos, igual para todos, com revisão por uma pessoa. Risco conhecido, decisão do PO |
| R3 | **ECA Digital e autodeclaração.** Se o jogo for "equivalente" a jogo de azar, a lei pede verificação de idade sem autodeclaração, e o sinal da loja pode ser autodeclarado. Sem sinal, um menor joga (não compra) | Média, com a M4-T43 no build; Alta sem ela | Sinal de idade da loja a cada abertura (opção B, D-205; `politica-das-lojas.md` §7.4). O que sobra é risco conhecido, decisão do PO; rever antes de 2027-03-17 (P-597) |
| R4 | **Venda de fichas apostáveis** pode ser discutida como jogo de azar (Contravenções, art. 50) | Alta | O PO decidiu lançar com a venda ligada: risco conhecido, decisão do PO (P-567). A chave do servidor desliga a venda se preciso |
| R5 | Legítimo interesse para o contato com o Google e o anúncio não personalizado não foi confirmado pela ANPD para kits de anúncio | Baixa | Pedir consentimento também no Brasil (menos receita) se a ANPD orientar diferente |
| R6 | A Política promete prazos que **o código ainda não limpa** (marcados ⏳). Publicar com o ⏳ é honesto; tirar o ⏳ sem a limpeza, não | Média | Limpeza diária feita na M4-T33 (`limiar_purge_personal_data`, `03` §5.1). Os prazos da compra também (M4-T39). Seguem com ⏳ as duas listas enviadas de hora em hora: contas excluídas e reembolsos à mão (P-541) |
| R7 | Marca "Limiar" com conflito aberto (`busca-de-marca.md`) | Alta | P-11 |
| R8 | **E-mails de atendimento num Gmail comum.** O que a pessoa escreve fica no Google, que pode guardá-lo fora do Brasil, sem contrato de tratamento de dados nem cláusulas-padrão. O volume é pequeno e é a própria pessoa que envia (nome no jogo, código da conta e a mensagem) | Baixa | E-mail com contrato de tratamento de dados (por exemplo, Google Workspace, pago). Sem isso, risco conhecido, decisão do PO |
| R9 | **Imposto da venda como pessoa física.** A Receita pode entender que venda habitual equipara o PO a empresa (RIR, art. 162, §1º, II), apesar da exceção do autor que explora a própria obra (`politica-das-lojas.md` §7.6) | Média | Carnê-leão todo mês; rever aos R$ 5.000 num mês ou R$ 40.500 no ano; ou abrir empresa no Simples. Risco conhecido, decisão do PO (D-236) |

## Prazos de guarda (o PO aprova no PR)

São os mesmos da `03` §3.8.8. A limpeza diária existe desde a M4-T33 e cobre os prazos da compra (M4-T39); falta ligar as listas de hora em hora (P-541).

| Dado | Prazo proposto | Motivo |
|---|---|---|
| Conta, saldo, itens, vínculo, sessões, registro de bônus | Enquanto a conta existir; **sem exclusão por falta de uso** | Fichas compradas não podem vencer (Apple 3.1.1); não há canal para avisar antes de apagar |
| Movimentações de fichas | Enquanto o jogo existir; depois da exclusão, só com o código aleatório (pseudônimo, não anônimo) | São a contabilidade (INV-02) e não se editam |
| Registro das compras | 5 anos, do 1º dia do ano seguinte | CTN arts. 173, 174 e 195, parágrafo único; RIR art. 69, §2º (vale também para pessoa física, D-236) |
| `refresh_tokens` | Até vencer (180 dias) | Antes disso detectam reuso |
| `signup_ip_hash`, `signup_net_hash` (P-78) | 8 dias do cadastro | O limite usa 24 h e a detecção, 7 dias |
| `ad_sessions` (P-114 b) | 7 dias depois de vencer | O crédito já está no ledger |
| `security_flags` de sinais | 180 dias | Revisão e reincidência |
| Ajustes manuais e revisões | Sem prazo automático na v1.0 | Explicam lançamentos |
| Marca de bônus de conta excluída | 12 meses | Impede recriar para ganhar bônus |
| Marca do aparelho nas compras de conta excluída | 180 dias | Impede recriar para escapar da suspensão por reembolsos (M4-T38) |
| `hand_history` | 30 dias, mais 30 no backup remoto | Já implementado (D-150) |
| Backups nossos | 7 dias na VPS (mais, enquanto a trava de restauração estiver fechada: P-654), 30 na remota | VPS: já implementado (script). Remota: regra de ciclo de vida do bucket, que o PO configura (item 7 da lista abaixo) |
| Cópias automáticas da VPS (hospedagem) | Semanais, até serem substituídas por mais novas | [Padrão da Hostinger](https://docs.hostinger.com/vps/snapshots-and-backups); ela não publica o número de cópias guardadas. O PO confere no painel |
| Lista de contas excluídas | 40 dias | Não ressuscitar conta ao restaurar backup |
| Logs | Rotação por tamanho (3 × 10 MB) | Já implementado |
| E-mails de atendimento | 12 meses; 5 anos se ligados a compra | CDC art. 27 (5 anos para reparação) |

## Checklist de publicação

| # | Item | Quem | Estado |
|---|---|---|---|
| 1 | **Nome:** o jogo se chama **Limiar** e o estúdio, **Mast Studio** (D-176). A busca de colisão está em `busca-de-marca.md` (P-11) | PO | decidido |
| 2 | Concluir a busca manual em USPTO, EUIPO/TMview e WIPO e conferir o nome direto na App Store e no Google Play no dia do envio | PO | aberto |
| 3 | Depositar a marca no INPI (classes 9 e 41, e avaliar 28 e 42), se o nome for mantido | PO (+ agente de PI) | aberto |
| 4 | **Registro comercial na Stability AI** (stability.ai/community-license): feito em 2026-12-24 (D-194; o PO guarda o print da confirmação) | PO | feito |
| 5 | Licença do LoRA `nerijs/pixel-art-xl`: declarada como CreativeML Open RAIL-M, permite o uso das imagens (`originalidade.md` §3) | — | feito |
| 6 | **Termos, Política e FAQ** prontos (riscos R1 a R8; sem revisão jurídica) | GD | feito (M4-T37); **PO** aprova |
| 7 | **Antes de publicar:** criar o bucket e o remoto do Google Cloud Storage (`infra/README.md`, P-98). Na hora de publicar, preencher `{{DOCUMENTO_DO_VENDEDOR}}` e `{{ENDERECO_DO_VENDEDOR}}` fora do git (P-569) | PO | aberto |
| 8 | **E-mail** (mastsoftware.contato@gmail.com) e **responsável** (Samuel Gomes, pessoa física) | PO | decidido (D-183) |
| 9 | Publicar Termos, Política, FAQ, exclusão de conta e contato nos endereços acima e colocar os links nas lojas, no app (Perfil) e na mensagem do AdMob | M4-T41 + PO | páginas prontas (M4-T31); falta publicar |
| 10 | Preencher os questionários de classificação e os formulários de dados com `formulario-de-dados.md` | PO | aberto |
| 11 | **Consentimento** de anúncios (Google UMP): **código feito na M4-T28** (`05` §4.6). Falta o PO configurar no AdMob (Privacidade e mensagens: mensagem das leis europeias; **não** publicar a do IDFA) e provar em aparelho (P-207, P-215) | PO + Mobile | parcial (código feito) |
| 12 | Identificar os bots na mesa: **não** (D-176). O aviso de que há bots continua nos Termos, no FAQ e na ficha da loja | PO | decidido |
| 13 | **Excluir conta** no app e pela web: spec em `03` §3.8 e `05` §4.8, código e botão (M4-T33, M4-T34) | Backend + Mobile | código feito; faltam a prova em aparelho (P-630) e a página no ar (M4-T41) |
| 14 | Tela de **Licenças** no app (fontes OFL e dependências): em Perfil → Licenças (P-65) | Mobile | feito |
| 15 | **Guardas no build de release** (M4-T30, P-196, P-209 b, P-258, P-655). Na **mesma máquina** do build: (1) `tools/check_release_defines.sh --self-test` e `tools/check_ads_formats.sh --self-test` (precisam de `python3` e `unzip`); (2) da pasta `mobile/`, **antes** do build, `../tools/check_release_defines.sh <os mesmos argumentos do flutter build>`: exige `FLAVOR=prod`, `SERVER_URL=https://…`, sem `ACCESS_TOKEN`, e `ADMOB_REWARDED_ANDROID`/`ADMOB_REWARDED_IOS` reais, um de cada, recusando o publisher de teste `3940256099942544`; e **recusa** `SELLER_DOCUMENT` e `SELLER_ADDRESS`, para o CPF não entrar no binário (D-265: os dois ficam só na página dos Termos). `SELLER_NAME` é opcional, mas não pode vir vazio. **Antes de lançar o app com venda**, abrir a página publicada dos Termos (`https://limiar.mastsoft.tech/termos#5-compra-de-fichas`) e conferir que o §5 mostra CPF ou CNPJ e endereço preenchidos, sem `{{`: o app vende mesmo que a página não esteja pronta. Formas de define aceitas: `--dart-define=CHAVE=valor`, `--dart-define CHAVE=valor` e `--dart-define-from-file` com **objeto JSON em UTF-8** (não `.env`); `-D`, `--dart-defines`, `--DartDefines`, `--extra-front-end-options` e `-P dart-defines=…` são recusados (`-PadmobAppId=…` é aceito). Gerar o release **só com `flutter build`**, nunca com `./gradlew` direto nem pelo Archive do Xcode: o guarda confere os argumentos do `flutter build`, e não os defines que essas duas formas usam; (3) build **sem `--obfuscate`** (com ele a guarda do binário não enxerga e falha); (4) **depois** do build, `tools/check_ads_formats.sh --binary <app.aab\|app.apk\|app.ipa> --release` (`RewardedAd` e `loadRewardedAd` visíveis no snapshot, sem formato fora do escopo e sem o ID de APP de teste no manifesto/`Info.plist`). **No AAB do Android**, também `python3 tools/check_apk.py signature <app.aab> --sha1 <SHA-1 da chave de upload>`, que recusa a chave de debug; o release Android sem `mobile/android/key.properties` falha no Gradle (P-905, [roteiro](teste-fechado-android.md)). O **AAB do teste fechado** (staging, D-289) não é o release: usa `check_release_defines.sh --teste-fechado` ([roteiro](teste-fechado-android.md), item 4). Qualquer falha para o release; o CI já roda o `--self-test` dos dois e o `--source` de anúncios | PO (ou quem fizer o build) | roteiro pronto; falta rodar no 1º build real (P-209 c) |
| 16 | Site do desenvolvedor com `app-ads.txt` e revisão de prontidão do app no AdMob: sem isso o AdMob não serve anúncio por inteiro (`politica-das-lojas.md` §3.3, P-531) | PO | aberto (o `app-ads.txt` está pronto em `site/`; falta o ID do editor e publicar, M4-T41) |
| 17 | **Capturas de tela e imagem de destaque** (lista em `ficha-da-loja.md`). O app sai também para **iPad** (P-546): conferir o layout (task do app) e tirar as capturas de 13" no simulador do Xcode | PO + Mobile | aberto |
| 18 | **Vender fichas** (ligada no lançamento): contratos e dados de pagamento nas lojas (P-571) e dados do vendedor (P-569), obrigatórios; antes do lançamento, a página publicada dos Termos abre com CPF ou CNPJ e endereço preenchidos, sem `{{` (item 15); cadastrar os 4 produtos (`ficha-da-loja.md`). Passo a passo em `politica-das-lojas.md` §7.8 | PO | aberto |
| 19 | **Cópias automáticas da hospedagem:** elas não passam pelo nosso apagamento. Depois de restaurar uma, reaplicar a lista de exclusões, que precisa estar **fora da VPS** (`03` §3.8.6), e **nunca restaurar cópia com mais de 40 dias** (promessa da Política §10; a Hostinger não publica por quanto tempo guarda as cópias; regra no roteiro de restauração, P-541) | Backend + PO | aberto |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-24 | D-180 | M4-T37: ficha, FAQ, Termos, Política e formulário prontos, com compra de fichas e exclusão de conta; sem `[REVISÃO JURÍDICA]`; endereços do site; respostas com fonte, riscos R1 a R7 e prazos de guarda (P-529, P-523, P-528, P-64, P-78, P-206, P-525) | Game Designer & Economista |
| 2026-12-24 | D-192 | Cópia de segurança externa no Google Cloud Storage, região `us-east1`, cifrada antes de sair do servidor (decisão do PO, P-98): Política §8 e §9 (transferência internacional, Res. 19/2024, art. 17), formulário, R8 (Gmail do atendimento) e roteiro do remoto em `infra/README.md` | Game Designer & Economista |
| 2026-12-24 | D-199 | M4-T31: o site é gerado destes documentos (`site/`); marcador novo `{{ID_DO_EDITOR_ADMOB}}` no `app-ads.txt`, com a lista em `site/marcadores.json`; registro comercial na Stability AI marcado como feito (D-194) | Mobile & Game Feel Dev |
| 2026-12-24 | D-205 | R1: o PO decidiu vender como pessoa física. Termos §11 e FAQ: os 30 dias para contestar contam da data da suspensão | Orquestrador (decisão do PO) |
| 2026-12-25 | D-212 | Conta no app pronta (M4-T33, M4-T34): saem os ⏳ de salvar e excluir conta e dos prazos já limpos. Política §4.4 e formulário: o kit do Play Games liga na abertura e coleta uso e diagnóstico também do convidado (P-632). Política §4.3, §10 e §11: registro da compra de conta excluída não é anônimo, pedido de compra (180 dias) e atendimentos de compra (P-624) | Orquestrador |
| 2026-12-25 | D-213 | M4-T43 (P-596): Política §2, §4.3, §5 e §6, Termos §3, FAQ, formulário de dados e R3 com a idade na abertura, marcados ⏳ até o código entrar. O formulário corrige: a faixa de idade não sai do aparelho | Game Designer & Economista |
| 2026-12-25 | D-213 | M4-T43, código: saem os ⏳ da idade na abertura (Política §2, §5 e §6, Termos §3 e FAQ). Seguem com ⏳ os da compra | Mobile & Game Feel |
| 2026-12-26 | D-215 | M4-T40: saem os ⏳ da compra (Política, Termos, FAQ e formulário); o kit de cobrança do Google entra na Política e no formulário (SEC-R253-02, P-624). Ficam com ⏳ só as duas listas da P-541. Ajustes da conferência do Security: comprovante da compra na Política e exceções a "o que foi pago é entregue" nos Termos (SEC-R253-12, 13 e 15) | Orquestrador |
| 2026-12-26 | D-219 | P-655: o guarda do build de produção exige os dados do vendedor (item 15). P-650: `atendimento-idade.md`, roteiro de quem contesta a idade por e-mail | Mobile & Game Feel Dev e Game Designer |
| 2026-12-26 | D-232 | P-720 (SEC-R267-01): Política §4.3 diz que, numa compra da App Store em dúvida, gravamos a primeira conta que a enviou, a hora e se outra também enviou, e o que sai na exclusão; formulário de dados §2 igual | Game Designer & Economista |
| 2026-12-26 | D-236 | Prazo do registro das compras confirmado também para pessoa física (P-542); R9, imposto da venda (P-569) | Orquestrador |
| 2026-12-27 | D-265 | P-794: o app e o build deixam de receber CPF e endereço do vendedor; o guarda recusa os dois defines (item 15), com a conferência da página publicada dos Termos antes de lançar com venda (itens 15 e 18) | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-29 | D-286 | P-905: o release do Android assina com a chave de upload (`key.properties`, fora do git); roteiro do teste fechado em `teste-fechado-android.md` e conferência da assinatura do AAB (item 15) | Mobile & Game Feel Dev |
| 2026-12-29 | D-289 | P-906: o teste fechado sai no staging, com `--teste-fechado` no guarda, e passa para a produção na mesma faixa | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-31 | D-333 | Item 15: o guarda de anúncios não usa mais `strings` desde o #370 (SEC-S1-72) | Orquestrador |
