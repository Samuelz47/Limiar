# Atendimento: quem contesta a idade por e-mail

Roteiro do operador (o PO) para mensagens sobre a tela `Só para maiores de 18 anos` (P-650, SEC-R250-01). Não é documento público.

Regras por trás: `docs/02` §8.3 e §8.6, `docs/03` §3.8.6, `docs/05` §4.9, Termos §3 e §5.1, Política §2 e §11.

## 1. Regras fixas

- **Nunca peça nem guarde documento** (RG, CPF, certidão, foto, selfie, cartão). Documento não muda nada: o jogo só lê o que a loja informa. Se vier um anexo assim, apague a mensagem, esvazie a lixeira e responda sem citar o conteúdo. Se ela trouxer um pedido, atenda o pedido.
- **Não prometa liberar o jogo.** Não existe comando, ajuste no servidor nem exceção que libere. Só a loja muda a idade.
- **Não ensine a contornar o bloqueio** (negar o compartilhamento da idade, trocar de conta da loja, limpar dados).
- **Não diga se uma conta existe.**
- **Prazo:** primeira resposta em até 5 dias. Pedido sobre dados pessoais: até 15 dias.
- **E-mail:** guarda de 12 meses depois de resolvido; 5 anos se ligado a uma compra. Não copie o e-mail para o banco nem para o repositório.

## 2. O que o sistema faz hoje

| Situação | O que acontece |
|---|---|
| A loja informa menor de 18 | O app não abre. O aviso não vai ao servidor, a conta **não** é apagada nem suspensa |
| Havia conta salva no aparelho | A tela mostra o `Código da conta`, com `COPIAR CÓDIGO` |
| A idade é corrigida na loja | `CONFERIR DE NOVO` (ou abrir o app de novo) libera, e a conta volta como estava |
| A loja não informa a idade | O jogo abre, sem compra de fichas |

## 3. Idade errada

Explique:

1. A informação vem da conta Google ou Apple do aparelho. O Limiar não pergunta nem altera a idade.
2. Corrija na própria conta da loja. No iPhone ou iPad: `Ajustes > seu nome > Informações Pessoais > Faixa etária para Apps` (nome ainda a conferir em aparelho, P-598). A Apple guarda a resposta, então quem fez 18 pode precisar atualizá-la ali.
3. Depois, abra o Limiar e toque em `CONFERIR DE NOVO`.
4. Se a loja continuar informando menor de 18, o assunto é com o suporte do Google ou da Apple.

Nada se perde por causa do bloqueio: a conta, as fichas e os itens continuam lá.

## 4. Antes de excluir: reembolso

**Pergunte pelo reembolso antes de agendar a exclusão.** Depois que a conta é excluída, o comando de reembolso recusa (`a compra não tem mais conta`).

- **Google Play:** até 48 horas depois da compra, o caminho mais rápido é o próprio Google.
- **App Store:** o pedido é à Apple, em `reportaproblem.apple.com`. Se ela negar um pedido feito nos 7 dias, devolvemos por outro meio.
- **Pedido a nós:** peça o número do recibo da loja. Comandos em `infra/README.md`, "Compra de fichas": `lc achar`, `lc reembolso iniciar`, devolver o dinheiro, `lc reembolso concluir`. Sempre `iniciar` **antes** de devolver.
- Se precisar de Pix, peça uma **chave aleatória**, de e-mail ou de telefone, nunca a de CPF.
- **A regra é a de sempre** (Termos §5.1): até 7 dias, devolve; depois, só com as fichas do pacote não gastas. O comando recusa o resto, também quando o comprador é menor. Com o jogador ainda em mesa, ele também recusa: tente de novo mais tarde.
- **Menor que comprou, fora da regra:** não prometa nem negue na hora. A decisão é do PO, caso a caso (pendência P-667).

## 5. Exclusão da conta

A pessoa bloqueada não alcança o botão do app: a exclusão é a do pedido pelo site (`docs/03` §3.8.6).

1. **Achar a conta:** pelo código da conta, ou pelo nome no jogo mais **dois** fatos que a mesa não mostra (mês do cadastro, tema de mesa comprado, número do recibo, loja em que a conta está salva). Comandos na VPS, com o `lim` de `ajuste-manual-de-fichas.md` §1:
   ```bash
   lim conta-excluir-achar.sql -v conta=<uuid>
   lim conta-excluir-achar.sql -v nome=<nome> -v mes=<AAAA-MM> -v loja=<google|apple|nenhuma>
   ```
