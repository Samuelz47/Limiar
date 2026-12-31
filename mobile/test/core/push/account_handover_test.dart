/// Passagem do push entre contas com chamadas lentas ou presas (SEC-S1-110 a 112).
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/account_scope.dart';

import '../../support/account_fakes.dart';
import '../../support/auth_fakes.dart';
import '../../support/room_fakes.dart';

const _register = 'PUT /api/me/push';
const _remove = 'POST /api/me/push/remove';
const _noContent = RestResponse(204, null);

/// Como o aparelho: apagar o token faz o próximo ser outro. [holdDelete] segura a próxima chamada.
class _Platform extends FakePushPlatform {
  Completer<bool>? holdDelete;
  var _issued = 1;

  @override
  Future<bool> deleteToken() async {
    calls.add('delete');
    final hold = holdDelete;
    holdDelete = null;
    final deleted = hold == null || await hold.future;
    if (deleted) deviceToken = 'token-${++_issued}';
    return deleted;
  }
}

/// Sessão, servidor e aparelho falsos, com o lobby (um container por lobby) recriado como no app.
class _Rig {
  _Rig._(this.tester);

  final WidgetTester tester;
  final account = AccountHarness();
  final platform = _Platform();
  final rest = ScriptedRest()
    ..defaults[_register] = _noContent
    ..defaults[_remove] = _noContent;
  late final AgeController age;
  late final PushServices services;
  ProviderContainer? _lobby;
  VoidCallback? _detach;

  static Future<_Rig> start(WidgetTester tester) async {
    final rig = _Rig._(tester);
    rig.age = AgeController(source: const FixedAgeSignalSource(AgeSignal.adult))
      ..start();
    unawaited(rig.account.load());
    await rig.settle();
    rig.services = PushServices(
      account: AccountScope(
        session: rig.account.session,
        age: rig.age,
        rest: rig.rest,
      ),
      platform: rig.platform,
      os: 'android',
    );
    return rig;
  }

  PushStore get push => _lobby!.read(pushStoreProvider.notifier);

  String? get note => account.tokenStore.notes[kPushOwnerNote];

  Future<void> settle() async {
    for (var i = 0; i < 30; i++) {
      await tester.pump(const Duration(milliseconds: 1));
    }
  }

  /// Passa do teto de um trabalho da fila.
  Future<void> expireQueue() async {
    await tester.pump(const Duration(seconds: 61));
    await settle();
  }

  /// O lobby novo nasce antes de o anterior ser descartado.
  Future<void> openLobby() async {
    final old = _lobby;
    final detachOld = _detach;
    final next = _lobby = ProviderContainer(
      overrides: [pushServicesProvider.overrideWithValue(services)],
    );
    _detach = account.account.attachDeparturePreparation(
      next.read(pushStoreProvider.notifier).disableForAccountDeparture,
    );
    detachOld?.call();
    old?.dispose();
    await settle();
  }

  /// Descarta o lobby sem pôr outro com push no lugar.
  Future<void> dropLobby() async {
    _detach?.call();
    _lobby?.dispose();
    _detach = null;
    _lobby = null;
    await settle();
  }

  /// `enable()` sem esperar: o resultado chega em `value`.
  ({bool? Function() value}) enableLater() {
    bool? result;
    unawaited(push.enable().then((v) => result = v));
    return (value: () => result);
  }

  Future<void> enable() async {
    final result = enableLater();
    await settle();
    expect(result.value(), isTrue);
  }

  /// Troca para outra conta. A troca termina dentro do prazo do push, aconteça o que acontecer.
  Future<void> switchTo([String? userId]) async {
    if (userId != null) {
      account.api.switchScript.add(
        fakeTokens(70, expiresAt: 5000000000000, userId: userId),
      );
    }
    account.api.linkScript.add(fakeConflict());
    unawaited(account.account.save());
    await settle();
    expect(account.account.conflict, isNotNull);
    var done = false;
    unawaited(account.account.useSavedAccount().then((_) => done = true));
    await settle();
    await tester.pump(const Duration(milliseconds: 500));
    await settle();
    expect(done, isTrue);
    expect(account.session.userId, userId ?? 'user-saved');
  }

  String get registeredToken =>
      (rest.to(_register).last.body! as Map)['token'] as String;

  /// [owner] ficou com a nota e com um token que o aparelho não apagou.
  void expectAlive(String owner) {
    expect(note, owner);
    expect(registeredToken, platform.deviceToken);
    expect(_lobby!.read(pushStoreProvider).registered, isTrue);
  }

  /// A conta em uso sai e o `remove` dela acontece.
  Future<void> expectExitRemoves(String access) async {
    final token = registeredToken;
    final before = rest.to(_remove).length;
    await switchTo('user-z');
    expect(rest.to(_remove), hasLength(before + 1));
    expect(rest.to(_remove).last.bearer, access);
    expect(rest.to(_remove).last.body, {'token': token});
  }

  Future<void> close() async {
    await dropLobby();
    account.account.dispose();
    account.session.dispose();
    age.dispose();
    await settle();
  }
}

