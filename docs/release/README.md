# docs/release: o que falta para publicar

Pacote da M4-T17 (marca, originalidade, ficha da loja, Termos e FAQ). Tudo é **rascunho**: publicar num site e enviar às lojas é ação do **PO**.

| Arquivo | O que é |
|---|---|
| `busca-de-marca.md` | Busca do nome "Limiar" (INPI feito por ferramenta; USPTO/EUIPO/WIPO com roteiro manual; lojas). **Conclui: há conflito a tratar.** |
| `originalidade.md` | Varredura de termos de terceiros e licenças dos assets. |
| `ficha-da-loja.md` | Nome, subtítulo, descrições, palavras-chave, classificação etária, segurança de dados. |
| `termos.md` | Termos de Uso (rascunho). |
| `faq.md` | Perguntas frequentes. |
| `formulario-de-dados.md` | Rascunho do formulário de dados das lojas (Data safety / App Privacy) citando o SDK do AdMob e as permissões do manifesto (M4-T28, D-096). |
| `politica-de-privacidade.md` | Política de Privacidade (rascunho não publicado, com os pontos em aberto no começo; D-172). |
| `ajuste-manual-de-fichas.md` | Roteiro do operador para ajuste manual de fichas (P-152, P-156). |
| `politica-das-lojas.md` | Pesquisa das políticas do AdMob, Google Play e App Store (P-171). |

## Checklist de publicação

| # | Item | Quem | Estado |
|---|---|---|---|
| 1 | **Decidir o nome** à luz de `busca-de-marca.md`: análise de colidência com um agente de PI (INPI 942421230, 940006421; Limiar Studios); manter, ajustar ou trocar o nome (P-11) | PO (+ agente de PI) | aberto |
| 2 | Concluir a busca manual em USPTO, EUIPO/TMview e WIPO e conferir o nome direto na App Store e no Google Play no dia do envio | PO | aberto |
| 3 | Depositar a marca no INPI (classes 9 e 41, e avaliar 28 e 42), se o nome for mantido | PO (+ agente de PI) | aberto |
| 4 | **Registro comercial na Stability AI** (P-18): stability.ai/community-license | PO | aberto |
| 5 | Resolver a **licença do LoRA `nerijs/pixel-art-xl`** (não declarada no card; ver `originalidade.md` §3) | PO | aberto (nova) |
| 6 | **Revisão jurídica** de `termos.md` (todos os pontos marcados) e decisão sobre idade mínima e classificação | PO (advogado) | aberto |
| 7 | Revisar e completar a **Política de Privacidade** (LGPD): o rascunho está em `politica-de-privacidade.md`; faltam controlador, encarregado, contato, bases legais, idade, prazos, direitos, provedores e o processo de exclusão (lista no começo do arquivo) | PO (advogado) | rascunho pronto (D-172); revisão aberta |
| 8 | Definir o **e-mail de contato** público e o **responsável** (razão social/CNPJ) e substituir os `<placeholders>` | PO | aberto |
| 9 | Publicar **Termos, Política de Privacidade e FAQ** numa **URL pública** (as lojas exigem a URL da Política; os Termos são recomendados) e colocar os links na ficha, no app (tela de Perfil/Ajustes) e no formulário de consentimento | PO | aberto |
| 10 | Preencher os questionários de classificação etária (IARC/Play, App Store) e de **segurança de dados** (Play) / **privacidade** (App Store), conforme `ficha-da-loja.md` e o rascunho de `formulario-de-dados.md` | PO | aberto (rascunho pronto, M4-T28) |
| 11 | **Consentimento** de anúncios (Google UMP): **código feito na M4-T28** (`05` §4.6; o app só deixa de marcar `npa` depois de o jogador responder ao formulário, e a personalização segue a escolha gravada pelo UMP, D-104; o Perfil também contata o Google: ao abrir, para atualizar as informações de consentimento (D-110; vale 24 h, D-118), e quando o jogador toca em `Privacidade dos anúncios`, o que abre o formulário do Google). Falta o PO configurar no AdMob (Privacidade e mensagens: mensagem GDPR, mensagem do IDFA para o ATT) e decidir a política da LGPD (P-206); prova em aparelho na P-207 e na P-215 | PO + Mobile | parcial (código feito) |
| 12 | Decidir se o app identifica os bots na mesa (aviso dentro do app) e, se sim, abrir task de UI | PO + Mobile | aberto (nova) |
| 13 | Criar o **processo de exclusão de conta/dados** (LGPD e exigência das lojas). Hoje não há rota, e o registro de fichas (`chip_ledger`) não permite apagar linhas (`politica-de-privacidade.md` §11) | Backend + PO | aberto |
| 14 | Tela de **Licenças** no app (fontes OFL e dependências): em Perfil → Licenças (P-65) | Mobile | feito |
| 15 | **Guardas de anúncio no build de release** (M4-T30, P-196, P-209 b, P-258). Na **mesma máquina** do build: (1) `tools/check_release_defines.sh --self-test` e `tools/check_ads_formats.sh --self-test` (precisam de `python3`, `strings` e `unzip`); (2) da pasta `mobile/`, **antes** do build, `../tools/check_release_defines.sh <os mesmos argumentos do flutter build>`: exige `FLAVOR=prod`, `SERVER_URL=https://…`, sem `ACCESS_TOKEN`, e `ADMOB_REWARDED_ANDROID`/`ADMOB_REWARDED_IOS` reais, um de cada, recusando o publisher de teste `3940256099942544`. Formas de define aceitas: `--dart-define=CHAVE=valor`, `--dart-define CHAVE=valor` e `--dart-define-from-file` com **objeto JSON em UTF-8** (não `.env`); `-D`, `--dart-defines`, `--DartDefines`, `--extra-front-end-options` e `-P dart-defines=…` são recusados (`-PadmobAppId=…` é aceito). Gerar o release **só com `flutter build`**, nunca com `./gradlew` direto nem pelo Archive do Xcode: o guarda confere os argumentos do `flutter build`, e não os defines que essas duas formas usam; (3) build **sem `--obfuscate`** (com ele a guarda do binário não enxerga e falha); (4) **depois** do build, `tools/check_ads_formats.sh --binary <app.aab\|app.apk\|app.ipa> --release` (`RewardedAd` e `loadRewardedAd` visíveis no snapshot, sem formato fora do escopo e sem o ID de APP de teste no manifesto/`Info.plist`). Qualquer falha para o release; o CI já roda o `--self-test` dos dois e o `--source` de anúncios | PO (ou quem fizer o build) | roteiro pronto; falta rodar no 1º build real (P-209 c) |
| 16 | Site do desenvolvedor com `app-ads.txt` e revisão de prontidão do app no AdMob: sem isso o AdMob não serve anúncio por inteiro (`politica-das-lojas.md` §3.3, P-531) | PO | aberto |

## Sobre as pendências do STATUS

- **P-11** (busca de marca): a busca foi **executada** nesta task, mas **não pode fechar**: o resultado tem conflito a tratar (item 1) e a consulta nos registros dos EUA/UE ficou pendente (item 2). Pode virar "decisão do PO sobre o nome".
- **P-18** (registro Stability AI): continua aberta (item 4).
