import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/lifecycle/lifecycle_host.dart';
import 'package:limiar/core/lifecycle/terminal_screen.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';

import '../../support/hub_fakes.dart';

/// M3-T17 (docs/05 §4.3): `SessionReplaced` e `ClientOutdated` viram tela cheia e **não**
/// reconectam sozinhos; só o `JOGAR AQUI` (e só no `SessionReplaced`) volta a conectar.
void main() {
  late FakeTransport transport;
  late HubClient hub;
  var underneathTaps = 0;

  setUp(() async {
    underneathTaps = 0;
    transport = FakeTransport();
    hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
  });

  tearDown(() => hub.dispose());

  Future<void> open(
    WidgetTester tester, {
    Widget? child,
    Size size = const Size(360, 640),
  }) async {
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = size;
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: MediaQueryData(size: size),
          child: LifecycleHost(
            hub: hub,
            child: child ??
                GestureDetector(
                  behavior: HitTestBehavior.opaque,
                  onTap: () => underneathTaps++,
                  child: const ColoredBox(color: Color(0xFF000000)),
                ),
          ),
        ),
      ),
    );
  }

  testWidgets('SessionReplaced: tela com texto e JOGAR AQUI, sem reconectar', (
    tester,
  ) async {
    await open(tester);
    expect(find.byKey(kTerminalScreenKey), findsNothing);

    transport.push(noticeFrame('SessionReplaced'));
    await tester.pump();
    expect(hub.status, HubStatus.closed);
    expect(hub.closeReason, HubCloseReason.sessionReplaced);
    expect(find.text(kSessionReplacedTitle), findsOneWidget);
    expect(find.text(kSessionReplacedText), findsOneWidget);
    expect(find.text(kSessionReplacedAction), findsOneWidget);
    expect(find.text(kReconnectingText), findsNothing);

    // Nada reconecta sozinho, nem depois de todo o backoff.
    await tester.pump(const Duration(seconds: 60));
    expect(transport.connectCalls, 1);
    expect(hub.status, HubStatus.closed);
    expect(find.byKey(kTerminalScreenKey), findsOneWidget);
  });

  testWidgets('a tela terminal engole o toque: nada por baixo reage', (
    tester,
  ) async {
    await open(tester);
    await tester.tap(find.byType(ColoredBox).first);
    expect(underneathTaps, 1, reason: 'sem a tela, o toque chega');

    transport.push(noticeFrame('SessionReplaced'));
    await tester.pump();
    await tester.tapAt(const Offset(10, 10));
    expect(underneathTaps, 1, reason: 'com a tela, o toque para nela');
  });

  testWidgets('JOGAR AQUI reconecta (por escolha do jogador) e a tela some', (
    tester,
  ) async {
    await open(tester);
    transport.push(noticeFrame('SessionReplaced'));
    await tester.pump();

    await tester.tap(find.byKey(kTerminalActionKey));
    await tester.pump();
    expect(transport.connectCalls, 2);
    expect(hub.status, HubStatus.connected);
    expect(hub.closeReason, isNull);
    expect(find.byKey(kTerminalScreenKey), findsNothing);
  });

  testWidgets('ClientOutdated: tela com texto e sem botão; nunca reconecta', (
    tester,
  ) async {
    await open(tester);
    transport.push(noticeFrame('ClientOutdated'));
    await tester.pump();
    expect(hub.closeReason, HubCloseReason.clientOutdated);
    expect(find.text(kClientOutdatedTitle), findsOneWidget);
    expect(find.text(kClientOutdatedText), findsOneWidget);
    expect(find.byKey(kTerminalActionKey), findsNothing);
    expect(find.text(kSessionReplacedAction), findsNothing);

    await tester.pump(const Duration(seconds: 60));
    expect(transport.connectCalls, 1);
    expect(hub.status, HubStatus.closed);
    expect(find.byKey(kTerminalScreenKey), findsOneWidget);
  });

  testWidgets(
    'depois do JOGAR AQUI, a mesa velha é conferida: NOT_SEATED volta ao lobby com o aviso',
    (tester) async {
      transport.autoReply['Resync'] = (_) => <String, dynamic>{
            'ok': false,
            'commandId': '00000000-0000-0000-0000-000000000000',
            'error': <String, dynamic>{
              'code': ErrorCodes.notSeated,
              'message': 'x',
            },
          };
      await open(
        tester,
        size: const Size(540, 1000),
        child: Builder(builder: (_) => LobbyFlow(hub: hub)),
      );
      transport.push(snapshotFrame(1));
      await tester.pump();
      expect(find.byKey(const Key('table-screen')), findsOneWidget);

      // O jogador saiu da mesa por AFK enquanto o outro aparelho tinha a sessão.
      transport.push(noticeFrame('SessionReplaced'));
      await tester.pump();
      await tester.tap(find.byKey(kTerminalActionKey));
      await tester.pump();
      await tester.pump();

      expect(transport.calls('Resync'), hasLength(1));
      expect(find.byKey(kTerminalScreenKey), findsNothing);
      expect(find.byKey(const Key('table-screen')), findsNothing);
      expect(find.text('JOGAR'), findsOneWidget);
      expect(find.text('Você não está mais nessa mesa.'), findsOneWidget);
    },
  );
}
