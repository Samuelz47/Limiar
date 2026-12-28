# Revisão do Security: versão na produção com aprovação do PO (#324, M4-T46)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-28 · **Decisão:** D-279 · **Commit revisado:** `273efc3` (`273efc3659ff41a96ffd99047b703c1afeca03b3`)

| O quê | Resultado |
|---|---|
| #324 | **Aprovado com condições.** 0 Crítico, 0 Alto, 1 Médio, 1 Baixo, 4 Info |
| Mudança de código antes do merge | **Nenhuma** |
| Primeiro uso do `deploy-producao.sh` (M4-T47) | Só depois de P-855, P-856, P-830, P-831 e P-833, e da SEC-R320-04 (parte da P-832) |
| Montar a produção | O veto da D-268 continua |

Num uso normal, nenhum caminho põe versão no ar sem a confirmação do PO. O Médio só causa dano com alguém no teclado e a produção no ar, e ela ainda não existe. O deploy automático do staging não tem terminal, então o Médio não o alcança.

## Antes do merge

1. **CI verde no commit que entra**, com os três `ci-*-ok`. Commit novo pede CI novo e a leitura do que mudou.
2. **Ninguém mexendo na VPS na hora do merge.** Ele dispara o primeiro deploy do staging com a parte comum nova. Só retomar o trabalho lá depois de `no ar: <commit>`.
3. **Depois do deploy, só leitura:** a última linha de `/var/lib/limiar-deploy/no-ar-historico` é o commit do merge. Sem esse registro, a produção recusaria toda versão normal.

## Achados

| ID | Sev. | Achado e cenário | Correção | Quando | Pendência |
|---|---|---|---|---|---|
| SEC-R324-01 | **Médio** | **`Ctrl+C` depois da confirmação larga a api no meio da troca.** `deploy-producao.sh:53` e `deploy.sh:45` ignoram só a queda da conexão (`HUP`, `PIPE`). Na produção há sempre alguém no teclado, e o drain fica até 5 min quase parado. Provado: (a) no drain, o script morre sem reiniciar a api, que segue no ar **recusando novos assentos**, sem aviso; (b) na espera pela api nova ou no `smoke.sh`, a versão nova fica no ar **sem conferência, sem volta, sem registro e sem Telegram**. Pelo código (não executei), na tentativa seguinte a imagem guardada para a volta passa a ser essa, e não a última boa | Ignorar também `INT`, `QUIT` e `TSTP` a partir da confirmação aceita, nos dois scripts, e dizer na tela que o deploy vai até o fim. Um teste com `^C` no drain e outro no smoke | Antes da M4-T47 | P-855 |
| SEC-R324-02 | Baixo | **Uma aprovação que sobra serve depois.** O `.aprovado` só é apagado em `deploy-producao.sh:65`, após a conferência do ambiente. Se ela recusar o commit novo (linha 43), ou se o terminal cair durante o backup (linha 31), o arquivo fica. Provado: depois disso, `--continuar <commit>` à mão pôs a versão no ar **sem confirmação nova, com o CI sem nenhum verde e com outro deploy segurando a trava**. O commit é um que o PO já tinha aprovado, e a pasta precisa continuar nele. O `03` §7.1 diz que essa chamada recusa | Gravar o número do processo (`$$`) no `.aprovado` e exigir o mesmo na 2ª fase: o `exec` o mantém, e uma chamada à mão tem outro. Apagar o arquivo antes de qualquer recusa. Um teste para o arquivo que sobrou | Antes da M4-T47 | P-856 |
| SEC-R324-03 | Info | **Um check pode ficar verde sem rodar o teste que o PR quebra.** `test-deploy-producao.sh:270` procura duas frases no `infra/README.md`, que não está na lista do `ci-backend`. Um PR que mude só o README passa, e o CI seguinte da branch falha. Não abre caminho para a produção | Pôr `infra/README.md` nas duas listas, ou tirar essa conferência do teste | Sem prazo | P-857 |
| SEC-R324-04 | Info | **Na troca de destino, tudo roda, mas talvez sobre a junção com o destino antigo.** O próprio comentário do workflow admite isso. Esperar a rodada nova, como pede o `AGENTS.md` §8.3, não resolve esse caso. Não provado: depende do momento em que o GitHub refaz a junção | No `mudou`, falhar se `HEAD^1` não estiver na branch de destino atual, e aí rodar de novo | Sem prazo | P-857 |
| SEC-R324-05 | Info | **`DEPLOY_STATE_DIR` e `DEPLOY_LOG` alargam a SEC-R320-01.** Provado: com as pastas da produção no terminal, o `deploy.sh` do staging gravou o commit dele como "no ar" **na produção**, que passou a recusar a versão certa como "mais velha". No `.env` do staging, o mesmo valor também vale | Incluir as duas na P-830: descartar do terminal e recusar valor igual ao da produção | Antes da M4-T47 | P-830 |
| SEC-R324-06 | Info | **As travas são separadas.** Um deploy do staging e um da produção podem montar imagem ao mesmo tempo, na mesma VPS. A M4-T51 mede a memória só com o build do staging | Regra no README: um de cada vez. Se a M4-T51 mostrar pouca folga, uma trava comum só para a montagem | M4-T47 | — |

