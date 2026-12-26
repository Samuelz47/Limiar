/// Regras da sessão com a conta da loja (M4-T34, `docs/05` §4.8): entrada, suspensa, exclusão e troca.
library;

import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/store_platform.dart';

import '../../support/account_fakes.dart';
import '../../support/auth_fakes.dart';

AccountHarness fresh({StoreEntry entry = StoreEntry.signedIn}) =>
    AccountHarness(entry: entry, storedTokens: false);

Matcher authFailure(AuthFailure f) =>
    isA<AuthException>().having((e) => e.failure, 'failure', f);

void main() {
  group('entrada na abertura', () {
    test('perfil disponível: entra pela loja, sem criar convidada', () async {
      final h = fresh();
      expect(await h.session.accessToken(), 'access-50');
      expect(h.session.userId, 'user-saved');
      expect(h.api.calls, <String>['store:google:android']);
      expect(h.api.lastProof, <String, Object>{'authCode': 'codigo-falso'});
      expect(h.api.lastDeviceId, h.tokenStore.deviceId);
      expect(h.authApi.calls, isEmpty);
      // o par fica gravado como o da convidada
      expect(h.tokenStore.tokens!.userId, 'user-saved');
    });

    test('recusado ou indisponível: convidada, sem falar com a loja', () async {
      for (final entry in <StoreEntry>[
        StoreEntry.declined,
        StoreEntry.unavailable,
      ]) {
        final h = fresh(entry: entry);
        await h.session.accessToken();
        expect(h.authApi.guestCalls, 1, reason: '$entry');
        expect(h.api.calls, isEmpty);
        expect(h.platform.calls, isNot(contains('proof')));
      }
    });

    test('sem prova: convidada', () async {
      final h = fresh()..platform.proofValue = null;
      await h.session.accessToken();
      expect(h.authApi.guestCalls, 1);
      expect(h.api.calls, isEmpty);
    });

    test(
      'prova recusada, loja fora, 501, exclusão em andamento: convidada',
      () async {
        for (final failure in <AccountFailure>[
          AccountFailure.invalidProof,
          AccountFailure.unavailable,
          AccountFailure.notImplemented,
          AccountFailure.deleting,
          AccountFailure.server,
        ]) {
          final h = fresh();
          h.api.storeScript.add(AccountException(failure));
          await h.session.accessToken();
          expect(h.authApi.guestCalls, 1, reason: '$failure');
          expect(h.session.status, AuthStatus.signedIn);
        }
      },
    );

    test('suspensa pela loja: aviso, nada criado', () async {
      final h = fresh();
      h.api.storeScript.add(const AccountException(AccountFailure.banned));
      await expectLater(
        h.session.accessToken(),
        throwsA(authFailure(AuthFailure.accountBanned)),
      );
      expect(h.session.block, AuthBlock.banned);
      expect(h.authApi.guestCalls, 0);
      expect(h.tokenStore.tokens, isNull);
    });

    test(
      'sem rede ou 429: nada é criado e a próxima volta pela loja',
      () async {
        for (final failure in <AccountFailure>[
          AccountFailure.network,
          AccountFailure.rateLimited,
        ]) {
          final h = fresh();
          h.api.storeScript.add(AccountException(failure));
          await expectLater(
            h.session.accessToken(),
            throwsA(isA<AuthException>()),
          );
          expect(h.authApi.guestCalls, 0, reason: '$failure');
          expect(await h.session.accessToken(), 'access-50');
          expect(h.api.calls, hasLength(2));
        }
      },
    );

    test('pedidos simultâneos na abertura fazem um só', () async {
      final h = fresh();
      final both = await Future.wait(<Future<String>>[
        h.session.accessToken(),
        h.session.accessToken(),
      ]);
      expect(both, <String>['access-50', 'access-50']);
      expect(h.api.calls, hasLength(1));
    });
  });

  group('suspensa a cada abertura (03 §3.7)', () {
    test('o 403 no refresh não apaga a conta nem cria outra', () async {
      final store = MemoryTokenStore(
        tokens: fakeTokens(7, expiresAt: 0, userId: 'user-ban'),
      );
      for (var opening = 0; opening < 2; opening++) {
        final h = AccountHarness(store: store);
        h.authApi.script.add(const AuthException(AuthFailure.accountBanned));
        await expectLater(
          h.session.accessToken(),
          throwsA(authFailure(AuthFailure.accountBanned)),
        );
        expect(h.session.block, AuthBlock.banned);
        expect(store.tokens!.refreshToken, 'refresh-7');
        expect(h.authApi.guestCalls, 0);
        expect(h.api.calls, isEmpty);
      }
    });
  });

  group('withSession', () {
    test('access recusado: renova uma vez e repete com o par novo', () async {
      final h = AccountHarness();
      await h.load();
      h.authApi.script.add(
        fakeTokens(2, expiresAt: 5000000000000, userId: 'user-9'),
      );
      final seen = <String>[];
      final got = await h.session.withSession('user-9', (
        access,
        refresh,
      ) async {
        seen.add('$access/$refresh');
        if (seen.length == 1) {
          throw const AccountException(AccountFailure.accessRejected);
        }
        return access;
      });
      // a 2ª chamada leva o par novo do refresh
      expect(seen, <String>['access-1/refresh-1', 'access-2/refresh-2']);
      expect(h.authApi.refreshesSent, <String>['refresh-1']);
      expect(got, 'access-2');
    });

    test('o refresh não é rotacionado enquanto o pedido anda', () async {
      final h = AccountHarness();
      await h.load();
      final gate = Completer<void>();
      final request = h.session.withSession('user-9', (access, refresh) async {
        await gate.future;
        return refresh;
      });
      await pumpEventQueue();
      h.session.rejectAccess('access-1'); // o hub levou 401
      final renewed = h.session.accessToken();
      await pumpEventQueue();
      expect(h.authApi.calls, isEmpty);
      gate.complete();
      expect(await request, 'refresh-1');
      await renewed;
      expect(h.authApi.refreshesSent, <String>['refresh-1']);
    });
  });

  group('excluir', () {
    test('200: apaga os tokens e nada é criado até começar de novo', () async {
      final h = AccountHarness();
      await h.load();
      final receipt = await h.session.deleteAccount('user-9');
      expect(receipt.finished, isTrue);
      expect(h.api.calls, <String>['delete:access-1:refresh-1']);
      expect(h.session.status, AuthStatus.deleted);
      expect(h.tokenStore.tokens, isNull);
      expect(h.tokenStore.notes, isEmpty);
      await expectLater(h.session.accessToken(), throwsA(isA<AuthException>()));
      expect(h.authApi.calls, isEmpty);
      h.platform.entry = StoreEntry.unavailable;
      await h.session.startOver();
      expect(h.authApi.guestCalls, 1);
      expect(h.session.status, AuthStatus.signedIn);
    });

    test('resposta perdida: a repetição com 401 é conta excluída', () async {
      final h = AccountHarness();
      await h.load();
      h.api.deleteScript
        ..add(const AccountException(AccountFailure.network))
        ..add(const AccountException(AccountFailure.invalidRefresh));
      await expectLater(
        h.session.deleteAccount('user-9'),
        throwsA(isA<AccountException>()),
      );
      expect(h.tokenStore.notes, contains(kPendingDeletionNote));
      expect(h.session.status, AuthStatus.signedIn);
      final receipt = await h.session.deleteAccount('user-9');
      expect(receipt.finished, isTrue);
      expect(h.session.status, AuthStatus.deleted);
    });

    test(
      'resposta perdida e app fechado: o refresh recusado é conta excluída',
      () async {
        final store = MemoryTokenStore(
          tokens: fakeTokens(3, expiresAt: 0, userId: 'user-3'),
        )..notes[kPendingDeletionNote] = 'user-3';
        final h = AccountHarness(store: store);
        h.authApi.script.add(const AuthException(AuthFailure.invalidRefresh));
        await expectLater(
          h.session.accessToken(),
          throwsA(isA<AuthException>()),
        );
        expect(h.session.status, AuthStatus.deleted);
        expect(store.tokens, isNull);
      },
    );

    test('refresh no meio do pedido não apaga a nota', () async {
      final h = AccountHarness();
      await h.load();
      h.authApi.script.add(
        fakeTokens(2, expiresAt: 5000000000000, userId: 'user-9'),
      );
      h.api.deleteScript
        ..add(const AccountException(AccountFailure.accessRejected))
        ..add(const AccountException(AccountFailure.network));
      await expectLater(
        h.session.deleteAccount('user-9'),
        throwsA(isA<AccountException>()),
      );
      expect(h.api.calls, <String>[
        'delete:access-1:refresh-1',
        'delete:access-2:refresh-2',
      ]);
      expect(h.tokenStore.notes, contains(kPendingDeletionNote));
    });

    test('pedido que não passou: o próximo refresh limpa a nota', () async {
      final h = AccountHarness();
      await h.load();
      h.api.deleteScript.add(const AccountException(AccountFailure.network));
      await expectLater(
        h.session.deleteAccount('user-9'),
        throwsA(isA<AccountException>()),
      );
      h.authApi.script.add(
        fakeTokens(2, expiresAt: 5000000000000, userId: 'user-9'),
      );
      h.session.rejectAccess('access-1');
      await h.session.accessToken();
      expect(h.tokenStore.notes, isEmpty);
      expect(h.session.status, AuthStatus.signedIn);
    });

    test(
      '400 ou 429: nota sai; 401 sem pedido pendente não é exclusão',
      () async {
        for (final failure in <AccountFailure>[
          AccountFailure.invalidRequest,
          AccountFailure.rateLimited,
          AccountFailure.invalidRefresh,
        ]) {
          final h = AccountHarness();
          await h.load();
          h.api.deleteScript.add(AccountException(failure));
          await expectLater(
            h.session.deleteAccount('user-9'),
            throwsA(isA<AccountException>()),
          );
          expect(h.tokenStore.notes, isEmpty, reason: '$failure');
          expect(h.session.status, AuthStatus.signedIn, reason: '$failure');
        }
      },
    );
  });

  group('só a conta do toque (SEC-R243-02 e 03)', () {
    Future<void> switching(AccountHarness h, Completer<void> gate) =>
        h.session.switchTo('user-9', (access, refresh) async {
          await gate.future;
          return h.api.switchAccount(
            access: access,
            refreshToken: refresh,
            ticket: 'k_x',
          );
        });

    test('excluir na fila atrás de uma troca não manda nada', () async {
      final h = AccountHarness();
      await h.load();
      final gate = Completer<void>();
      final swap = switching(h, gate);
      await pumpEventQueue();
      final delete = h.session.deleteAccount('user-9');
      final refused = expectLater(
        delete,
        throwsA(
          isA<AccountException>().having(
            (e) => e.failure,
            'f',
            AccountFailure.accountChanged,
          ),
        ),
      );
      await pumpEventQueue();
      gate.complete();
      await swap;
      await refused;
      expect(h.api.calls.where((c) => c.startsWith('delete')), isEmpty);
      expect(h.session.userId, 'user-saved');
      expect(h.session.status, AuthStatus.signedIn);
      expect(h.tokenStore.notes, isEmpty);
    });

    test('link ou cancelamento na fila atrás de uma troca não saem', () async {
      final h = AccountHarness();
      await h.load();
      final gate = Completer<void>();
      final swap = switching(h, gate);
      await pumpEventQueue();
      var sent = false;
      final link = h.session.withSession('user-9', (a, r) async => sent = true);
      final refused = expectLater(link, throwsA(isA<AccountException>()));
      await pumpEventQueue();
      gate.complete();
      await swap;
      await refused;
      expect(sent, isFalse);
    });

    test('a nota de A não faz B parecer excluída', () async {
      final store = MemoryTokenStore(
        tokens: fakeTokens(3, expiresAt: 0, userId: 'user-b'),
      )..notes[kPendingDeletionNote] = 'user-a';
      final h = AccountHarness(store: store);
      h.authApi.script.add(const AuthException(AuthFailure.invalidRefresh));
      await expectLater(h.session.accessToken(), throwsA(isA<AuthException>()));
      expect(h.session.status, AuthStatus.sessionLost);
    });
  });

  group('outra conta', () {
    test('a troca muda a geração; renovar não muda', () async {
      final h = AccountHarness();
      await h.load();
      h.authApi.script.add(
        fakeTokens(2, expiresAt: 5000000000000, userId: 'user-9'),
      );
      h.session.rejectAccess('access-1');
      await h.session.accessToken();
      expect(h.session.accountGeneration, 0);
      var notified = 0;
      h.session.addListener(() => notified++);
      await h.session.switchTo(
        'user-9',
        (access, refresh) => h.api.switchAccount(
          access: access,
          refreshToken: refresh,
          ticket: 'k_x',
        ),
      );
      expect(h.session.accountGeneration, 1);
      expect(h.session.userId, 'user-saved');
      expect(notified, 1);
      expect(h.tokenStore.tokens!.userId, 'user-saved');
    });
  });
}
