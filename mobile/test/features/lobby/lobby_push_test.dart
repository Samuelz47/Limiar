import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/push/push_platform.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/account_scope.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';

import '../../support/account_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/room_fakes.dart';

const _register = 'PUT /api/me/push';
const _remove = 'POST /api/me/push/remove';
const _noContent = RestResponse(204, null);

void main() {
  testWidgets(
    'lobby recriado na troca de conta continua ouvindo o push e ligado à saída',
    (tester) async {
      tester.view
        ..devicePixelRatio = 1
        ..physicalSize = const Size(540, 1000);
      addTearDown(tester.view.reset);

      Future<void> settle() async {
        for (var i = 0; i < 30; i++) {
          await tester.pump(const Duration(milliseconds: 1));
        }
      }

      final hub = HubClient(
        transport: FakeTransport(),
        clock: ServerClock(),
        clockSamplesOnConnect: 0,
      );
      unawaited(hub.start());
      final account = AccountHarness();
      final age = AgeController(
        source: const FixedAgeSignalSource(AgeSignal.adult),
      )..start();
      final rest = ScriptedRest()
        ..defaults[_register] = _noContent
        ..defaults[_remove] = _noContent;
      final platform = FakePushPlatform()..current = PushPermission.granted;
      account.tokenStore.notes[kPushOwnerNote] = 'user-9';
      unawaited(account.load());
      await settle();

      final services = PushServices(
        account: AccountScope(session: account.session, age: age, rest: rest),
        platform: platform,
        os: 'android',
      );
      await tester.pumpWidget(
        Directionality(
          textDirection: TextDirection.ltr,
          child: Builder(
            builder: (context) => MediaQuery.fromView(
              view: View.of(context),
              // como o app: outra conta recria o lobby
              child: ListenableBuilder(
                listenable: account.session,
                builder: (context, _) => LobbyFlow(
                  key: ValueKey<int>(account.session.accountGeneration),
                  hub: hub,
                  account: account.account,
                  push: services,
                ),
              ),
            ),
          ),
        ),
      );
      await settle();
      expect(rest.to(_register).single.bearer, 'access-1');

      account.api.linkScript.add(fakeConflict());
      unawaited(account.account.save());
      await settle();
      unawaited(account.account.useSavedAccount());
      await settle();
      expect(account.session.userId, 'user-saved');
      expect(rest.to(_remove).single.bearer, 'access-1');
      expect(platform.listener, isNotNull);

      // a conta nova liga os avisos: o lobby novo recebe o evento e é quem prepara a saída dela
      account.tokenStore.notes[kPushOwnerNote] = 'user-saved';
      platform.listener!(PushEvent.tokenChanged);
      await settle();
      expect(rest.to(_register), hasLength(2));

      account.account.openDelete();
      unawaited(account.account.confirmDelete());
      await settle();
      expect(rest.to(_remove), hasLength(2));
      expect(rest.to(_remove).last.bearer, isNot('access-1'));

      await tester.pumpWidget(const SizedBox.shrink());
      expect(platform.listener, isNull);
      account.account.dispose();
      account.session.dispose();
      age.dispose();
      unawaited(hub.dispose());
      await settle();
    },
  );
}
