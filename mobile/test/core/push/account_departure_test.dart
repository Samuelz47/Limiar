import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/account_controller.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/account_scope.dart';

import '../../support/account_fakes.dart';
import '../../support/room_fakes.dart';

const _register = 'PUT /api/me/push';
const _remove = 'POST /api/me/push/remove';
const _noContent = RestResponse(204, null);

void main() {
  late AccountHarness account;
  late AgeController age;
  late ScriptedRest rest;
  late FakePushPlatform platform;
  late ValueNotifier<bool> purchaseOpening;

  setUp(() async {
    purchaseOpening = ValueNotifier(false);
    account = AccountHarness(purchaseOpening: purchaseOpening);
    age = AgeController(source: const FixedAgeSignalSource(AgeSignal.adult))
      ..start();
    rest = ScriptedRest()
      ..defaults[_register] = _noContent
      ..defaults[_remove] = _noContent;
    platform = FakePushPlatform();
    addTearDown(() {
      age.dispose();
      account.account.dispose();
      account.session.dispose();
    });
    await account.load();
    await pump();
  });

  Future<ProviderContainer> startPush({bool optIn = true}) async {
    final container = ProviderContainer(
      overrides: [
        pushServicesProvider.overrideWithValue(
          PushServices(
            account: AccountScope(
              session: account.session,
              age: age,
              rest: rest,
            ),
            platform: platform,
            os: 'android',
          ),
        ),
      ],
    );
    final push = container.read(pushStoreProvider.notifier);
    final detach = account.account.attachDeparturePreparation(
      push.disableForAccountDeparture,
    );
    addTearDown(() {
      detach();
      container.dispose();
    });
    await pump();
    if (optIn) expect(await push.enable(), isTrue);
    return container;
  }

  Future<void> openConflict() async {
    account.api.linkScript.add(fakeConflict());
    await account.account.save();
    expect(account.account.conflict, isNotNull);
  }

  test('remove com a sessão antiga antes de pedir a troca', () async {
    await startPush();
    await openConflict();
    final removal = Completer<RestResponse>();
    rest.on(_remove, removal.future);
    final change = account.account.useSavedAccount();
    await pump();

    expect(rest.to(_remove).single.bearer, 'access-1');
    expect(account.session.userId, 'user-9');
    expect(account.api.calls, hasLength(1));
    expect(platform.calls, isNot(contains('delete')));

    removal.complete(_noContent);
    await change;
    await pump();
    expect(account.session.userId, 'user-saved');
    expect(account.accountChanges, 1);
    expect(platform.calls, contains('delete'));
    expect(account.tokenStore.notes[kPushOwnerNote], isNull);
    expect(rest.to(_register), hasLength(1));
  });

  test('erro de rede na remoção não impede a troca', () async {
    await startPush();
    await openConflict();
    rest.on(_remove, noNetwork);
    await account.account.useSavedAccount();
    await pump();

    expect(rest.to(_remove), hasLength(1));
    expect(account.session.userId, 'user-saved');
    expect(platform.calls, contains('delete'));
  });

  test('401 no push não renova a sessão nem impede a troca', () async {
    await startPush();
    await openConflict();
    rest.on(_remove, const RestResponse(401, null));
    await account.account.useSavedAccount();

    expect(rest.to(_remove), hasLength(1));
    expect(account.authApi.calls, isEmpty);
    expect(account.session.userId, 'user-saved');
  });

  test('troca segue mesmo com a remoção ainda sem resposta', () async {
    await startPush();
    await openConflict();
    final removal = Completer<RestResponse>();
    rest.on(_remove, removal.future);

    await account.account.useSavedAccount().timeout(const Duration(seconds: 2));
    expect(removal.isCompleted, isFalse);
    expect(account.session.userId, 'user-saved');
    removal.complete(_noContent);
    await pump();
    expect(platform.calls, contains('delete'));
    expect(rest.to(_register), hasLength(1));
  });

  test('remoção presa na fila não parte depois da troca', () async {
    final container = await startPush(optIn: false);
    await openConflict();
    final registration = Completer<RestResponse>();
    rest.on(_register, registration.future);
    final enable = container.read(pushStoreProvider.notifier).enable();
    await pump();
    expect(rest.to(_register), hasLength(1));

    await account.account.useSavedAccount().timeout(const Duration(seconds: 2));
    expect(account.session.userId, 'user-saved');
    registration.complete(_noContent);
    expect(await enable, isFalse);
    await pump();
    expect(rest.to(_remove), isEmpty);
    expect(platform.calls, contains('delete'));
  });

  test('servidor recusa a troca e o push volta na mesma conta', () async {
    final container = await startPush();
    await openConflict();
    account.api.switchScript.add(const AccountException(AccountFailure.seated));
    await account.account.useSavedAccount();
    await pump();

    expect(rest.calls, [_register, _remove, _register]);
    expect(rest.to(_register).last.bearer, 'access-1');
    expect(account.session.userId, 'user-9');
    expect(account.account.conflictNotice, ConflictNotice.seated);
    expect(account.tokenStore.notes[kPushOwnerNote], 'user-9');
    expect(container.read(pushStoreProvider).registered, isTrue);
    expect(platform.calls, isNot(contains('delete')));
  });

  test(
    'recusa após o prazo restaura só depois da remoção em trânsito',
    () async {
      final container = await startPush();
      await openConflict();
      account.api.switchScript.add(
        const AccountException(AccountFailure.seated),
      );
      final removal = Completer<RestResponse>();
      rest.on(_remove, removal.future);

      await account.account.useSavedAccount().timeout(
        const Duration(seconds: 2),
      );
      expect(rest.calls, [_register, _remove]);
      expect(account.session.userId, 'user-9');

      removal.complete(_noContent);
      await pump();
      expect(rest.calls, [_register, _remove, _register]);
      expect(container.read(pushStoreProvider).registered, isTrue);
    },
  );

  test(
    'push e social desligados: troca não aciona rede ou canal do push',
    () async {
      await openConflict();
      await account.account.useSavedAccount();
      expect(rest.calls, isEmpty);
      expect(platform.calls, isEmpty);
      expect(account.session.userId, 'user-saved');
    },
  );

  test(
    'push disponível sem adesão: troca não consulta nem remove token',
    () async {
      await startPush(optIn: false);
      await openConflict();
      await account.account.useSavedAccount();
      await pump();

      expect(rest.calls, isEmpty);
      expect(platform.calls, isNot(contains('token')));
      expect(platform.calls, isNot(contains('delete')));
      expect(account.session.userId, 'user-saved');
    },
  );

  test('remove antes de excluir a conta pelo app', () async {
    await startPush();
    final removal = Completer<RestResponse>();
    rest.on(_remove, removal.future);
    account.account.openDelete();
    final deletion = account.account.confirmDelete();
    await pump();

    expect(rest.to(_remove).single.bearer, 'access-1');
    expect(account.api.calls, isEmpty);
    removal.complete(_noContent);
    await deletion;
    await pump();
    expect(account.session.status, AuthStatus.deleted);
    expect(platform.calls, contains('delete'));
    expect(rest.to(_register), hasLength(1));
  });

  test('exclusão sem resposta: a conta fica e o push volta', () async {
    final container = await startPush();
    account.api.deleteScript.add(
      const AccountException(AccountFailure.network),
    );
    account.account.openDelete();
    await account.account.confirmDelete();
    await pump();

    expect(rest.calls, [_register, _remove, _register]);
    expect(account.account.deleteStage, DeleteStage.failed);
    expect(container.read(pushStoreProvider).registered, isTrue);
    expect(platform.calls, isNot(contains('delete')));
  });

  test('compra aberta durante a remoção: não troca e o push volta', () async {
    final container = await startPush();
    await openConflict();
    final removal = Completer<RestResponse>();
    rest.on(_remove, removal.future);
    final change = account.account.useSavedAccount();
    await pump();
    purchaseOpening.value = true;
    removal.complete(_noContent);
    await change;
    await pump();

    expect(account.api.calls, hasLength(1)); // só o `link`
    expect(account.session.userId, 'user-9');
    expect(account.account.conflict, isNotNull);
    expect(rest.calls, [_register, _remove, _register]);
    expect(container.read(pushStoreProvider).registered, isTrue);
  });

  test('sessão já encerrada só faz a limpeza local', () async {
    await startPush();
    account.authApi.script.add(const AuthException(AuthFailure.invalidRefresh));
    await expectLater(
      account.session.accessToken(staleAccess: 'access-1'),
      throwsA(isA<AuthException>()),
    );
    await pump();

    expect(account.session.status, AuthStatus.sessionLost);
    expect(rest.to(_remove), isEmpty);
    expect(platform.calls, contains('delete'));
    expect(account.tokenStore.notes[kPushOwnerNote], isNull);

    await account.session.acknowledgeSessionLost();
    await pump();
    expect(account.session.userId, 'user-saved');
    expect(rest.to(_register), hasLength(1));
  });
}
