# Revisão do Security: lote D-218

**Agente:** Security & Anti-Cheat · **Decisão:** D-224 · **Resultado:** nenhum veto e nenhum achado Crítico ou Alto. Os sete PRs estão aprovados, sem condição em aberto

O veredito vale só para o SHA da tabela. Commit depois dele pede nova conferência da diferença. A parte A (checklist do release) está em `pre-checagem-release-security-review.md`.

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #257 | Regras paradas: P-79, P-89, P-129, P-197, P-639, P-06 | **Aprovado**; a condição (SEC-R257-01) foi cumprida | `7ed763a` |
| #258 | Guarda do build com os dados do vendedor (P-655) e roteiro da idade (P-650) | **Aprovado**, CI verde; também com os textos da P-671 e da P-654 na Política e da P-693 nos Termos | `7c4d71e` |
| #259 | Backup diário respeita a trava (P-654) e destino ilegível do `crypt` (P-692) | **Aprovado**, CI verde | `3328e83` |
| #260 | Perfil de produção por padrão (P-97), `429` num lugar só (P-138), id canônico na carteira (P-87) | **Aprovado**, CI verde | `e77cfe9` |
| #261 | Lembrete da compra pendente na Apple (P-657) | **Aprovado**, CI verde | `6cbddc4` |
| #262 | Compra em dúvida: `compra creditar` e `compra liberar` (P-659) | **Aprovado**, CI verde | `a6938b8` |
| #264 | O CI abre o APK de release: anúncios, permissões e bibliotecas (P-172, P-656, P-198, P-549) | **Aprovado**, CI verde | `f7b1646` |

Primeiras leituras: #257 em `4e3f497`, #258 em `e1ca49e` e #262 em `faab379`. Os commits seguintes foram conferidos pela diferença. **Fechados neles:** SEC-R257-01, SEC-R258-01, SEC-R258-02 (o roteiro; o rótulo `CPF:` fica) e SEC-R259-01.

## Achados

| ID | Sev. | Achado | Correção pedida |
|---|---|---|---|
| SEC-R257-01 | Baixo (condição) | O `02` §8.7 diz que a suspensão de compra e a trava do comprador novo valem para o aparelho e que "isso segura o jogador comum". No Android não segura: reinstalar apaga o `deviceId`, e o convidado novo nasce sem a dívida, sem a suspensão por reembolso e com a trava zerada, **sem app adulterado**. O §7.1 novo aceita a reinstalação olhando só para o bônus | Uma frase no §7.1 e o acerto do §8.7. Nenhum número muda |
| SEC-R258-01 | Baixo | A guarda aceita `SELLER_DOCUMENT=x`, o fictício `000.000.000-00` e um endereço com `[PO]`. O site recusa isso no formato (`site/marcadores.json`), então o app pode sair com dado que o site barraria | Usar os mesmos formatos do site, sem imprimir o valor |
| SEC-R258-02 | Info | No roteiro, "`NENHUMA conta`: foi excluída" também aparece com a conta presa em `deleting` (o alerta 4732 cobre). E a tela de compra escreve `CPF:` mesmo se o documento for CNPJ | Uma frase no roteiro; o rótulo só importa se o PO usar CNPJ |
| SEC-R258-03 (P-669) | Info | `originalidade.md` manda ver o `ads-mobile-sdk` na lista resolvida do #264, mas ele não está lá, porque não vai no build. E o link para a lista só funciona depois do #264 | Dizer que ele não vai no build; #264 entra antes do #258 |
| SEC-R259-01 | Baixo | Banco ainda sem a migração da trava: o backup recusa e manda migrar. Quem já fez `git pull` fica sem como tirar a cópia **antes** da migração, que é quando ela mais vale. Hoje só o staging está nesse caso | No `infra/README.md`: backup antes do `git pull` |
| SEC-R259-02 | Info | Banco sem nenhuma conta, com cópias antigas guardadas: o backup avisa no log, mas manda **sucesso** ao monitor. A lista de exclusões, no mesmo caso, falha e avisa | Igualar, se mexerem de novo no script |

