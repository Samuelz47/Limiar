import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/limiar_app.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_gate.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/bet_sheet.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';

import '../../support/action_harness.dart';
import '../../support/age_fakes.dart';
import '../../support/auth_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/table_harness.dart';

/// P-502 (`docs/05` §4.4): o voltar do sistema (Android) na mesa não fecha o app com o jogador
/// sentado.
void main() {
  setUpAll(loadAppFonts);

  Future<bool> systemBack(WidgetTester tester) async {
    final handled = await tester.binding.handlePopRoute();
    await tester.pump();
    return handled;
  }

  final panel = find.byKey(LeaveConfirmKeys.panel);
  final table = find.byKey(const Key('table-screen'));

  group('no app, sentado', () {
    late FakeTransport transport;
    late HubClient hub;

    setUp(() async {
      transport = FakeTransport();
      hub = HubClient(
        transport: transport,
        clock: ServerClock(),
        clockSamplesOnConnect: 0,
      );
      await hub.start();
    });

    tearDown(() => hub.dispose());

    Future<void> sit(WidgetTester tester, {AuthSession? auth}) async {
      useScreen(tester, logical: const Size(540, 1000), dpr: 1);
      await tester.pumpWidget(LimiarApp(hub: hub, auth: auth, age: openAge()));
      await tester.pump(); // a checagem de idade libera o jogo
      transport.push(snapshotFrame(1));
      await tester.pump();
      expect(table, findsOneWidget);
    }

    testWidgets('abre a mesma confirmação do ←; voltar de novo fecha só ela',
        (tester) async {
      await sit(tester);
      final sent = transport.invocations.length;
      for (var i = 0; i < 2; i++) {
        expect(await systemBack(tester), isTrue);
        expect(panel, findsOneWidget);
        expect(await systemBack(tester), isTrue);
        expect(panel, findsNothing);
        expect(table, findsOneWidget);
      }
      expect(transport.invocations.length, sent);
    });

    testWidgets('confirmação aberta pelo ←: o voltar fecha', (tester) async {
      await sit(tester);
      await tester.tap(find.byKey(kTableBackKey));
      await tester.pump();
      expect(await systemBack(tester), isTrue);
      expect(panel, findsNothing);
      expect(table, findsOneWidget);
      expect(transport.calls('LeaveTable'), isEmpty);
    });

    testWidgets('SAIR na confirmação aberta pelo voltar envia o LeaveTable',
        (tester) async {
      transport.autoReply['LeaveTable'] = (_) => <String, dynamic>{
            'ok': true,
            'commandId': 'c',
            'stateVersion': 2,
            'error': null,
          };
      await sit(tester);
      await systemBack(tester);
      await tester.tap(find.byKey(LeaveConfirmKeys.leave));
      await tester.pump();
      await tester.pump();
      expect(transport.calls('LeaveTable'), hasLength(1));
      expect(find.text('JOGAR'), findsOneWidget);
    });

    testWidgets('ajustes abertos: fecha só eles', (tester) async {
      await sit(tester);
      await tester.tap(find.byKey(SettingsKeys.open));
      await tester.pump();
      expect(await systemBack(tester), isTrue);
      expect(find.byType(SettingsSheet), findsNothing);
      expect(panel, findsNothing);
      expect(table, findsOneWidget);
    });

    testWidgets('no lobby o voltar segue indo ao sistema', (tester) async {
      await sit(tester);
      transport.push(removedFrame(2, reason: 'afk'));
      await tester.pump();
      expect(find.text('JOGAR'), findsOneWidget);
      expect(await systemBack(tester), isFalse);
    });

    testWidgets('confirmação aberta não sobrevive à mesa', (tester) async {
      await sit(tester);
      await systemBack(tester);
      transport.push(removedFrame(2, reason: 'afk'));
      await tester.pump();
      transport.push(snapshotFrame(3));
      await tester.pump();
      expect(table, findsOneWidget);
      expect(panel, findsNothing);
    });

    testWidgets('conexão encerrada pelo servidor: o voltar vai ao sistema',
        (tester) async {
      await sit(tester);
      transport.push(noticeFrame('SessionReplaced'));
      await tester.pump();
      await tester.pump();
      expect(hub.status, HubStatus.closed);
      expect(await systemBack(tester), isFalse);
      expect(panel, findsNothing);
    });

    testWidgets('aviso de sessão encerrada: o voltar vai ao sistema',
        (tester) async {
      final api = FakeAuthApi()
        ..script.add(
          const AuthException(AuthFailure.invalidRefresh, status: 401),
        );
      final now = DateTime.utc(2026, 12, 16, 12);
      final session = AuthSession(
        api: api,
        store: MemoryTokenStore(
          tokens:
              fakeTokens(100, expiresAt: now.millisecondsSinceEpoch + 5000),
        ),
        platform: 'android',
        appVersion: '1',
        now: () => now,
      );
      addTearDown(session.dispose);
      await sit(tester, auth: session);
      await tester.runAsync(() async {
        try {
          await session.accessToken();
        } on Object {
          // a recusa é o que põe o aviso na tela
        }
      });
      await tester.pump();
      expect(find.byKey(kAuthNoticeKey), findsOneWidget);
      expect(await systemBack(tester), isFalse);
      expect(panel, findsNothing);
    });
  });

  group('sheets da mesa', () {
    void phone(WidgetTester tester) =>
        useScreen(tester, logical: const Size(360, 640), dpr: 2);

    testWidgets('sheet de aposta: o voltar fecha só ele', (tester) async {
      phone(tester);
      final commands = FakeCommands();
      await tester.pumpWidget(
        actionHarness(
          state: myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
          commands: commands,
          onLeave: () {},
          route: true,
        ),
      );
      await tester.pump();
      await tester.tap(find.byKey(ActionKeysUi.bet));
      await tester.pump();
      expect(find.byKey(SheetKeys.bet), findsOneWidget);

      expect(await systemBack(tester), isTrue);
      expect(find.byKey(SheetKeys.bet), findsNothing);
      expect(panel, findsNothing);
      // sem sheet, o seguinte abre a confirmação
      expect(await systemBack(tester), isTrue);
      expect(panel, findsOneWidget);
      expect(commands.sent, isEmpty);
    });

    testWidgets('recompra: a oferta não se dispensa e o app não fecha',
        (tester) async {
      phone(tester);
      var left = 0;
      final commands = FakeCommands();
      final base = bettingState();
      await tester.pumpWidget(
        actionHarness(
          state: base.copyWith(
            view: base.view.copyWith(phase: 'WaitingForPlayers', turn: null),
            rebuyOffer: const RebuyOfferPayload(
              deadline: 1796320871000,
              min: 200,
              max: 1000,
              walletBalance: 3150,
            ),
          ),
          commands: commands,
          onLeave: () => left++,
          route: true,
        ),
      );
      await tester.pump();
      expect(await systemBack(tester), isTrue);
      expect(find.byKey(SheetKeys.rebuy), findsOneWidget);
      expect(panel, findsNothing);
      expect(left, 0);
      expect(commands.sent, isEmpty);
    });

    testWidgets('já saindo (sem onLeave): nem confirmação nem fechar o app',
        (tester) async {
      phone(tester);
      await tester.pumpWidget(
        actionHarness(state: bettingState(), route: true),
      );
      await tester.pump();
      expect(await systemBack(tester), isTrue);
      expect(panel, findsNothing);
    });

    testWidgets('sincronizando a mesa: mesma confirmação', (tester) async {
      phone(tester);
      await tester.pumpWidget(
        actionHarness(state: null, onLeave: () {}, route: true),
      );
      await tester.pump();
      expect(find.byKey(const Key('table-loading')), findsOneWidget);
      expect(await systemBack(tester), isTrue);
      expect(panel, findsOneWidget);
    });
  });
}
