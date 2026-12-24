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

Regras para gerar as páginas: os comentários HTML (`<!-- … -->`) não aparecem; nada mais é cortado. Há marcadores que **bloqueiam a publicação** (abaixo) e dois campos que se preenchem **na hora de publicar**.

## Marcas dentro dos textos

- **`{{DOCUMENTO_DO_VENDEDOR}}` e `{{ENDERECO_DO_VENDEDOR}}`** (Termos §5; **obrigatórios para o lançamento**): **o repositório é público**, então CPF, CNPJ e endereço **nunca** entram em arquivo, commit, PR ou mensagem. São preenchidos só na página publicada, fora do git, depois da decisão pessoa física ou empresa (P-569). A M4-T31 não publica a página enquanto sobrar `{{`, e o HTML já preenchido não volta para o repositório.
- **Cópia externa no Google Drive** (D-192; Política §9): o texto diz onde a cópia fica, mas **não cita base para a transferência internacional** (risco R8). Antes de publicar, o PO decide o R8.
- **⏳ Em construção** (`<!-- M4-Txx -->`): descreve função que o app ainda não tem (compra: M4-T39/T40; salvar e excluir conta: M4-T33/T34; prazos de limpeza automática). Quem entrega a task tira o ⏳. **Antes de enviar às lojas (M4-T16), procurar `⏳` e `Em construção`: não pode sobrar nada que o build não faça.**
- **A venda de fichas é lançada ligada** (decisão do PO, 2026-12-24). Por isso os dois campos do vendedor, acima, são **obrigatórios para o lançamento**. Existe uma chave no servidor para desligar a venda (`02` §8.9); se ela for usada de forma duradoura, os textos precisam ser revistos.
- **`politica-das-lojas.md` e `docs/02` §8 são da M4-T38** e os prazos e a exclusão, da M4-T33 (`03` §3.8). Se esses PRs mudarem antes do merge, os textos mudam junto.

## Respostas com fonte (o que era `[REVISÃO JURÍDICA]` e `[PO]`)