| SEC-R260-01 (P-694) | Baixo | O padrão novo só liga com o ambiente escrito exatamente `Production`. Fora do compose, um nome errado (`Prod`) sobe sem o perfil, sem a trava de restauração e **sem aviso**. Os blocos de anúncio, no mesmo caso, falham fechado | Ligar por padrão em tudo que não seja `Development` nem `Staging` |
| SEC-R262-01 (P-695) | Baixo | Nada no servidor diz qual conta apresentou a compra em dúvida, e esse é o melhor sinal de quem pagou: só o aparelho que comprou tem o número da transação. O roteiro usa o recibo, que pode vazar num print | Gravar a conta que pediu a conferência e mostrá-la no `compra achar`. Até lá, o roteiro basta |
| SEC-R262-02 (P-695) | Info | Se a Apple já devolveu **parte** do dinheiro, o `creditar` dá o pacote inteiro sem avisar; o alerta 4810 só sai na consulta seguinte. Também não mostra que a conta está com compra suspensa ou com dívida | Mostrar na tela do ensaio |

## Respostas pedidas

- **P-89 (bônus ao reinstalar):** reavaliei agora que há compra, e o voto **continua: aceitar na v1.0**. O bônus vale cerca de R$ 1,96 pelo preço do menor pacote, com teto de 3 contas por IP por dia, e não se soma numa conta só sem repasse, que o `04` A5 vigia. O que mudou de peso não é o bônus: é a SEC-R257-01.
- **P-79, P-129, P-197, P-639:** os textos batem com o código. Os do LED-05 e do B4 entraram no `docs/04`.
- **P-666** (conta que sabemos ser de menor): **Médio**. Os Termos §3 prometem encerrar a conta, e hoje o próprio menor pode cancelar a exclusão no app, quantas vezes quiser. Recomendei corrigir antes do release, aceitando a idade como motivo de suspensão. **O PO aceitou o risco em 2026-12-26 (D-226)**, decisão repassada pelo Orquestrador; deixa de ser condição do release. Resta o roteiro de atendimento, que manda conferir na data e agendar de novo.
- **P-668** (bloqueado pela idade não vê a exclusão agendada): **Baixo**, não bloqueia. Pedido sem o código só vence em 7 ou 30 dias, mas a conta bloqueada não é usada, então ele também não cai sozinho. O cuidado do roteiro basta na v1.0.
- **P-654, bucket apaga aos 29 dias:** limite aceito. O script falha e avisa todo dia nesse período.
- **P-654, cópias locais além de 7 dias com o banco preso:** aceito, desde que o limite esteja escrito no `03` §5.3 (vai no PR da P-659; confiro lá), porque o `03` §3.8.6 promete até 7 dias.

- **P-97, desligar a chave desliga também a trava:** aceito. Só acontece com `false` explícito, deixa aviso a cada partida, e o compose não lê essa chave do `.env`.
- **P-87, crédito com id em outro formato:** não achei caminho que perca ficha em silêncio. Boot, compra, vídeo e login creditam pelo uuid. A exceção nova na devolução de escrow órfão não derruba nem trava nada: o dono vem do banco, sempre canônico, e o Matchmaker já trata a falha por conta.
- **P-692, regra atual mantida:** com a lista já reaplicada, destino ilegível só avisa, e `parada --sem-conferir` dispensa a comparação. Confirmo as duas.
- **P-657, texto da Política §4.6 (P-671):** confere com o código. "Por até 24 horas" vale para o aviso; o registro sai na abertura seguinte, e a frase já diz isso.
- **P-659:**
  - **Função e trigger:** só o `limiar_app` executa a função, com `search_path` fixo, e ele continua sem poder escrever `user_id`. Uma api comprometida não ganha nada que já não tivesse com o `UPDATE` da carteira.
  - **De quem é a compra:** o roteiro basta para a v1.0, com a SEC-R262-01 como melhoria.
  - **180 dias depois da exclusão:** aceito. Exige o recibo, e a decisão é do PO.
  - **Travas 6 a 8 não reavaliadas:** aceito, pela mesma regra de sempre: o que foi pago é entregue.
  - **`liberar` e depois `creditar`:** credita uma vez. O inverso é recusado. Uma compra liberada e já finalizada no aparelho ainda pode ser creditada.