2. **Agendar** (ensaio primeiro; grava com `-v confirmar=SIM`):
   ```bash
   lim conta-excluir-agendar.sql -v conta=<uuid> -v prova=<codigo|tema|recibo|mes-e-loja>
   ```
   A espera é de **7 dias** com código, tema ou recibo, e **30 dias** só com mês e loja.
3. **Passada a data**, rode o `achar` de novo. `NENHUMA conta`: foi excluída, ou está presa no meio da exclusão (`deleting` há mais de 24 h gera o alerta 4732). Conta `active` sem data agendada: o pedido foi cancelado no app, ou caiu por uso (pedido sem o código).

**Cuidado:** a conta bloqueada pela idade não mostra o aviso "Pediram a exclusão desta conta". Se o pedido foi de outra pessoa, o dono não tem como cancelar no app, só por e-mail (§6). Sem o código, confira bem os dois fatos antes de agendar.

**Quando sabemos que a conta é de um menor** (ele ou o responsável diz): os Termos §3 mandam encerrar e apagar. Faça o caminho acima. **Não há exclusão na hora nem suspensão por idade**, e até a data a conta continua funcionando num aparelho sem sinal de idade, inclusive com o botão `CANCELAR A EXCLUSÃO`. Por isso o passo 3 é obrigatório: se foi cancelado, agende de novo (risco aceito pelo PO na v1.0, D-226).

## 6. Desfazer uma exclusão agendada

Vale só para o pedido feito pelo site e **antes da data**. Exclusão feita no app, ou já vencida, não tem volta.

1. Ache a conta do mesmo jeito do §5.1. Sem achar uma única conta, não faça nada.
2. **Não desfaça** se você sabe que a conta é de menor.
3. Ensaio e gravação:
   ```bash
   lim conta-excluir-agendar.sql -v conta=<uuid> -v desfazer=SIM
   lim conta-excluir-agendar.sql -v conta=<uuid> -v desfazer=SIM -v confirmar=SIM
   ```

## 7. Respostas prontas

### Idade errada (a principal)

> Olá!
>
> O Limiar é só para maiores de 18 anos. A cada abertura, o app pergunta à loja do seu celular a sua faixa de idade. A loja informou que quem usa essa conta tem menos de 18 anos, por isso o jogo não abre.
>
> Só a loja pode mudar essa informação. Nós não conseguimos liberar o jogo daqui.
>
> Se a idade estiver errada, corrija na sua conta Google ou Apple. No iPhone ou iPad: Ajustes > seu nome > Informações Pessoais > Faixa etária para Apps. Depois, abra o Limiar e toque em CONFERIR DE NOVO. Sua conta, suas fichas e seus itens continuam lá.
>
> Se você comprou fichas e quer reembolso, avise **antes** de pedir a exclusão da conta e mande o número do recibo da loja.
>
> Se quiser excluir a conta, mande o código que aparece na tela do bloqueio. A exclusão não tem volta depois de feita.
>
> **Não envie documentos.** Não precisamos deles e não vamos guardá-los.
>
> Abraço,
> Limiar (Mast Studio)

### Pedido de exclusão (a mesma, ache ou não a conta)

> Recebemos o pedido. Se os dados baterem, a exclusão sai em até 30 dias. Se quiser, mande o código da conta ou mais dados. Enquanto isso, você pode escrever para desistir. Não envie documentos.

### Desistência da exclusão

> Recebemos o seu pedido para manter a conta. Se os dados baterem com uma exclusão ainda agendada, ela será cancelada. Uma exclusão já concluída não tem volta. Não envie documentos.

## 8. Vínculo com o perfil da loja e acesso à conta (`docs/02` §7.2, P-639)

Vale para **qualquer** mensagem, não só as de idade. O atendimento **nunca**:

- desfaz, move nem cria vínculo com perfil da loja (Google Play Games ou Game Center), nem à mão no banco;
- entrega o acesso de uma conta a quem escreve;
- passa fichas ou itens de uma conta para outra.

Um e-mail não prova quem é o dono. Quem salvou no perfil errado continua usando a conta no próprio aparelho, e o dono daquele perfil também consegue abri-la. A única saída é a própria pessoa usar `Perfil → Excluir conta` no app, o que apaga fichas e itens. Quem tem compra pede o reembolso **antes** (§4). A conta nova no mesmo aparelho ou perfil nasce sem o bônus de boas-vindas por 12 meses.

> Olá! Não conseguimos desfazer nem mudar o vínculo da conta com o perfil da loja, nem passar fichas ou itens para outra conta. Isso protege todos os jogadores, porque um e-mail não prova quem é o dono. A única saída é excluir a conta no app, em Perfil → Excluir conta: isso apaga as fichas e os itens e não tem volta. Se você comprou fichas e quer reembolso, peça **antes** de excluir.