Fontes citadas: [LGPD](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/lei/l13709.htm) · [CDC](https://www.planalto.gov.br/ccivil_03/leis/l8078compilado.htm) · [Decreto 7.962/2013](https://www.planalto.gov.br/ccivil_03/_ato2011-2014/2013/decreto/d7962.htm) · [Marco Civil](https://www.planalto.gov.br/ccivil_03/_ato2011-2014/2014/lei/l12965.htm) · [ECA Digital](https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2025/lei/l15211.htm) · [CTN](https://www.planalto.gov.br/ccivil_03/leis/l5172compilado.htm) · [ANPD, Res. 2/2022](https://www.gov.br/anpd/pt-br/documentos-e-publicacoes/regulamentacoes-da-anpd/resolucao-cd-anpd-no-2-de-27-de-janeiro-de-2022) · [Res. 15/2024](https://www.in.gov.br/en/web/dou/-/resolucao-cd/anpd-n-15-de-24-de-abril-de-2024-556243024) · [Res. 19/2024](https://www.gov.br/anpd/pt-br/acesso-a-informacao/institucional/atos-normativos/regulamentacoes_anpd/resolucao-cd-anpd-no-19-de-23-de-agosto-de-2024) · [ANPD, legítimo interesse](http://www.gov.br/anpd/pt-br/centrais-de-conteudo/materiais-educativos-e-publicacoes/guia_legitimo_interesse.pdf/@@display-file/file) · [Play: dados do usuário](https://support.google.com/googleplay/android-developer/answer/10144311?hl=en) · [Play: exclusão de conta](https://support.google.com/googleplay/android-developer/answer/13327111?hl=en) · [Apple: exclusão de conta](https://developer.apple.com/support/offering-account-deletion-in-your-app/) · [Apple: diretrizes](https://developer.apple.com/app-store/review/guidelines/) · [Play: merchant of record](https://support.google.com/googleplay/android-developer/answer/7645364?hl=en) · [Google: termos entre controladores](https://business.safety.google/controllerterms/) ([AdMob incluído](https://business.safety.google/adsservices/)).

| Ponto | Resposta adotada | Fonte | Sobra risco? |
|---|---|---|---|
| Quem é o responsável | Samuel Gomes, pessoa física, estúdio Mast Studio, e-mail público | PO (D-183); LGPD art. 9º, III e IV | Sim: R1 (CPF e endereço na venda) |
| Encarregado (DPO) | Não há; o e-mail é o canal | Res. ANPD 2/2022, art. 11: agente de pequeno porte, inclusive pessoa natural, é dispensado e mantém canal | Sim, pequeno: perde-se a dispensa se o tratamento virar de alto risco (arts. 3º e 4º, por exemplo larga escala) |
| Idade mínima | 18 anos, em qualquer faixa da loja; conta de menor é apagada | PO (D-176); LGPD art. 14; ECA Digital | Sim: R3 (autodeclaração) |
| Bases legais | Contrato (art. 7º, V), legítimo interesse (IX e art. 10) no anti-fraude, na segurança e no anúncio não personalizado, obrigação legal (II) e defesa (VI) nas compras | LGPD art. 7º; guia da ANPD de legítimo interesse | Sim, pequeno: R5 |
| Contato com o Google antes do consentimento | Legítimo interesse, não consentimento; dito na Política §7.1 e nos Termos §15 | LGPD art. 7º, IX | Sim, pequeno: R5 |
| Anúncio personalizado no Brasil (P-206) | Não personalizado; **não publicar a mensagem do IDFA** | PO; código (`05` §4.6) | Não, se a mensagem continuar em rascunho |
| Prazos (P-64, P-78, P-525) | Tabela abaixo, a mesma da `03` §3.8.8 | LGPD arts. 15 e 16 | Sim: R6 |
| Direitos e prazo de resposta | Lista do art. 18; **15 dias** | LGPD arts. 18 e 19; agente de pequeno porte tem prazo em dobro, mas prometemos 15 | Não (promessa a cumprir) |
| Decisões automáticas | Só marcam; uma pessoa decide; revisão por e-mail | LGPD art. 20; `04` A5 | Não |
| Incidente de segurança | Comunicar ANPD e afetados | LGPD art. 48; Res. 15/2024 (3 dias úteis, em dobro para pequeno porte) | Não (o PO precisa saber o prazo) |
| Transferência internacional | Servidor e cópias automáticas da hospedagem no Brasil (painel visto pelo PO em 2026-12-24; o bloco de IP do servidor é registrado no Brasil). Google fora: cláusulas-padrão da LGPD nos dados de anúncio. Cópia externa cifrada no Google Drive (PO, D-192): pode ficar fora do Brasil, sem escolha de país, e **sem base confirmada** | LGPD art. 33; Res. 19/2024, art. 9º; [Google: quem é o controlador no Brasil](https://policies.google.com/privacy?hl=pt-BR); [Google: marcos de transferência](https://policies.google.com/privacy/frameworks?hl=pt-BR) | **Sim: R8** |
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
| R3 | **ECA Digital e autodeclaração.** Se o jogo for "equivalente" a jogo de azar, a lei pede verificação de idade sem autodeclaração, e a conta convidada nasce sem perguntar idade. Só a compra usa o sinal de idade da loja | Alta | Sinal de idade da loja também na abertura (P-568). Sem isso, risco conhecido, decisão do PO |
| R4 | **Venda de fichas apostáveis** pode ser discutida como jogo de azar (Contravenções, art. 50) | Alta | O PO decidiu lançar com a venda ligada: risco conhecido, decisão do PO (P-567). A chave do servidor desliga a venda se preciso |
| R5 | Legítimo interesse para o contato com o Google e o anúncio não personalizado não foi confirmado pela ANPD para kits de anúncio | Baixa | Pedir consentimento também no Brasil (menos receita) se a ANPD orientar diferente |
| R6 | A Política promete prazos que **o código ainda não limpa** (marcados ⏳). Publicar com o ⏳ é honesto; tirar o ⏳ sem a limpeza, não | Média | Task de limpeza (`limiar_purge_personal_data`, `03` §5.1) antes do release |
| R7 | Marca "Limiar" com conflito aberto (`busca-de-marca.md`) | Alta | P-11 |
| R8 | **Cópia de segurança no Google Drive de uma conta comum, sem base de transferência confirmada.** Explicação abaixo | Alta | Guardar a cópia num serviço com contrato de tratamento de dados e, de preferência, região no Brasil (abaixo). Sem isso, risco conhecido, decisão do PO |

### R8: por que o Google Drive comum não tem base confirmada

A Resolução CD/ANPD nº 19/2024 (art. 9º) pede **duas coisas** para mandar dados pessoais para fora: uma base do art. 7º ou 11 da LGPD **e** um dos mecanismos do art. 33. A cifra protege os dados, mas eles continuam sendo dados pessoais para nós, que temos a chave. Nas fontes oficiais consultadas em 2026-12-24, nenhum mecanismo cobre com segurança uma conta Google comum e gratuita:

| Mecanismo do art. 33 | Situação |
|---|---|
| Cláusulas-padrão (II, "b") | São um contrato entre quem envia e quem recebe. A conta comum não traz esse contrato. O Google diz que [pode incluir as cláusulas em contratos de **serviços comerciais**](https://policies.google.com/privacy/frameworks?hl=pt-BR) (Workspace, Cloud, Ads); as que a Política cita são as dos **anúncios** e não valem para o Drive |
| País com grau adequado (I) | Quem responde pela conta no Brasil é o [Google LLC](https://policies.google.com/privacy?hl=pt-BR), dos Estados Unidos, que não têm reconhecimento de adequação pela ANPD |
| Consentimento específico e destacado (VIII) | Não é pedido no app |
| Necessário para cumprir lei ou contrato (IX) | Fraco: dá para guardar a cópia no Brasil, então é difícil dizer que mandar para fora é necessário |

A mesma falta de contrato vale para os e-mails de atendimento, num Gmail comum.

**Caminhos que reduzem o risco:** (a) Google Cloud Storage em São Paulo (`southamerica-east1`), que tem [contrato de tratamento de dados](https://cloud.google.com/terms/data-processing-addendum) com as cláusulas da LGPD e é pago (o custo de um dump pequeno é baixo); (b) outro armazenamento com região no Brasil e contrato de tratamento de dados. O roteiro do remoto `crypt` (`infra/README.md`) não muda: troca-se só o remoto de baixo.

## Prazos de guarda (o PO aprova no PR)

São os mesmos da `03` §3.8.8 (M4-T33). Só **mãos**, **cópias de segurança** e **rotação de logs** já acontecem hoje.

| Dado | Prazo proposto | Motivo |
|---|---|---|
| Conta, saldo, itens, vínculo, sessões, registro de bônus | Enquanto a conta existir; **sem exclusão por falta de uso** | Fichas compradas não podem vencer (Apple 3.1.1); não há canal para avisar antes de apagar |
| Movimentações de fichas | Enquanto o jogo existir; depois da exclusão, só com o código aleatório (pseudônimo, não anônimo) | São a contabilidade (INV-02) e não se editam |
| Registro das compras | 5 anos, do 1º dia do ano seguinte | CTN arts. 173 e 195; **a confirmar** se alcança pessoa física sem CNPJ (P-542) |
| `refresh_tokens` | Até vencer (180 dias) | Antes disso detectam reuso |
| `signup_ip_hash`, `signup_net_hash` (P-78) | 8 dias do cadastro | O limite usa 24 h e a detecção, 7 dias |
| `ad_sessions` (P-114 b) | 7 dias depois de vencer | O crédito já está no ledger |
| `security_flags` de sinais | 180 dias | Revisão e reincidência |
| Ajustes manuais e revisões | Sem prazo automático na v1.0 | Explicam lançamentos |
| Marca de bônus de conta excluída | 12 meses | Impede recriar para ganhar bônus |
| Marca do aparelho nas compras de conta excluída | 180 dias | Impede recriar para escapar da suspensão por reembolsos (M4-T38) |
| `hand_history` | 30 dias, mais 30 no backup remoto | Já implementado (D-150) |
| Backups nossos | 7 dias na VPS, 30 na remota | Já implementado |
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
| 4 | **Registro comercial na Stability AI** (P-18): stability.ai/community-license | PO | aberto |
| 5 | Licença do LoRA `nerijs/pixel-art-xl`: declarada como CreativeML Open RAIL-M, permite o uso das imagens (`originalidade.md` §3) | — | feito |
| 6 | **Termos, Política e FAQ** prontos (riscos R1 a R8; sem revisão jurídica) | GD | feito (M4-T37); **PO** aprova |
| 7 | Decidir o risco R8 (cópia externa no Google Drive, P-98) e configurar o remoto (`infra/README.md`). Na hora de publicar, preencher `{{DOCUMENTO_DO_VENDEDOR}}` e `{{ENDERECO_DO_VENDEDOR}}` fora do git (P-569) | PO | aberto |
| 8 | **E-mail** (mastsoftware.contato@gmail.com) e **responsável** (Samuel Gomes, pessoa física) | PO | decidido (D-183) |
| 9 | Publicar Termos, Política, FAQ, exclusão de conta e contato nos endereços acima e colocar os links nas lojas, no app (Perfil) e na mensagem do AdMob | M4-T31 + PO | aberto |
| 10 | Preencher os questionários de classificação e os formulários de dados com `formulario-de-dados.md` | PO | aberto |
| 11 | **Consentimento** de anúncios (Google UMP): **código feito na M4-T28** (`05` §4.6). Falta o PO configurar no AdMob (Privacidade e mensagens: mensagem das leis europeias; **não** publicar a do IDFA) e provar em aparelho (P-207, P-215) | PO + Mobile | parcial (código feito) |
| 12 | Identificar os bots na mesa: **não** (D-176). O aviso de que há bots continua nos Termos, no FAQ e na ficha da loja | PO | decidido |
| 13 | **Excluir conta** no app e pela web: spec em `03` §3.8 (M4-T33), código e botão (M4-T33, M4-T34) | Backend + Mobile | aberto |
| 14 | Tela de **Licenças** no app (fontes OFL e dependências): em Perfil → Licenças (P-65) | Mobile | feito |
| 15 | **Guardas de anúncio no build de release** (M4-T30, P-196, P-209 b, P-258). Na **mesma máquina** do build: (1) `tools/check_release_defines.sh --self-test` e `tools/check_ads_formats.sh --self-test` (precisam de `python3`, `strings` e `unzip`); (2) da pasta `mobile/`, **antes** do build, `../tools/check_release_defines.sh <os mesmos argumentos do flutter build>`: exige `FLAVOR=prod`, `SERVER_URL=https://…`, sem `ACCESS_TOKEN`, e `ADMOB_REWARDED_ANDROID`/`ADMOB_REWARDED_IOS` reais, um de cada, recusando o publisher de teste `3940256099942544`. Formas de define aceitas: `--dart-define=CHAVE=valor`, `--dart-define CHAVE=valor` e `--dart-define-from-file` com **objeto JSON em UTF-8** (não `.env`); `-D`, `--dart-defines`, `--DartDefines`, `--extra-front-end-options` e `-P dart-defines=…` são recusados (`-PadmobAppId=…` é aceito). Gerar o release **só com `flutter build`**, nunca com `./gradlew` direto nem pelo Archive do Xcode: o guarda confere os argumentos do `flutter build`, e não os defines que essas duas formas usam; (3) build **sem `--obfuscate`** (com ele a guarda do binário não enxerga e falha); (4) **depois** do build, `tools/check_ads_formats.sh --binary <app.aab\|app.apk\|app.ipa> --release` (`RewardedAd` e `loadRewardedAd` visíveis no snapshot, sem formato fora do escopo e sem o ID de APP de teste no manifesto/`Info.plist`). Qualquer falha para o release; o CI já roda o `--self-test` dos dois e o `--source` de anúncios | PO (ou quem fizer o build) | roteiro pronto; falta rodar no 1º build real (P-209 c) |
| 16 | Site do desenvolvedor com `app-ads.txt` e revisão de prontidão do app no AdMob: sem isso o AdMob não serve anúncio por inteiro (`politica-das-lojas.md` §3.3, P-531) | PO | aberto |
| 17 | **Capturas de tela e imagem de destaque** (lista em `ficha-da-loja.md`). O app sai também para **iPad** (P-546): conferir o layout (task do app) e tirar as capturas de 13" no simulador do Xcode | PO + Mobile | aberto |
| 18 | **Vender fichas** (ligada no lançamento): contratos e dados de pagamento nas lojas (P-571) e dados do vendedor (P-569), obrigatórios; cadastrar os 4 produtos (`ficha-da-loja.md`). Passo a passo em `politica-das-lojas.md` §7.8 | PO | aberto |
| 19 | **Cópias automáticas da hospedagem:** elas não passam pelo nosso apagamento. Depois de restaurar uma, reaplicar a lista de exclusões, que precisa estar **fora da VPS** (`03` §3.8.6), e **nunca restaurar cópia com mais de 40 dias** (promessa da Política §10; a Hostinger não publica por quanto tempo guarda as cópias; regra no roteiro de restauração, P-541) | Backend + PO | aberto |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-24 | D-180 | M4-T37: ficha, FAQ, Termos, Política e formulário prontos, com compra de fichas e exclusão de conta; sem `[REVISÃO JURÍDICA]`; endereços do site; respostas com fonte, riscos R1 a R7 e prazos de guarda (P-529, P-523, P-528, P-64, P-78, P-206, P-525) | Game Designer & Economista |
| 2026-12-24 | D-192 | Cópia de segurança externa no Google Drive, cifrada antes de sair do servidor (decisão do PO, P-98): Política §8 e §9, formulário e risco R8 (sem base de transferência confirmada) | Game Designer & Economista |