void main() {
  testWidgets('remoção antiga presa não derruba o push da conta nova', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final removal = Completer<RestResponse>();
    rig.rest.on(_remove, removal.future);
    await rig.switchTo();
    await rig.openLobby();
    final enabled = rig.enableLater();
    await rig.settle();

    removal.complete(_noContent);
    await rig.settle();

    expect(enabled.value(), isTrue);
    rig.expectAlive('user-saved');
    await rig.expectExitRemoves('access-60');
    await rig.close();
  });

  testWidgets('deleteToken antigo lento não derruba o push da conta nova', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final deletion = rig.platform.holdDelete = Completer<bool>();
    await rig.switchTo();
    await rig.openLobby();
    final enabled = rig.enableLater();
    await rig.settle();

    deletion.complete(true);
    await rig.settle();

    expect(enabled.value(), isTrue);
    rig.expectAlive('user-saved');
    await rig.expectExitRemoves('access-60');
    await rig.close();
  });

  testWidgets('duas trocas seguidas com a primeira remoção presa', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final removal = Completer<RestResponse>();
    rig.rest.on(_remove, removal.future);
    await rig.switchTo(); // A → B
    await rig.openLobby();
    final enabledByB = rig.enableLater();
    await rig.settle();
    await rig.switchTo('user-c'); // B → C, com a fila ainda presa
    await rig.openLobby();
    final enabledByC = rig.enableLater();
    await rig.settle();

    removal.complete(_noContent);
    await rig.settle();

    expect(enabledByB.value(), isFalse);
    expect(enabledByC.value(), isTrue);
    rig.expectAlive('user-c');
    await rig.expectExitRemoves('access-70');
    await rig.close();
  });

  testWidgets('conta nova sem push: o token antigo é apagado mesmo assim', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final removal = Completer<RestResponse>();
    rig.rest.on(_remove, removal.future);
    await rig.switchTo();
    await rig.openLobby();

    removal.complete(_noContent);
    await rig.settle();

    expect(rig.platform.calls, contains('delete'));
    expect(rig.platform.deviceToken, isNot('token-1'));
    expect(rig.note, isNull);
    expect(rig.rest.to(_register), hasLength(1));
    await rig.close();
  });

  testWidgets('lobby antigo descartado sem outro: a limpeza pendente roda', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final removal = Completer<RestResponse>();
    rig.rest.on(_remove, removal.future);
    await rig.switchTo();
    await rig.dropLobby();

    removal.complete(_noContent);
    await rig.settle();

    expect(rig.platform.deviceToken, isNot('token-1'));
    expect(rig.note, isNull);
    await rig.close();
  });

  testWidgets('voltar à conta anterior antes da limpeza mantém o aviso dela', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    final removal = Completer<RestResponse>();
    rig.rest.on(_remove, removal.future);
    await rig.switchTo(); // A → B
    await rig.openLobby();
    await rig.switchTo('user-9'); // B → A
    await rig.openLobby();

    removal.complete(_noContent);
    await rig.settle();

    rig.expectAlive('user-9');
    expect(rig.rest.to(_register).last.bearer, 'access-70');
    await rig.close();
  });

  testWidgets('chamada que nunca responde não prende a fila para sempre', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    await rig.openLobby();
    await rig.enable();
    rig.rest.on(_remove, Completer<RestResponse>().future);
    await rig.switchTo();
    await rig.openLobby();

    await rig.expireQueue();

    expect(rig.platform.deviceToken, isNot('token-1'));
    expect(rig.note, isNull);
    await rig.enable();
    rig.expectAlive('user-saved');
    await rig.close();
  });

  testWidgets(
    'limpeza que volta depois do teto não apaga a nota da conta nova',
    (tester) async {
      final rig = await _Rig.start(tester);
      await rig.openLobby();
      await rig.enable();
      final deletion = rig.platform.holdDelete = Completer<bool>();
      await rig.switchTo();
      await rig.openLobby();
      await rig.expireQueue();
      await rig.enable();

      deletion.complete(
        true,
      ); // o aparelho apaga atrasado, já com a conta nova ligada
      await rig.settle();
      expect(rig.note, 'user-saved');

      // a volta ao app registra o token que sobrou
      unawaited(rig.push.refresh());
      await rig.settle();
      rig.expectAlive('user-saved');
      await rig.close();
    },
  );

  testWidgets('limpeza pendente não zera a nota de quem acabou de ligar', (
    tester,
  ) async {
    final rig = await _Rig.start(tester);
    // nota que sobrou de outra conta: a abertura manda apagar, e o aparelho demora
    rig.account.tokenStore.notes[kPushOwnerNote] = 'user-old';
    final deletion = rig.platform.holdDelete = Completer<bool>();
    await rig.openLobby();
    final enabled = rig.enableLater();
    await rig.settle();

    deletion.complete(true);
    await rig.settle();

    expect(enabled.value(), isTrue);
    rig.expectAlive('user-9');
    await rig.expectExitRemoves('access-1');
    await rig.close();
  });
}