- **P-172, P-198 e P-549 (#264):**
  - **Falha de verdade?** Sim. Sem snapshot sai 2, também no CI; ofuscado é recusado (teste que já existia, `SEC_R135_02`); permissão a mais ou a menos e biblioteca fora do inventário reprovam. A lista bate com a §5 do formulário.
  - **`WAKE_LOCK` e `FOREGROUND_SERVICE` (P-676):** manter. São permissões normais, sem aviso ao jogador nem dado novo, e tirá-las arrisca quebrar o kit de anúncios.
  - **O que o workflow executa:** nada novo de fora. O passo usa scripts do repositório, o `aapt2` do runner e o Gradle que já compilava; o token segue só de leitura, e o texto de licença novo é baixado com SHA-256 fixo.

- **P-693 (SEC-PRE-04), exceções nos Termos §5:** fechada em `7c4d71e`. As cinco exceções do texto cobrem todas as recusas de compra paga do `03` §3.9.6, e o que ele promete na App Store é o que o `compra creditar` do #262 faz.

## O que foi conferido

- **#258:** 15 tentativas de fazer a guarda mostrar o CPF ou o endereço (JSON quebrado, número no lugar de texto, repetido, `-D`, `-P`, caminho inexistente): nenhuma mostrou. A regra combina com o `seller_info.dart`, inclusive com espaço fora do ASCII. Comandos e prazos do roteiro conferidos contra os SQL e os textos públicos.
- **#259:** rodado com PostgreSQL 17, a migração real e um `crypt` real: sem migração, sem contas, marca de 61 min, sem marca, aberta e banco parado. Só "aberta" e "sem contas" geraram cópia, e só "aberta" apagou a vencida. Cinco mutações nas travas, todas pegas. A sonda da SEC-PRE-02 agora é recusada.

- **#260:** 594 testes das áreas mexidas e três mutações, todas pegas.
- **#261:** 211 testes de compra, idade e loja e quatro mutações (conta misturada, exclusão que não apaga, prazo, dono da pendência), todas pegas. O lembrete não credita, não finaliza e não prende o pacote.
- **#262:** 319 testes de compra, papéis, exclusão e esquema. Corrida própria de 40 rodadas com 15 operações juntas (creditar em duas contas, liberar, app, reembolso da loja, desfeito, reembolso nosso e login): no máximo 1 crédito, carteira igual ao ledger, nenhum deadlock. Cinco mutações: quatro pegas; a quinta, deixar a função aberta a todos, é barrada pelo `grants.sql`.
- **#264:** log do job `android-apk` lido: 3 snapshots conferidos, o APK de controle sem snapshot recusado, 11 permissões e 142 dependências iguais às listas. Sete manifestos montados por mim: permissão nova, também em `uses-permission-sdk-23`, localização mesmo se escrita na lista, e cobrança ausente são recusadas. O workflow segue só com leitura e sem publicar o APK.
- **Os sete PRs juntos**, com este: sem conflito de texto. O backend combinado passou em 1.777 testes, 0 falhas; o `Limiar.Engine.Tests` ficou de fora, porque nenhum PR toca o motor. O app combinado não foi rodado: cada PR do app passou no próprio CI.
- **Entre PRs:** o #260 faria falhar os testes novos deste PR, que sobem em `Production` com o superusuário. Já corrigido aqui, e vale antes e depois do merge dele.

## Não provado

- Nenhuma compra real, aparelho ou loja: P-621.
- O #264 confere um APK com IDs fictícios. O build oficial ainda precisa da própria saída da guarda (P-172, P-207), e o iOS inteiro fica fora.
- O bucket real, com a credencial que não apaga: P-98.
- Limite que resta na P-692: se a **pasta de baixo** do `crypt` for digitada errada, o destino aparece vazio de verdade, e isso não se distingue de "nunca houve backup".
