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

## Checklist de publicação

| # | Item | Quem | Estado |
|---|---|---|---|
| 1 | **Decidir o nome** à luz de `busca-de-marca.md`: análise de colidência com um agente de PI (INPI 942421230, 940006421; Limiar Studios); manter, ajustar ou trocar o nome (P-11) | PO (+ agente de PI) | aberto |
| 2 | Concluir a busca manual em USPTO, EUIPO/TMview e WIPO e conferir o nome direto na App Store e no Google Play no dia do envio | PO | aberto |
| 3 | Depositar a marca no INPI (classes 9 e 41, e avaliar 28 e 42), se o nome for mantido | PO (+ agente de PI) | aberto |
| 4 | **Registro comercial na Stability AI** (P-18): stability.ai/community-license | PO | aberto |
| 5 | Resolver a **licença do LoRA `nerijs/pixel-art-xl`** (não declarada no card; ver `originalidade.md` §3) | PO | aberto (nova) |
| 6 | **Revisão jurídica** de `termos.md` (todos os pontos marcados) e decisão sobre idade mínima e classificação | PO (advogado) | aberto |
| 7 | Escrever a **Política de Privacidade** (LGPD): dados coletados, base legal, retenção, AdMob/UMP, exclusão de conta, contato do encarregado. **Ainda não existe.** | PO (advogado) + Orquestrador (rascunho, se pedido) | aberto (nova) |
| 8 | Definir o **e-mail de contato** público e o **responsável** (razão social/CNPJ) e substituir os `<placeholders>` | PO | aberto |
| 9 | Publicar **Termos, Política de Privacidade e FAQ** numa **URL pública** (as lojas exigem a URL da Política; os Termos são recomendados) e colocar os links na ficha, no app (tela de Perfil/Ajustes) e no formulário de consentimento | PO | aberto |
| 10 | Preencher os questionários de classificação etária (IARC/Play, App Store) e de **segurança de dados** (Play) / **privacidade** (App Store), conforme `ficha-da-loja.md` e o rascunho de `formulario-de-dados.md` | PO | aberto (rascunho pronto, M4-T28) |
| 11 | **Consentimento** de anúncios (Google UMP): **código feito na M4-T28** (`05` §4.6; pedido personalizado só com consentimento). Falta o PO configurar no AdMob (Privacidade e mensagens: mensagem GDPR, mensagem do IDFA para o ATT) e decidir a política da LGPD (P-206); prova em aparelho na P-207 | PO + Mobile | parcial (código feito) |
| 12 | Decidir se o app identifica os bots na mesa (aviso dentro do app) e, se sim, abrir task de UI | PO + Mobile | aberto (nova) |
| 13 | Criar o **processo de exclusão de conta/dados** (LGPD e exigência das lojas) | Backend + PO | aberto (nova) |
| 14 | Tela de **Licenças** no app (fontes OFL e dependências) | Mobile | aberto (nova) |

## Sobre as pendências do STATUS

- **P-11** (busca de marca): a busca foi **executada** nesta task, mas **não pode fechar**: o resultado tem conflito a tratar (item 1) e a consulta nos registros dos EUA/UE ficou pendente (item 2). Pode virar "decisão do PO sobre o nome".
- **P-18** (registro Stability AI): continua aberta (item 4).
