import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/auth_tokens.dart';

import '../../support/auth_fakes.dart';

/// Relógio do teste: 2026-12-16 12:00:00 UTC.
final DateTime _t0 = DateTime.utc(2026, 12, 16, 12);
final int _t0ms = _t0.millisecondsSinceEpoch;

/// Par que o servidor falso devolve na N-ésima chamada: `access-N`/`refresh-N`, `user-N`.
/// O par já gravado no aparelho é o `-100`, para nunca confundir os dois.
void main() {
  late FakeAuthApi api;
  late MemoryTokenStore store;
  late DateTime clock;

  AuthSession newSession() => AuthSession(
    api: api,
    store: store,
    platform: 'ios',
    appVersion: '0.1.0+1',
    now: () => clock,
    newDeviceId: () => 'device-fixo-0001',
  );

  AuthSession signedIn({int validForMs = 10 * 60 * 1000}) {
    store.tokens = fakeTokens(100, expiresAt: _t0ms + validForMs);
    return newSession();
  }

  Matcher failure(AuthFailure f) =>
      isA<AuthException>().having((e) => e.failure, 'failure', f);

  setUp(() {
    api = FakeAuthApi();
    store = MemoryTokenStore();
    clock = _t0;
  });

  group('1º acesso: conta guest em silêncio', () {
    test('cria a conta sem passar por nenhum estado de aviso', () async {
      final session = newSession();
      final statuses = <AuthStatus>[];
      session.addListener(() => statuses.add(session.status));

      final token = await session.accessToken();

      expect(token, 'access-1');
      expect(api.calls, <String>['guest:device-fixo-0001']);
      expect(api.lastPlatform, 'ios');
      expect(api.lastAppVersion, '0.1.0+1');
      expect(session.status, AuthStatus.signedIn);
      expect(statuses, isNot(contains(AuthStatus.sessionLost)));
      expect(statuses, isNot(contains(AuthStatus.blocked)));
      expect(store.tokens?.refreshToken, 'refresh-1');
      expect(store.deviceId, 'device-fixo-0001');
    });

    test('vários pedidos juntos criam UMA conta', () async {
      final session = newSession();
      api.hold = Completer<void>();

      final all = Future.wait(<Future<String>>[
        for (var i = 0; i < 5; i++) session.accessToken(),
      ]);
      await pumpEventQueue();
      api.hold!.complete();

      expect(await all, everyElement('access-1'));
      expect(api.guestCalls, 1);
    });

    test('o deviceId nasce uma vez e é reaproveitado', () async {
      store.deviceId = 'ja-existia-0001';
      final session = newSession();
      await session.accessToken();
      expect(api.lastDeviceId, 'ja-existia-0001');
      expect(store.log, isNot(contains('writeDeviceId')));
    });

    test('falha de rede no cadastro: nada fica pela metade e a próxima tenta de novo', () async {
      api.script.add(const AuthException(AuthFailure.network));
      final session = newSession();

      await expectLater(
        session.accessToken(),
        throwsA(failure(AuthFailure.network)),
      );
      expect(session.status, AuthStatus.signedOut);
      expect(store.tokens, isNull);

      expect(await session.accessToken(), 'access-1');
      // mesmo aparelho nas duas tentativas (o servidor dá o bônus 1× por device_hash)
      expect(api.calls, <String>[
        'guest:device-fixo-0001',
        'guest:device-fixo-0001',
      ]);
    });
  });

  group('app fechado e reaberto mantém a conta', () {
    test('sessão nova com o mesmo armazenamento usa o par gravado, sem chamar o servidor', () async {
      final first = newSession();
      await first.accessToken();
      final userId = first.userId;
      api.calls.clear();

      final reopened = newSession();
      expect(await reopened.accessToken(), 'access-1');
      expect(reopened.userId, userId);
      expect(reopened.status, AuthStatus.signedIn);
      expect(api.calls, isEmpty);
    });

    test('Keychain bloqueado na leitura não abre conta nova por cima da que existe', () async {
      store.tokens = fakeTokens(100, expiresAt: _t0ms + 600000);
      store.failReads = 1;
      final session = newSession();

      await expectLater(session.accessToken(), throwsStateError);
      expect(api.calls, isEmpty);

      expect(await session.accessToken(), 'access-100');
      expect(api.calls, isEmpty);
    });
  });

  group('renovação do access', () {
    test('access longe de vencer não chama o servidor', () async {
      final session = signedIn();
      expect(await session.accessToken(), 'access-100');
      expect(api.calls, isEmpty);
    });

    test('perto de vencer renova, grava e devolve o novo', () async {
      final session = signedIn(validForMs: 30 * 1000);
      expect(await session.accessToken(), 'access-1');
      expect(api.refreshesSent, <String>['refresh-100']);
      expect(store.tokens?.refreshToken, 'refresh-1');
    });

    test('depois de renovar, o próximo pedido não renova de novo', () async {
      final session = signedIn(validForMs: 30 * 1000);
      await session.accessToken();
      await session.accessToken();
      expect(api.refreshesSent, hasLength(1));
    });

    test(
      'staleAccess: se a sessão já tem outro token, devolve esse sem renovar',
      () async {
        final session = signedIn();
        expect(
          await session.accessToken(staleAccess: 'access-antigo'),
          'access-100',
        );
        expect(api.calls, isEmpty);
      },
    );

    test('staleAccess igual ao atual força a renovação mesmo com o relógio dizendo que vale', () async {
      final session = signedIn();
      expect(await session.accessToken(staleAccess: 'access-100'), 'access-1');
      expect(api.refreshesSent, <String>['refresh-100']);
    });
  });

  group('P-74: o refresh estrito do servidor', () {
    test(
      'um único refresh em voo: pedidos concorrentes esperam o mesmo Future',
      () async {
        final session = signedIn(validForMs: 5000);
        api.hold = Completer<void>();

        final all = Future.wait(<Future<String>>[
          for (var i = 0; i < 8; i++) session.accessToken(),
          session.accessToken(staleAccess: 'access-100'),
        ]);
        await pumpEventQueue();
        expect(
          api.refreshesSent,
          hasLength(1),
          reason: 'um pedido no ar, os outros esperam',
        );
        api.hold!.complete();

        expect(await all, everyElement('access-1'));
        expect(api.refreshesSent, <String>['refresh-100']);
        expect(session.userId, 'user-1');
      },
    );

    test('grava o par novo ANTES de usá-lo', () async {
      final session = signedIn(validForMs: 5000);
      final gate = Completer<void>();
      store.holdWrite = gate;

      String? delivered;
      final pending = session.accessToken().then((t) => delivered = t);
      await pumpEventQueue();

      // o servidor já respondeu, mas a escrita ainda não terminou: ninguém recebe o access novo
      expect(api.refreshesSent, hasLength(1));
      expect(store.log, contains('writeTokens:refresh-1'));
      expect(delivered, isNull);

      gate.complete();
      await pending;
      expect(delivered, 'access-1');
      expect(store.tokens?.refreshToken, 'refresh-1');
    });

    test('nunca reenvia o refresh depois de uma resposta 2xx: cada renovação usa o par mais novo', () async {
      api.expiresAt = _t0ms + 10 * 60 * 1000;
      final session = signedIn(validForMs: 5000);
      await session.accessToken(); // refresh-100 → refresh-1
      clock = clock.add(const Duration(minutes: 20));
      api.expiresAt = clock.millisecondsSinceEpoch + 10 * 60 * 1000;
      await session.accessToken(); // refresh-1 → refresh-2
      clock = clock.add(const Duration(minutes: 20));
      api.expiresAt = clock.millisecondsSinceEpoch + 10 * 60 * 1000;
      await session.accessToken(); // refresh-2 → refresh-3

      expect(api.refreshesSent, <String>[
        'refresh-100',
        'refresh-1',
        'refresh-2',
      ]);
      expect(
        api.refreshesSent.toSet(),
        hasLength(3),
        reason: 'nenhum repetido',
      );
      expect(store.tokens?.refreshToken, 'refresh-3');
    });

    test('falha de rede: o par fica como estava, ninguém recebe token e a próxima tentativa funciona', () async {
      final session = signedIn(validForMs: 5000);
      api.script.add(const AuthException(AuthFailure.network));
      api.hold = Completer<void>();

      final results = <Future<Object?>>[
        for (var i = 0; i < 4; i++)
          session.accessToken().then<Object?>(
            (t) => t,
            onError: (Object e) => e,
          ),
      ];
      await pumpEventQueue();
      api.hold!.complete();
      final outcomes = await Future.wait(results);

      // as 4 esperaram o MESMO pedido: um refresh só, a mesma falha para todas
      expect(api.refreshesSent, <String>['refresh-100']);
      expect(outcomes, everyElement(failure(AuthFailure.network)));
      expect(
        session.status,
        AuthStatus.signedIn,
        reason: 'rede ruim não perde a conta',
      );
      expect(store.tokens?.refreshToken, 'refresh-100');
      expect(store.log, isNot(contains('clearTokens')));

      // a rede voltou: tenta com o par que ainda é o do aparelho (a falha nunca chegou ao servidor)
      api.hold = null;
      expect(await session.accessToken(), 'access-1');
      expect(api.refreshesSent, <String>['refresh-100', 'refresh-100']);
      expect(store.tokens?.refreshToken, 'refresh-1');
    });

    test('rajada de pedidos durante falhas e retomada nunca manda dois refresh ao mesmo tempo', () async {
      store.tokens = fakeTokens(100, expiresAt: _t0ms + 5000);
      api.script
        ..add(const AuthException(AuthFailure.network))
        ..add(const AuthException(AuthFailure.network));
      var inFlight = 0;
      var maxInFlight = 0;
      final session = AuthSession(
        api: _CountingApi(api, (n) {
          inFlight = n;
          if (n > maxInFlight) maxInFlight = n;
        }),
        store: store,
        platform: 'ios',
        appVersion: '1',
        now: () => clock,
      );

      for (var round = 0; round < 3; round++) {
        await Future.wait(<Future<Object?>>[
          for (var i = 0; i < 6; i++)
            session.accessToken().then<Object?>(
              (t) => t,
              onError: (Object e) => e,
            ),
        ]);
      }

      expect(maxInFlight, 1);
      expect(inFlight, 0);
      expect(api.refreshesSent, <String>[
        'refresh-100',
        'refresh-100',
        'refresh-100',
      ]);
      expect(session.status, AuthStatus.signedIn);
      expect(store.tokens?.refreshToken, 'refresh-1');
    });

    test(
      'escrita que falha 2 vezes é repetida e o par novo chega ao disco',
      () async {
        final session = signedIn(validForMs: 5000);
        store.failWrites = 2;
        expect(await session.accessToken(), 'access-1');
        expect(store.tokens?.refreshToken, 'refresh-1');
      },
    );

    test('disco que não grava de jeito nenhum: a sessão segue na memória, sem reenviar o refresh antigo', () async {
      api.expiresAt = _t0ms + 10 * 60 * 1000;
      final session = signedIn(validForMs: 5000);
      store.failWrites = 99;
      expect(await session.accessToken(), 'access-1');
      clock = clock.add(const Duration(minutes: 20));
      expect(await session.accessToken(), 'access-2');
      expect(api.refreshesSent, <String>['refresh-100', 'refresh-1']);
    });
  });

  group('refresh recusado: aviso antes da conta nova', () {
    AuthSession lost() {
      final session = signedIn(validForMs: 5000);
      api.script.add(
        const AuthException(AuthFailure.invalidRefresh, status: 401),
      );
      return session;
    }

    test('o servidor recusa o refresh: apaga o par, avisa e NÃO cria conta nova sozinho', () async {
      final session = lost();

      await expectLater(
        session.accessToken(),
        throwsA(failure(AuthFailure.invalidRefresh)),
      );

      expect(session.status, AuthStatus.sessionLost);
      expect(session.userId, isNull);
      expect(
        store.tokens,
        isNull,
        reason: 'o refresh morto não é reenviado nunca mais',
      );
      expect(api.guestCalls, 0);

      // enquanto o aviso está na tela, nada de conta nova pelas costas do jogador
      await expectLater(
        session.accessToken(),
        throwsA(failure(AuthFailure.invalidRefresh)),
      );
      await expectLater(
        session.accessToken(staleAccess: 'access-100'),
        throwsA(failure(AuthFailure.invalidRefresh)),
      );
      expect(api.calls, <String>['refresh:refresh-100']);
    });

    test(
      'depois de confirmar, abre a conta nova com o mesmo aparelho',
      () async {
        final session = lost();
        await session.accessToken().catchError((Object _) => '');
        final notified = <AuthStatus>[];
        session.addListener(() => notified.add(session.status));

        await session.acknowledgeSessionLost();

        expect(session.status, AuthStatus.signedIn);
        expect(api.guestCalls, 1);
        expect(session.userId, 'user-1');
        expect(store.tokens?.refreshToken, 'refresh-1');
        expect(api.lastDeviceId, 'device-fixo-0001');
        expect(await session.accessToken(), 'access-1');
        expect(notified, isNot(contains(AuthStatus.sessionLost)));
      },
    );

    test('rede cai na conta nova: não repete o aviso e a próxima tentativa cria em silêncio', () async {
      final session = lost();
      await session.accessToken().catchError((Object _) => '');
      api.script.add(const AuthException(AuthFailure.network));

      await session.acknowledgeSessionLost();
      expect(session.status, AuthStatus.signedOut);

      expect(await session.accessToken(), 'access-1');
      expect(session.status, AuthStatus.signedIn);
    });

    test('não conseguir apagar o par do disco não impede o aviso', () async {
      final session = lost();
      store.failClears = 1;
      await expectLater(
        session.accessToken(),
        throwsA(failure(AuthFailure.invalidRefresh)),
      );
      expect(session.status, AuthStatus.sessionLost);
    });

    test('confirmar fora do aviso não faz nada', () async {
      final session = signedIn();
      await session.acknowledgeSessionLost();
      expect(api.calls, isEmpty);
      expect(session.status, AuthStatus.starting);
    });

    test('REST com 401 e refresh recusado leva ao mesmo aviso', () async {
      final session = signedIn();
      api.script.add(
        const AuthException(AuthFailure.invalidRefresh, status: 401),
      );
      await expectLater(
        session.accessToken(staleAccess: 'access-100'),
        throwsA(failure(AuthFailure.invalidRefresh)),
      );
      expect(session.status, AuthStatus.sessionLost);
    });
  });

  group('conta bloqueada', () {
    test(
      'suspensa: bloqueia, não tem volta e não chama o servidor de novo',
      () async {
        final session = signedIn(validForMs: 5000);
        api.script.add(
          const AuthException(AuthFailure.accountBanned, status: 403),
        );

        await expectLater(
          session.accessToken(),
          throwsA(failure(AuthFailure.accountBanned)),
        );
        expect(session.status, AuthStatus.blocked);
        expect(session.block, AuthBlock.banned);
        expect(store.tokens, isNotNull);

        await expectLater(
          session.accessToken(),
          throwsA(failure(AuthFailure.accountBanned)),
        );
        await session.retryBlocked();
        expect(session.status, AuthStatus.blocked);
        expect(api.calls, hasLength(1));
      },
    );

    test(
      'limite de contas na rede: espera o jogador e tenta de novo ao pedido',
      () async {
        final session = newSession();
        api.script.add(
          const AuthException(AuthFailure.guestLimit, status: 429),
        );

        await expectLater(
          session.accessToken(),
          throwsA(failure(AuthFailure.guestLimit)),
        );
        expect(session.status, AuthStatus.blocked);
        expect(session.block, AuthBlock.guestLimit);

        // o hub insistindo no backoff não bate no servidor enquanto está bloqueado
        await expectLater(
          session.accessToken(),
          throwsA(failure(AuthFailure.guestLimit)),
        );
        expect(api.guestCalls, 1);

        await session.retryBlocked();
        expect(session.status, AuthStatus.signedIn);
        expect(api.guestCalls, 2);
      },
    );
  });

  test('notifica quando o estado muda e só então', () async {
    final session = newSession();
    var count = 0;
    session.addListener(() => count++);
    await session.accessToken();
    final afterSignup = count;
    expect(afterSignup, greaterThan(0));
    await session.accessToken();
    expect(count, afterSignup);
  });
}

/// Conta quantos pedidos de refresh estão no ar ao mesmo tempo.
class _CountingApi extends FakeAuthApi {
  _CountingApi(this.inner, this.onCount);

  final FakeAuthApi inner;
  final void Function(int) onCount;
  int _n = 0;

  @override
  Future<AuthTokens> refresh(String refreshToken) async {
    onCount(++_n);
    try {
      await Future<void>.delayed(const Duration(milliseconds: 5));
      return await inner.refresh(refreshToken);
    } finally {
      onCount(--_n);
    }
  }
}
