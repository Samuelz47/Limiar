# Revisão do Security: código da M4-T43, idade na abertura (#254)

**Data:** 2026-12-25 · **Commit revisto:** `a4faf3f` · **Veredito:** aprovado com condição, sem veto. Nenhum achado Médio ou maior. A condição (01) e os achados 02 e 03 foram corrigidos depois, na mesma branch; as correções foram **conferidas e aprovadas** em `d72df2d`. A spec foi revista em `m4-t43-250-security-review.md`.

| ID | Sev. | Achado | Correção |
|---|---|---|---|
| SEC-R254-01 | Baixo (condição) | Travas da idade podiam ser apagadas com os testes verdes: a que a fábrica do vídeo repassa ao gateway e ao serviço, a de antes do `createGuest`, a de depois da renovação em `withSession` e as de antes e depois do início do SDK de anúncios. Uma trava a mais antes de gravar a conta da loja perderia o par sem teste acusar | Testes em `test/core/age/age_locks_test.dart`, grupos (a) a (d) |
| SEC-R254-02 | Baixo | O `gather()` do UMP atualizava (até 20 s) e abria o formulário sem conferir a trava entre os dois: podia abrir sobre o bloqueio | `UmpConsentGateway` recebe a trava pela fábrica e confere antes do formulário; testes em `consent_gateway_test.dart` e `age_locks_test.dart` |
| SEC-R254-03 | Info | Conta gravada com o bloqueio já na tela ficava sem o `Código da conta` | A tela relê o cofre quando a `AuthSession` avisa mudança; conta excluída some da tela; teste em `age_gate_test.dart` |
| SEC-R254-04 | Info | O `DeclaredAgeRange` só existe no iOS 26: sem ligação fraca, o app não abriria nos anteriores | Só registro. No 1º build no Mac (P-631): `otool -l Runner \| grep -A2 LC_LOAD_WEAK_DYLIB` e abrir num simulador abaixo do iOS 26. Se faltar, `-weak_framework DeclaredAgeRange` |
| SEC-R254-05 | Info | Não se sabe se o kit do AdMob faz contato próprio com a tela de bloqueio aberta, nem se o R8 mexe na `age-signals` | Só registro. Medir o tráfego com o bloqueio na tela (junto da P-215) e fazer a prova da P-598 com o APK de **release** |

## Conferido
- **Pelo Security, em `a4faf3f`:** nenhum caminho em que conta, renovação, token ou hub aconteça antes da liberação ou depois de um `minor`; conta em voo é gravada e não entrega token; a espera termina em até 2 min; `minor` durante a abertura do WebSocket fecha a conexão, e um `adult` depois reconecta.
- A regra dos limites é igual em Kotlin e Swift; o Kotlin responde uma vez só; nenhum log do sinal; `AGE_SIGNAL_FAKE` não existe no binário de `prod`.
- O teste `security_review_131_132_test.dart` não foi afrouxado, e os textos públicos não prometem mais do que o código faz.
- **Correções, por quem as fez (Mobile):** cada trava foi mexida sozinha no código e o teste dela falhou: 10 de 10 (gateway, serviço e UMP na fábrica; antes do `createGuest`; trava indevida antes de gravar a conta da loja; depois da renovação; antes e depois do início do SDK; antes do formulário; releitura do código).

## Não provado
- iOS: nada compilou no Xcode, e a ligação fraca não foi conferida (P-631).
- Nenhuma resposta real das lojas em aparelho (P-598).
- Tráfego do kit do AdMob com o bloqueio na tela (P-215).