## O que foi pedido para olhar

**1. Versão sem confirmação ou sem conferência.** Fora a SEC-R324-02, fechado.
- Antes da confirmação, nada do commit novo é executado: ele é lido só como dado. O backup roda com o código antigo, e o código novo só entra depois da confirmação e do backup.
- As variáveis do terminal são descartadas na produção, inclusive as que trocariam o `docker` ou os prazos.
- Uma resposta colada junto com o comando é aceita. É engano, não ataque, e a documentação já diz isso.

**2. Registro do staging.** Certo. Link, pasta, arquivo especial, arquivo vazio e linha que não é commit são recusados, e nada dele é executado. Entre conferir e ler há um instante em que o arquivo poderia mudar, mas só o root escreve ali, e cada linha vai ao git como um argumento só, entre aspas. Não vira pendência.

**3. `--urgente`.** O que sobra basta. Dispensa só as duas conferências do staging. Continuam valendo: commit na `main`, não mais velho, CI verde da `main` com os mesmos arquivos, pasta sem alteração, confirmação, backup, monitor, `smoke.sh` e volta. O aviso diz que foi urgente, e a versão normal seguinte é recusada até a correção voltar à `staging`.

**4. Terminal, log, Telegram e Actions.** Nenhum segredo encontrado nas saídas.
- A P-809 está resolvida: controle, direção de texto e largura zero saem.
- Um título com bytes inválidos, que só se cria à mão, faz o script recusar em vez de mostrar. É o lado seguro.
- O token do Telegram fica fora da linha de comando.
- O log público do staging continua igual com ou sem alerta do monitor.

**5. `deploy.sh`.** O caminho do Actions mantém ordem, recusas, códigos de saída e volta. Mudam só o registro novo e a leitura das pastas no `.env`. À mão, mudam também o prazo e o filtro dos títulos. Simulei o primeiro deploy, do script antigo para o novo: subiu, saiu 0 e gravou o registro. Com o monitor alertando, também subiu, como antes.

**6. Workflows.** As listas do push e do `mudou` são iguais nos três arquivos (25, 14 e 8 caminhos). A troca de destino roda tudo. Os três `ci-*-ok` só aceitam job pulado quando o `mudou` disse que não havia o que rodar. As sobras são a SEC-R324-03 e a 04. **P-808, P-809 e P-834 podem fechar no merge.**

**7. Pendências antes do primeiro uso (M4-T47).**

| Pendência | Precisa fechar? | Por quê |
|---|---|---|
| P-830 | **Sim** | Um `.env` ou terminal errado do staging muda a produção sem passar pelo script, e pode estragar o registro dele (SEC-R324-05) |
| P-831 | **Sim** | O script não depende dela, mas um token do staging não pode valer na produção que ele põe no ar |
| P-832 | **Só a SEC-R320-04** | O script usa o monitor antes da troca. As outras partes esperam a M4-T48 |
| P-833 | **Sim** | O roteiro "Versão ruim em produção" passa pelas mensagens que ela corrige |
| P-800 | Não | É só teste no Mac |

## O CI vermelho de `5869b22`

**Os scripts saem com o código certo; o erro era do teste.** Num pseudoterminal que devolve o código do próprio comando, as recusas saíram 2, as falhas 1 e os sucessos 0. De `5869b22` a `273efc3` só mudaram os dois arquivos de teste, que passaram a gravar o código do comando em vez de confiar no do `script`. O job `deploy-script` está verde em `273efc3`.

## Prova e leitura

| Provado nesta revisão | Só lido, ou pelo CI |
|---|---|
| `test-deploy-producao.sh`: 92 de 92. `test-deploy.sh`: 120 de 120. Os dois em `273efc3` | `test-conferir-ambiente.sh`: não vale no meu Mac, falta o `sed` GNU. Verde no CI (`ambientes`), e o #324 não o altera |
| SEC-R324-01, 02 e 05, com git de verdade e docker falso | O efeito do `Ctrl+C` com o Docker de verdade: um `docker compose` em primeiro plano pode tratar o sinal e deixar o script seguir para a volta |
| Primeiro deploy do script antigo para o novo; título com bytes inválidos | Envio real ao Telegram (M4-T48) |
| Queda do terminal, num Linux: o script deixa de ver um terminal, e a 2ª fase recusaria | A VPS: esta revisão não a acessou |

Os testes rodaram num macOS com bash 5, com um substituto temporário do `script`, fora do repositório. A suíte da produção foi dividida em quatro partes, com todos os casos.

Nada foi corrigido, mergeado nem comentado no #324.
