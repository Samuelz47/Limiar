import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/limiar_app.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/table_notice_host.dart';
import 'package:limiar/features/lobby/table_notices.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

import '../../support/age_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/table_harness.dart';

/// `ServerNotice` da mesa (`docs/05` §4.3, `docs/03` §3.6 regra 9).
void main() {
  setUpAll(loadAppFonts);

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

  final panel = find.byKey(TableNoticeKeys.panel);
  final table = find.byKey(const Key('table-screen'));
  final suspended = find.text(tableNoticeText(TableNotice.suspended).title);
  final draining = find.text(tableNoticeText(TableNotice.draining).title);

  Map<String, dynamic> notice(String code, {String tableId = 'tbl_a'}) =>
      noticeFrame(
        'ServerNotice',
        payload: <String, dynamic>{'code': code, 'message': 'x'},
      )..['tableId'] = tableId;

  Future<void> start(
    WidgetTester tester, {
    Size size = const Size(540, 1000),
    double dpr = 1,
    double textScale = 1,
    EdgeInsets safe = EdgeInsets.zero,
  }) async {
    useScreen(
      tester,
      logical: size,
      dpr: dpr,
      safe: safe,
      textScale: textScale,
    );
    await tester.pumpWidget(LimiarApp(hub: hub, age: openAge()));
    await tester.pump();
  }

  Future<void> sit(WidgetTester tester) async {
    await start(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    expect(table, findsOneWidget);
  }

  Future<void> push(WidgetTester tester, Map<String, dynamic> frame) async {
    transport.push(frame);
    await tester.pump();
  }

  Future<void> dismiss(WidgetTester tester) async {
    await tester.tap(find.byKey(TableNoticeKeys.ok));
    await tester.pump();
  }

  testWidgets('mesa suspensa: aparece uma vez, mesmo repetido', (tester) async {
    await sit(tester);
    await push(tester, notice(NoticeCodes.tableSuspended));
    await push(tester, notice(NoticeCodes.tableSuspended));
    expect(suspended, findsOneWidget);
    await dismiss(tester);
    expect(panel, findsNothing);
    await push(tester, notice(NoticeCodes.tableSuspended));
    expect(panel, findsNothing);
    expect(table, findsOneWidget);
    // o aviso não manda nada ao servidor
    expect(transport.invocations, isEmpty);
  });

  testWidgets('aviso de outra mesa e código desconhecido: ignorados', (
    tester,
  ) async {
    await sit(tester);
    await push(tester, notice(NoticeCodes.tableSuspended, tableId: 'tbl_b'));
    await push(tester, notice('CODIGO_NOVO'));
    expect(panel, findsNothing);
  });

  testWidgets(
    'aviso antes de o app existir, logo depois do snapshot: aparece',
    (tester) async {
      transport.autoReply['Resync'] = (_) => resyncAckFrame(snapshotFrame(1));
      transport.push(snapshotFrame(1));
      transport.push(notice(NoticeCodes.tableSuspended));
      await start(tester);
      await tester.pump();
      expect(table, findsOneWidget);
      expect(suspended, findsOneWidget);
      await dismiss(tester);
      expect(panel, findsNothing);
    },
  );

  testWidgets('reconexão repete snapshot e aviso: não aparece de novo', (
    tester,
  ) async {
    await sit(tester);
    await push(tester, notice(NoticeCodes.tableSuspended));
    await dismiss(tester);
    transport.onConnectFrames
      ..add(snapshotFrame(2))
      ..add(notice(NoticeCodes.tableSuspended));
    transport.drop();
    await tester.pump(const Duration(milliseconds: 10));
    await tester.pump();
    expect(hub.status, HubStatus.connected);
    expect(panel, findsNothing);
  });

  testWidgets('o aviso continua no lobby depois do PlayerRemoved', (
    tester,
  ) async {
    await sit(tester);
    await push(tester, notice(NoticeCodes.tableSuspended));
    await push(tester, removedFrame(2));
    expect(table, findsNothing);
    expect(suspended, findsOneWidget);
    await dismiss(tester);
    expect(panel, findsNothing);
  });

  testWidgets('o voltar do sistema só fecha o aviso', (tester) async {
    await sit(tester);
    await push(tester, notice(NoticeCodes.tableSuspended));
    expect(await tester.binding.handlePopRoute(), isTrue);
    await tester.pump();
    expect(panel, findsNothing);
    expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
    expect(table, findsOneWidget);
  });

  testWidgets('manutenção: uma vez na mesa; nada no lobby', (tester) async {
    await start(tester);
    await push(tester, notice(NoticeCodes.draining, tableId: ''));
    expect(panel, findsNothing);

    await push(tester, snapshotFrame(1));
    expect(panel, findsNothing);
    await push(tester, notice(NoticeCodes.draining, tableId: ''));
    expect(draining, findsOneWidget);
    await dismiss(tester);
    await push(tester, notice(NoticeCodes.draining, tableId: ''));
    expect(panel, findsNothing);
  });

  testWidgets(
    'suspensão depois da manutenção troca o texto, sem voltar atrás',
    (tester) async {
      await sit(tester);
      await push(tester, notice(NoticeCodes.draining, tableId: ''));
      await push(tester, notice(NoticeCodes.tableSuspended));
      expect(suspended, findsOneWidget);
      expect(draining, findsNothing);
      await dismiss(tester);
      await push(tester, notice(NoticeCodes.draining, tableId: ''));
      expect(panel, findsNothing);
    },
  );

  const screens = <(String, Size, double, EdgeInsets)>[
    ('360x640', Size(360, 640), 2, EdgeInsets.only(top: 24)),
    ('430x932', Size(430, 932), 3, EdgeInsets.only(top: 47, bottom: 34)),
  ];
  for (final (name, size, dpr, safe) in screens) {
    for (final textScale in <double>[1.0, 1.3]) {
      final scaleName = textScale == 1.0 ? '1_0' : '1_3';
      testWidgets('golden da mesa suspensa em $name, texto $textScale', (
        tester,
      ) async {
        await start(
          tester,
          size: size,
          dpr: dpr,
          safe: safe,
          textScale: textScale,
        );
        await push(tester, snapshotFrame(1));
        await push(tester, notice(NoticeCodes.tableSuspended));
        await settleImages(tester);
        expect(tester.takeException(), isNull);
        await expectLater(
          find.byType(LimiarApp),
          matchesGoldenFile(
            'goldens/mesa_suspensa_${name}_texto$scaleName.png',
          ),
        );
      });
    }
  }
}
