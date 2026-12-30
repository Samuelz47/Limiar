import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_controller.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/lobby/queue_screen.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

import '../../support/hub_fakes.dart';

Map<String, dynamic> ok() => <String, dynamic>{
  'ok': true,
  'commandId': 'c',
  'stateVersion': 1,
  'error': null,
};

Map<String, dynamic> fail(String code) => <String, dynamic>{
  'ok': false,
  'commandId': 'c',
  'error': <String, dynamic>{'code': code, 'message': 'x'},
};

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

  Future<void> open(WidgetTester tester) async {
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: Builder(
          builder: (context) => MediaQuery.fromView(
            view: View.of(context),
            child: LobbyFlow(hub: hub),
          ),
        ),
      ),
    );
  }

  Future<void> tapText(WidgetTester tester, String text) async {
    await tester.tap(find.text(text));
    await tester.pump();
  }

  /// Botão voltar da barra superior da mesa: abre a confirmação (`docs/05` §4.4, P-54) e `SAIR`
  /// envia o `LeaveTable`.
  Future<void> tapBack(WidgetTester tester) async {
    await tester.tap(find.byKey(kTableBackKey));
    await tester.pump();
    await tester.tap(find.byKey(LeaveConfirmKeys.leave));
    await tester.pump();
  }

  /// Senta numa mesa com mão em curso (jogador no assento 0). Sem `leaveAfterHand` para exercitar
  /// o fluxo legado de confirmação (`LeaveTable`, P-54); o fluxo protegido da D-305 tem cobertura
  /// dedicada em `mob15_d305_test.dart`.
  Future<void> seat(WidgetTester tester) async {
    final frame = playingFrame(1);
    (frame['payload'] as Map<String, dynamic>).remove('leaveAfterHand');
    transport.push(frame);
    await tester.pump();
  }

  testWidgets('entrar: JOGAR envia tier e buy-in; ack ok mostra a fila', (
    tester,
  ) async {
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Média');
    await tapText(tester, 'Entrar');
    await tester.pump();
    final call = transport.calls('JoinMatchmaking').single.argument;
    expect(call['tier'], 'rookie');
    expect(call['buyIn'], 600);
    expect(find.text('Procurando mesa...'), findsOneWidget);
    expect(find.text('Sair da fila'), findsOneWidget);
    // a tela de procura toma o lugar do lobby, com o verso equipado e o que foi pedido
    expect(find.byType(QueueContent), findsOneWidget);
    expect(find.byType(CardWidget), findsNWidgets(3));
    expect(find.bySemanticsLabel('Entrada de 600 fichas'), findsOneWidget);
    expect(find.text('JOGAR'), findsNothing);
  });

  testWidgets('cancelar volta ao lobby', (tester) async {
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    transport.autoReply['CancelMatchmaking'] = (_) => ok();
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    await tapText(tester, 'Sair da fila');
    await tester.pump();
    expect(transport.calls('CancelMatchmaking'), hasLength(1));
    expect(find.text('JOGAR'), findsOneWidget);
    expect(find.text('Procurando mesa...'), findsNothing);
  });

  testWidgets(
    'sentar mostra a mesa; voltar envia LeaveTable e volta ao lobby',
    (tester) async {
      transport.autoReply['JoinMatchmaking'] = (_) => ok();
      transport.autoReply['LeaveTable'] = (_) => ok();
      await open(tester);
      await tapText(tester, 'JOGAR');
      await tapText(tester, 'Entrar');
      await tester.pump();
      await seat(tester);
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
      await tapBack(tester);
      await tester.pump();
      final leave = transport.calls('LeaveTable').single.argument;
      expect(leave['tableId'], 'tbl_a');
      expect(find.text('JOGAR'), findsOneWidget);
    },
  );

  /// Snapshot real da mesa recém-criada (fixture 20): sentado, sem mão, à espera dos bots.
  Future<void> seatWaiting(WidgetTester tester, {int version = 1}) async {
    transport.push(snapshotFrame(version));
    await tester.pump();
  }

  Future<void> joinWaiting(WidgetTester tester) async {
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Média');
    await tapText(tester, 'Entrar');
    await tester.pump();
    await seatWaiting(tester);
  }

  testWidgets('D-242: sentado sem mão, a procura cobre a mesa até o '
      'HandStarted e não volta entre as mãos', (tester) async {
    await joinWaiting(tester);
    expect(find.byType(QueueContent), findsOneWidget);
    expect(find.bySemanticsLabel('Entrada de 600 fichas'), findsOneWidget);
    await seatWaiting(tester, version: 2); // Resync no meio da espera
    expect(find.byType(QueueContent), findsOneWidget);
    // nenhum toque chega ao `←` da mesa, que está por baixo
    await tester.tapAt(tester.getCenter(find.byKey(kTableBackKey)));
    await tester.pump();
    expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);

    transport.push(<String, dynamic>{
      'type': 'HandStarted',
      'tableId': 'tbl_a',
      'handId': '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f',
      'stateVersion': 3,
      'serverTime': 1796320800000,
      'payload': <String, dynamic>{
        'handNumber': 1,
        'buttonSeat': 0,
        'firstToActSeat': 1,
        'ante': 10,
        'deckCount': 40,
        'participants': <int>[0, 1, 2, 3],
      },
    });
    await tester.pump();
    expect(find.byType(QueueContent), findsNothing);
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    await seatWaiting(tester, version: 4);
    expect(find.byType(QueueContent), findsNothing);
    await tester.pumpWidget(const SizedBox());
    await tester.pump(const Duration(seconds: 5));
  });

  testWidgets(
    'D-242: Sair da fila na espera envia LeaveTable, sem confirmação',
    (tester) async {
      transport.autoReply['LeaveTable'] = (_) => ok();
      await joinWaiting(tester);
      await tapText(tester, 'Sair da fila');
      await tester.pump();
      expect(transport.calls('LeaveTable').single.argument['tableId'], 'tbl_a');
      expect(transport.calls('CancelMatchmaking'), isEmpty);
      expect(find.text('JOGAR'), findsOneWidget);
    },
  );

  testWidgets('D-242: erro ao cancelar aparece na procura', (tester) async {
    transport.autoReply['LeaveTable'] = (_) => fail(ErrorCodes.rateLimited);
    await joinWaiting(tester);
    await tapText(tester, 'Sair da fila');
    await tester.pump();
    expect(find.byType(QueueContent), findsOneWidget);
    expect(
      find.descendant(
        of: find.byType(QueueContent),
        matching: find.text(lobbyErrorText(ErrorCodes.rateLimited)),
      ),
      findsOneWidget,
    );
  });

  testWidgets('D-242: voltar do sistema na espera levanta da mesa', (
    tester,
  ) async {
    transport.autoReply['LeaveTable'] = (_) => ok();
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      WidgetsApp(
        color: const Color(0xFF000000),
        pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
          settings: settings,
          pageBuilder: (context, _, _) => builder(context),
        ),
        home: LobbyFlow(hub: hub),
      ),
    );
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    await seatWaiting(tester);
    await tester.binding.handlePopRoute();
    await tester.pump();
    await tester.pump();
    expect(transport.calls('LeaveTable'), hasLength(1));
    expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('D-242: reabrir o app entre duas mãos mostra a mesa direto', (
    tester,
  ) async {
    await open(tester);
    await seatWaiting(tester);
    expect(find.byType(QueueContent), findsNothing);
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
  });

  testWidgets(
    'P-54: voltar só abre a confirmação; FICAR não envia LeaveTable',
    (tester) async {
      transport.autoReply['JoinMatchmaking'] = (_) => ok();
      transport.autoReply['LeaveTable'] = (_) => ok();
      await open(tester);
      await tapText(tester, 'JOGAR');
      await tapText(tester, 'Entrar');
      await tester.pump();
      await seat(tester);
      await tester.tap(find.byKey(kTableBackKey));
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
      expect(transport.calls('LeaveTable'), isEmpty);
      // toque no véu (um toque atrasado ou repetido): não fecha nem sai
      await tester.tapAt(const Offset(5, 300));
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
      expect(transport.calls('LeaveTable'), isEmpty);
      await tester.tap(find.byKey(LeaveConfirmKeys.stay));
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
      expect(transport.calls('LeaveTable'), isEmpty);
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
    },
  );

  testWidgets('INSUFFICIENT_BALANCE aparece em PT-BR e libera o botão', (
    tester,
  ) async {
    transport.autoReply['JoinMatchmaking'] = (_) =>
        fail(ErrorCodes.insufficientBalance);
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    expect(
      find.text(lobbyErrorText(ErrorCodes.insufficientBalance)),
      findsOneWidget,
    );
    expect(find.textContaining('Fichas insuficientes'), findsOneWidget);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('INVALID_BUYIN aparece em PT-BR', (tester) async {
    transport.autoReply['JoinMatchmaking'] = (_) =>
        fail(ErrorCodes.invalidBuyIn);
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    expect(find.textContaining('Entrada fora dos limites'), findsOneWidget);
  });

  testWidgets('erro de LeaveTable fica na mesa e mostra a mensagem', (
    tester,
  ) async {
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    transport.autoReply['LeaveTable'] = (_) => fail(ErrorCodes.rateLimited);
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    await seat(tester);
    await tapBack(tester);
    await tester.pump();
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    expect(find.byKey(const Key('lobby-error')), findsOneWidget);
  });

  testWidgets('trocar de sala reinicia o buy-in no mínimo', (tester) async {
    transport.autoReply['JoinMatchmaking'] = (_) => ok();
    await open(tester);
    await tester.tap(find.byKey(const Key('lobby-range-next')));
    await tester.pump();
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Entrar');
    await tester.pump();
    final call = transport.calls('JoinMatchmaking').single.argument;
    expect(call['tier'], 'mid');
    expect(call['buyIn'], 1000);
  });

  group('M3-T17: dessincronia', () {
    testWidgets(
      'P-33: Resync → NOT_SEATED descarta a mesa e volta ao lobby com o aviso',
      (tester) async {
        transport.autoReply['JoinMatchmaking'] = (_) => ok();
        await open(tester);
        await tapText(tester, 'JOGAR');
        await tapText(tester, 'Entrar');
        await tester.pump();
        await seat(tester);
        expect(find.byKey(const Key('table-screen')), findsOneWidget);

        // O jogador saiu por AFK offline; o `PlayerRemoved` se perdeu.
        transport.autoReply['Resync'] = (_) => fail(ErrorCodes.notSeated);
        final ack = await tester.runAsync(() => hub.resync('tbl_a'));
        expect(ack!.ok, isFalse);
        await tester.pump();

        expect(find.byKey(const Key('table-screen')), findsNothing);
        expect(find.text('JOGAR'), findsOneWidget);
        expect(find.byKey(const Key('lobby-error')), findsOneWidget);
        expect(find.text(kNotSeatedNotice), findsOneWidget);
      },
    );

    testWidgets('NOT_SEATED de uma mesa que não é a atual não mexe na tela', (
      tester,
    ) async {
      transport.autoReply['JoinMatchmaking'] = (_) => ok();
      await open(tester);
      await tapText(tester, 'JOGAR');
      await tapText(tester, 'Entrar');
      await tester.pump();
      await seat(tester);

      transport.autoReply['Resync'] = (_) => fail(ErrorCodes.notSeated);
      await tester.runAsync(() => hub.resync('tbl_velha'));
      await tester.pump();
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
      expect(find.byKey(const Key('lobby-error')), findsNothing);
    });

    testWidgets(
      'P-33: NOT_SEATED com LeaveTable em andamento volta sem aviso',
      (tester) async {
        transport.autoReply['JoinMatchmaking'] = (_) => ok();
        await open(tester);
        await tapText(tester, 'JOGAR');
        await tapText(tester, 'Entrar');
        await tester.pump();
        await seat(tester);

        // `LeaveTable` fica sem resposta; enquanto isso o `Resync` diz que já saiu.
        await tapBack(tester);
        transport.autoReply['Resync'] = (_) => fail(ErrorCodes.notSeated);
        await tester.runAsync(() => hub.resync('tbl_a'));
        await tester.pump();
        expect(find.text('JOGAR'), findsOneWidget);
        expect(find.byKey(const Key('lobby-error')), findsNothing);
        await tester.pump(kInvokeTimeout); // o `LeaveTable` sem resposta expira
      },
    );

    testWidgets(
      'P-34: snapshot que chegou antes de o fluxo montar → pede Resync e a mesa aparece',
      (tester) async {
        transport.push(snapshotFrame(1)); // ninguém ouvia ainda
        transport.autoReply['Resync'] = (_) => resyncAckFrame(snapshotFrame(2));
        await open(tester);
        await tester.pump();
        await tester.pump();

        expect(transport.calls('Resync'), hasLength(1));
        expect(transport.calls('Resync').single.argument['tableId'], 'tbl_a');
        expect(find.byKey(const Key('table-screen')), findsOneWidget);
        expect(find.text('Sincronizando a mesa...'), findsNothing);
      },
    );

    testWidgets(
      'P-34: o mesmo, mas o servidor diz NOT_SEATED → fica no lobby',
      (tester) async {
        transport.push(snapshotFrame(1));
        transport.autoReply['Resync'] = (_) => fail(ErrorCodes.notSeated);
        await open(tester);
        await tester.pump();
        await tester.pump();

        expect(transport.calls('Resync'), hasLength(1));
        expect(find.byKey(const Key('table-loading')), findsNothing);
        expect(find.text('JOGAR'), findsOneWidget);
      },
    );

    testWidgets('sem snapshot antes, a montagem não pede Resync à toa', (
      tester,
    ) async {
      await open(tester);
      await tester.pump();
      expect(transport.calls('Resync'), isEmpty);
      expect(find.text('JOGAR'), findsOneWidget);
    });
  });
}
