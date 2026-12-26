# Revisão do Security: lote D-218

**Agente:** Security & Anti-Cheat · **Decisão:** D-224 · **Em andamento:** faltam #260, #261 e #262

O veredito vale só para o SHA da tabela. Commit depois dele pede nova conferência da diferença. A parte A (checklist do release) está em `pre-checagem-release-security-review.md`.

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #257 | Regras paradas: P-79, P-89, P-129, P-197, P-639, P-06 | **Aprovado com condição** (SEC-R257-01) | `4e3f497` |
| #258 | Guarda do build com os dados do vendedor (P-655) e roteiro da idade (P-650) | **Aprovado**, sem condição | `e1ca49e` |
| #259 | Backup diário respeita a trava (P-654) e destino ilegível do `crypt` (P-692) | **Aprovado**, com o CI verde nesse SHA | `3328e83` |

## Achados

| ID | Sev. | Achado | Correção pedida |
|---|---|---|---|
| SEC-R257-01 | Baixo (condição) | O `02` §8.7 diz que a suspensão de compra e a trava do comprador novo valem para o aparelho e que "isso segura o jogador comum". No Android não segura: reinstalar apaga o `deviceId`, e o convidado novo nasce sem a dívida, sem a suspensão por reembolso e com a trava zerada, **sem app adulterado**. O §7.1 novo aceita a reinstalação olhando só para o bônus | Uma frase no §7.1 e o acerto do §8.7. Nenhum número muda |
| SEC-R258-01 | Baixo | A guarda aceita `SELLER_DOCUMENT=x`, o fictício `000.000.000-00` e um endereço com `[PO]`. O site recusa isso no formato (`site/marcadores.json`), então o app pode sair com dado que o site barraria | Usar os mesmos formatos do site, sem imprimir o valor |
| SEC-R258-02 | Info | No roteiro, "`NENHUMA conta`: foi excluída" também aparece com a conta presa em `deleting` (o alerta 4732 cobre). E a tela de compra escreve `CPF:` mesmo se o documento for CNPJ | Uma frase no roteiro; o rótulo só importa se o PO usar CNPJ |
| SEC-R259-01 | Baixo | Banco ainda sem a migração da trava: o backup recusa e manda migrar. Quem já fez `git pull` fica sem como tirar a cópia **antes** da migração, que é quando ela mais vale. Hoje só o staging está nesse caso | No `infra/README.md`: backup antes do `git pull` |
| SEC-R259-02 | Info | Banco sem nenhuma conta, com cópias antigas guardadas: o backup avisa no log, mas manda **sucesso** ao monitor. A lista de exclusões, no mesmo caso, falha e avisa | Igualar, se mexerem de novo no script |

## Respostas pedidas

- **P-89 (bônus ao reinstalar):** reavaliei agora que há compra, e o voto **continua: aceitar na v1.0**. O bônus vale cerca de R$ 1,96 pelo preço do menor pacote, com teto de 3 contas por IP por dia, e não se soma numa conta só sem repasse, que o `04` A5 vigia. O que mudou de peso não é o bônus: é a SEC-R257-01.
- **P-79, P-129, P-197, P-639:** os textos batem com o código. Os do LED-05 e do B4 entraram no `docs/04`.
- **P-666** (conta que sabemos ser de menor): **Médio**. Não é veto, mas é condição do release: os Termos §3 e a Política §2 prometem encerrar a conta, e hoje o próprio menor pode cancelar a exclusão no app, quantas vezes quiser. Saída barata: aceitar a idade como motivo no `conta-suspender.sql`. A conta suspensa não abre o app, não cancela e segue até a data. O preço é o perfil da loja ficar bloqueado por até 12 meses, inclusive se a pessoa fizer 18. Sem isso, o PO precisa aceitar o risco por escrito.
- **P-668** (bloqueado pela idade não vê a exclusão agendada): **Baixo**, não bloqueia. Pedido sem o código só vence em 7 ou 30 dias, mas a conta bloqueada não é usada, então ele também não cai sozinho. O cuidado do roteiro basta na v1.0.
- **P-654, bucket apaga aos 29 dias:** limite aceito. O script falha e avisa todo dia nesse período.
- **P-654, cópias locais além de 7 dias com o banco preso:** aceito, desde que o limite esteja escrito no `03` §5.3 (vai no PR da P-659; confiro lá), porque o `03` §3.8.6 promete até 7 dias.

## O que foi conferido

- **#258:** 15 tentativas de fazer a guarda mostrar o CPF ou o endereço (JSON quebrado, número no lugar de texto, repetido, `-D`, `-P`, caminho inexistente): nenhuma mostrou. A regra combina com o `seller_info.dart`, inclusive com espaço fora do ASCII. Comandos e prazos do roteiro conferidos contra os SQL e os textos públicos.
- **#259:** rodado com PostgreSQL 17, a migração real e um `crypt` real: sem migração, sem contas, marca de 61 min, sem marca, aberta e banco parado. Só "aberta" e "sem contas" geraram cópia, e só "aberta" apagou a vencida. Cinco mutações nas travas, todas pegas. A sonda da SEC-PRE-02 agora é recusada.

## Não provado

- O bucket real, com a credencial que não apaga: P-98.
- Limite que resta na P-692: se a **pasta de baixo** do `crypt` for digitada errada, o destino aparece vazio de verdade, e isso não se distingue de "nunca houve backup".
