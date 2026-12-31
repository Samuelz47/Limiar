# S1-T3: revisão do Security do servidor social e do push

**Data:** 2026-12-31 · **Agente:** Security & Anti-Cheat, sessão independente (Claude · Opus 5.6 · high) · **Base:** S1-T1 em `1b37617`, S1-T11 em `520ba74`, contrato do #355. Resumo feito pelo Orquestrador.

| Parte | Veredito |
|---|---|
| S1-T1, nick e amizades | **Aprovado com correções**: nada bloqueia o PR; 40 a 43 bloqueiam ligar |
| S1-T11, envio de push | **Aprovado com correções**: nada bloqueia o PR; 45 a 47 bloqueiam ligar |
| Contrato `03` §3.11 | **Aprovado com correções**: 48 a 51 antes do código da S1-T12 |

Nenhum Crítico ou Alto. **O veto a fichas na mesa privada (C1 a C12) continua.**

| ID | Nível | Achado | Tratamento |
|---|---|---|---|
| SEC-S1-40 | Médio | Nick deixava passar "LimiarSuporte" e ofensas comuns | regra em §3.10.2; código na S1-T1; a lista final espera Game Designer e PO |
| SEC-S1-41 | Baixo | Pedido a conta suspensa deixava item que denuncia a situação | código na S1-T1 |
| SEC-S1-42 | Baixo | Voltar a nick nulo escondia o nick denunciado | §3.10.4; código na S1-T1 |
| SEC-S1-43 | Baixo | Pedir e cancelar em ciclo fazia o histórico crescer | §3.10.5; código na S1-T1 |
| SEC-S1-44 | Baixo | Código novo não reabre pedido descartado (funcional) | S1-T1, se couber sem diferença visível |
| SEC-S1-45 | Baixo | Um provedor de push com problema parava o outro | §3.11.3; código na S1-T11 |
| SEC-S1-46 | Baixo | Falha de configuração do push ficava invisível | §3.11.3; código na S1-T11 e S1-T14 |
| SEC-S1-47 | Baixo | `INVALID_ARGUMENT` do FCM podia apagar token bom | código na S1-T11 |
| SEC-S1-48 | Médio | A sala junta quem não se conhece e quem se bloqueou | §3.11.2; amigo de amigo é decisão do PO |
| SEC-S1-49 | Médio | Cancelamento e limites só em memória não se sustentam | §3.11.2 |
| SEC-S1-50 | Médio | Registro de aparelho sem teto, ambiente nem dono | §3.11.2 e §3.11.3 |
| SEC-S1-51 | Baixo | Chave, respostas, troca de anfitrião, silêncio e taxa sem definição | §3.11.1 e §3.11.2 |

**Provas:** 102 testes sociais, de papéis do banco e de taxa, 94 de esquema e 37 de push verdes, mais 10 casos de prova temporários.

**Não verificado:** envio real a Apple e Google; tempo de resposta por medição; migração sobre cópia de dados reais; roteiro de restauração com dados sociais; app, site, Política de Privacidade e formulários; S1-T1 e S1-T11 juntas; a suíte inteira.

## Confirmação (mesmo revisor, 2026-12-31)

- **SEC-S1-40 a 47: fechados** no código (S1-T1 em `4fb521c`, S1-T11 em `daa5ad5`). **48 a 51: fechados** no contrato.
- **Sala por link (D-317), sem fichas:** risco aceitável com 52 e 53 corrigidos e a moderação (S1-T10) no ar antes de ligar. Sobram nick ofensivo diante de estranhos, link publicado e bloqueio deduzido por quem compara o link com outra pessoa.
- **O veto a fichas continua**, com o C10 refeito em `03` §3.10.8.

| ID | Nível | Achado | Tratamento |
|---|---|---|---|
| SEC-S1-52 | Médio | Quem ofendia e saía da sala escapava de bloqueio e denúncia | §3.11.2: `memberId` vale 30 dias, no banco; código na S1-T12 |
| SEC-S1-53 | Baixo | Regras do link que faltavam: aviso a quem bloqueou, `404` igual, status relido, log | §3.11.2; código na S1-T12 |
