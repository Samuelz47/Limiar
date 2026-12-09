import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/lifecycle/lifecycle_host.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/hub_fakes.dart';

void main() {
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

  Future<void> open(WidgetTester tester, {double textScale = 1.0}) async {
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(360, 640);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: MediaQueryData(
            size: const Size(360, 640),
            textScaler: TextScaler.linear(textScale),
          ),
          child: LifecycleHost(
            hub: hub,
            child: const ColoredBox(color: Color(0xFF000000)),
          ),
        ),
      ),
    );
  }

  testWidgets('MOB-05: banner aparece na queda e some depois do snapshot', (
    tester,
  ) async {
    await open(tester);
    transport.push(snapshotFrame(10));
    await tester.pump();
    expect(find.text(kReconnectingText), findsNothing);

    // A rede cai e a reconexão ainda não conseguiu: banner à vista.
    transport.failNextConnects = 1;
    transport.onConnectFrames.add(snapshotFrame(12));
    transport.drop();
    await tester.pump();
    expect(find.text(kReconnectingText), findsOneWidget);

    // Backoff [0, 1] s: a 2ª tentativa conecta e o snapshot vem junto.
    await tester.pump(const Duration(seconds: 2));
    expect(hub.status, HubStatus.connected);
    expect(hub.lastStateVersion, 12);
    expect(find.text(kReconnectingText), findsNothing);
  });

  testWidgets('MOB-04: o observador do app liga o ciclo de vida ao Resync', (
    tester,
  ) async {
    await open(tester);
    transport.push(snapshotFrame(10));
    transport.autoReply['Resync'] = (_) => resyncAckFrame(snapshotFrame(15));
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.hidden);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.paused);
    await tester.pump(const Duration(seconds: 8));
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.hidden);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await tester.pump();

    expect(transport.calls('Resync'), hasLength(1));
    expect(hub.lastStateVersion, 15);
    expect(find.text(kReconnectingText), findsNothing);
  });

  testWidgets('banner legível com escala de texto 1,3 e sem capturar toque', (
    tester,
  ) async {
    final semantics = tester.ensureSemantics();
    await open(tester, textScale: 1.3);
    transport.failNextConnects = 5;
    transport.drop();
    await tester.pump();

    expect(find.text(kReconnectingText), findsOneWidget);
    expect(tester.takeException(), isNull);
    final panel = tester.getRect(find.byType(PixelPanel));
    expect(panel.left, greaterThanOrEqualTo(0));
    expect(panel.right, lessThanOrEqualTo(360));
    final text = tester.getRect(find.text(kReconnectingText));
    expect(
      text.height,
      greaterThanOrEqualTo(16 * 1.3),
      reason: 'texto escalado',
    );
    final style = tester.widget<Text>(find.text(kReconnectingText)).style!;
    expect(style.fontSize, greaterThanOrEqualTo(12));
    expect(find.byType(IgnorePointer), findsWidgets);
    expect(
      tester.getSemantics(find.bySemanticsLabel(kReconnectingSemantics)),
      matchesSemantics(
        label: kReconnectingSemantics,
        isLiveRegion: true,
      ),
    );
    await hub
        .stop(); // cancela a espera do backoff (o teste não deixa timer pendente)
    semantics.dispose();
  });
}
