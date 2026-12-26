# Revisão do Security: spec da M4-T43, idade na abertura (#250)

**Data:** 2026-12-25 · **Commit revisto:** `4b3eed5` · **Veredito:** aprovado com condições, sem veto. Nenhum achado Crítico ou Alto. As condições (01 e 02) e os demais achados foram corrigidos no mesmo PR; as correções não passaram por segunda revisão.

Os riscos que o PO já aceitou (`docs/release/politica-das-lojas.md` §7.4.4) não foram reabertos.

| ID | Sev. | Achado | Correção |
|---|---|---|---|
| SEC-R250-01 | Médio | A contestação por e-mail não libera o app, mas os textos davam a entender que sim | `05` §4.9.2, Política §2 e §6, Termos §3 e FAQ dizem que só a loja muda a idade, e o que o atendimento faz. Falta um roteiro de atendimento (pendência) |
| SEC-R250-02 | Médio | O MOB-08 não era provável: a regra fica em Kotlin e Swift, fora do `flutter test` | MOB-08 nativo nas duas linguagens; no A6, a saída do Xcode anexada |
| SEC-R250-03 | Baixo | Faltava regra para renovação de conta e vídeo em voo quando chega `minor` | `05` §4.9.1, `04` A4 (d) e MOB-11 |
| SEC-R250-04 | Baixo | Dois pedidos juntos: um `adult` velho podia desfazer um `minor` novo | Um pedido por vez (`05` §4.9.1), MOB-11 |
| SEC-R250-05 | Baixo | O texto do iOS 27.1 podia levar o código a descartar sinal do iOS 26 | `05` §4.9.4 |
| SEC-R250-06 | Baixo | Tabela da Apple sem os cortes de regiões reguladas; faltava o caminho dos Ajustes | `05` §4.9.2 e §4.9.3 |
| SEC-R250-07 | Baixo | "Sem débito nem crédito" ignorava o que já corre no servidor | `02` §8.3 |
| SEC-R250-08 | Baixo | O kit do Play Games liga também com o jogo bloqueado | Política §4.4, formulário e `04` A4 (b) |
| SEC-R250-09 | Baixo | "Abertura" mal definida | `05` §4.9 |
| SEC-R250-10 a 15 | Info | `hub.start()` fora das travas; conta de teste do Play; beta da biblioteca; `VERIFICATION_REQUIRED`; textos velhos; `AGE_SIGNAL_FAKE` no binário | `05` §4.6 e §4.9, `04` A6 e MOB-09, `02` §8.9 |

## Conferido
- Toda criação, renovação e entrega de sessão passa pela `AuthSession`: as duas travas são viáveis. Em `dev` com `ACCESS_TOKEN` só vale a trava da árvore (aceito).
- A leitura dos limites das duas lojas bate com a documentação oficial. Na Apple, com um corte só, o superior de um menor é 18: por isso "≤ 18".
- O dado de idade não vai para log, servidor nem anúncio; ao abrir uma compra, só `ageCleared`.

## Não provado
- Nada rodou em aparelho (P-598). Não foi conferido se o kit do AdMob faz contato próprio ao iniciar.
- A leitura do art. 27 do Decreto 12.880 é nossa, não é parecer.

**Conferência das correções (D-224, 2026-12-26):** as correções de 01 a 15, que entraram sem segunda revisão, foram conferidas e **aprovadas** em `64ccc7f`. Ver `pre-checagem-release-security-review.md` §3.
