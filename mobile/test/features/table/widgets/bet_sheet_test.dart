import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/pixel/pixel_slider.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/action_bar_controller.dart';
import 'package:limiar/features/table/widgets/bet_sheet.dart';

import '../../../support/action_harness.dart';
import '../../../support/pixel_harness.dart';
import '../../../support/table_harness.dart';

String _shown(WidgetTester tester) =>
    tester.widget<PixelDigits>(find.byKey(SheetKeys.value)).text;

/// Sheet de aposta (`docs/05` §4.1): valor, slider de `minBet/minRaiseTo` até `allInAmount`,
/// atalhos e `CONFIRMAR`; os limites vêm do `legal` do servidor.
void main() {
  setUpAll(loadAppFonts);

  Future<FakeCommands> open(
    WidgetTester tester,
    BettingLegalDto legal, {
    double textScale = 1,
  }) async {
    useScreen(
      tester,
      logical: const Size(360, 640),
      dpr: 2,
      safe: const EdgeInsets.only(top: 24),
      textScale: textScale,
    );
    final commands = FakeCommands();
    await tester.pumpWidget(
      actionHarness(
        state: myTurn(bettingState(), phase: 'Betting', legal: legal),
        commands: commands,
      ),
    );
    await tester.pump();
    await tester.tap(find.byKey(ActionKeysUi.bet));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 230)); // o sheet sobe
    expect(tester.takeException(), isNull);
    return commands;
  }

  testWidgets('abre com o mínimo do servidor e tem os atalhos e CONFIRMAR', (
    tester,
  ) async {
    await open(tester, kLegalCheck);
    expect(find.byKey(SheetKeys.bet), findsOneWidget);
    expect(_shown(tester), '10'); // minBet
    expect(find.text('1/2 pote'), findsOneWidget);
    expect(
      find.descendant(
        of: find.byKey(SheetKeys.bet),
        matching: find.text('Pote'),
      ),
      findsOneWidget,
    );
    expect(find.text('All-in'), findsOneWidget);
    expect(find.text('Confirmar'), findsOneWidget);
    // o sheet fica na zona do polegar e o alvo do slider tem >= 48 dp
    expect(
      tester.getSize(find.byKey(SheetKeys.slider)).height,
      greaterThanOrEqualTo(48),
    );
    expect(tester.getRect(find.byKey(SheetKeys.bet)).bottom, lessThan(640));
  });

  testWidgets('arrastar o slider muda o valor dentro de [min, max]', (
    tester,
  ) async {
    await open(tester, kLegalCheck);
    await tester.drag(find.byKey(SheetKeys.slider), const Offset(5000, 0));
    await tester.pump();
    expect(_shown(tester), '590'); // maxRaiseTo, nunca passa
    await tester.drag(find.byKey(SheetKeys.slider), const Offset(-5000, 0));
    await tester.pump();
    expect(_shown(tester), '10'); // minBet, nunca abaixo
    final rect = tester.getRect(find.byKey(SheetKeys.slider));
    await tester.tapAt(Offset(rect.center.dx, rect.center.dy));
    await tester.pump();
    final mid = int.parse(_shown(tester));
    expect(mid, inInclusiveRange(250, 350));
  });

  testWidgets(
    'CONFIRMAR sem aposta na rodada envia bet com o total escolhido',
    (tester) async {
      final cmds = await open(tester, kLegalCheck);
      await tester.drag(find.byKey(SheetKeys.slider), const Offset(5000, 0));
      await tester.pump();
      await tester.tap(find.byKey(SheetKeys.confirm));
      await tester.pump();
      final c = cmds.sent.single;
      expect(c.name, 'placeBet');
      expect(c.args['action'], BetAction.bet);
      expect(c.args['amount'], 590);
      // ack ok fecha o sheet
      await tester.pump();
      expect(find.byKey(SheetKeys.bet), findsNothing);
    },
  );

  testWidgets('com aposta a pagar, o sheet usa minRaiseTo e envia raise', (
    tester,
  ) async {
    final cmds = await open(tester, kLegalCall);
    expect(_shown(tester), '80'); // minRaiseTo
    await tester.tap(find.byKey(SheetKeys.confirm));
    await tester.pump();
    expect(cmds.sent.single.args['action'], BetAction.raise);
    expect(cmds.sent.single.args['amount'], 80);
  });

  testWidgets('ALL-IN: vai ao máximo e CONFIRMAR envia allIn sem valor', (
    tester,
  ) async {
    final cmds = await open(tester, kLegalCheck);
    await tester.tap(find.byKey(SheetKeys.allIn));
    await tester.pump();
    expect(_shown(tester), '590');
    await tester.tap(find.byKey(SheetKeys.confirm));
    await tester.pump();
    expect(cmds.sent.single.args['action'], BetAction.allIn);
    expect(cmds.sent.single.args['amount'], isNull);
  });

  testWidgets('mexer no slider depois do ALL-IN volta a bet/raise', (
    tester,
  ) async {
    final cmds = await open(tester, kLegalCheck);
    await tester.tap(find.byKey(SheetKeys.allIn));
    await tester.pump();
    await tester.drag(find.byKey(SheetKeys.slider), const Offset(-5000, 0));
    await tester.pump();
    await tester.tap(find.byKey(SheetKeys.confirm));
    await tester.pump();
    expect(cmds.sent.single.args['action'], BetAction.bet);
    expect(cmds.sent.single.args['amount'], 10);
  });

  testWidgets('allInAmount nulo (BET-05): ALL-IN desabilitado', (tester) async {
    await open(
      tester,
      const BettingLegalDto(
        canCheck: false,
        callAmount: 40,
        canFold: true,
        minBet: null,
        minRaiseTo: 80,
        maxRaiseTo: 590,
        allInAmount: null,
      ),
    );
    expect(buttonByKey(tester, SheetKeys.allIn).onTap, isNull);
  });

  testWidgets('Legal sem halfPotTo/potTo: os atalhos ficam desabilitados', (
    tester,
  ) async {
    await open(tester, kLegalCheck);
    expect(buttonByKey(tester, SheetKeys.halfPot).onTap, isNull);
    expect(buttonByKey(tester, SheetKeys.fullPot).onTap, isNull);
  });

  testWidgets('1/2 POTE e POTE mandam o amount que veio no legal', (
    tester,
  ) async {
    for (final (key, expected) in <(Key, int)>[
      (SheetKeys.halfPot, 137),
      (SheetKeys.fullPot, 421),
    ]) {
      await tester.pumpWidget(const SizedBox());
      final cmds = await open(tester, kLegalShortcuts);
      await tester.tap(find.byKey(key));
      await tester.pump();
      expect(_shown(tester), '$expected');
      await tester.tap(find.byKey(SheetKeys.confirm));
      await tester.pump();
      expect(cmds.sent.single.args['action'], BetAction.raise);
      expect(cmds.sent.single.args['amount'], expected);
    }
  });

  testWidgets(
    'só resta o all-in: mostra o valor do servidor e confirma allIn',
    (tester) async {
      final cmds = await open(
        tester,
        const BettingLegalDto(
          canCheck: true,
          callAmount: 0,
          canFold: false,
          minBet: null,
          minRaiseTo: null,
          maxRaiseTo: null,
          allInAmount: 8,
        ),
      );
      expect(_shown(tester), '8');
      expect(
        tester.widget<PixelSlider>(find.byKey(SheetKeys.slider)).onChanged,
        isNull,
      );
      await tester.tap(find.byKey(SheetKeys.confirm));
      await tester.pump();
      expect(cmds.sent.single.args['action'], BetAction.allIn);
    },
  );

  testWidgets('− e + andam um ante, sem sair da faixa do servidor', (
    tester,
  ) async {
    await open(tester, kLegalCheck); // ante 10, de 10 a 590
    expect(buttonByKey(tester, SheetKeys.minus).onTap, isNull);
    await tester.tap(find.byKey(SheetKeys.plus));
    await tester.pump();
    expect(_shown(tester), '20');
    await tester.tap(find.byKey(SheetKeys.minus));
    await tester.pump();
    expect(_shown(tester), '10');
    await tester.drag(find.byKey(SheetKeys.slider), const Offset(5000, 0));
    await tester.pump();
    expect(buttonByKey(tester, SheetKeys.plus).onTap, isNull);
  });

  testWidgets('o X fecha o sheet sem enviar nada', (tester) async {
    final cmds = await open(tester, kLegalCheck);
    await tester.tap(find.byKey(SheetKeys.close));
    await tester.pump();
    expect(find.byKey(SheetKeys.bet), findsNothing);
    expect(cmds.sent, isEmpty);
  });

  testWidgets('os atalhos mostram o valor do servidor e o escolhido acende', (
    tester,
  ) async {
    await open(tester, kLegalShortcuts);
    expect(buttonByKey(tester, SheetKeys.halfPot).amount, 137);
    expect(buttonByKey(tester, SheetKeys.fullPot).amount, 421);
    await tester.tap(find.byKey(SheetKeys.halfPot));
    await tester.pump();
    expect(buttonByKey(tester, SheetKeys.halfPot).selected, isTrue);
    expect(buttonByKey(tester, SheetKeys.fullPot).selected, isFalse);
    await tester.tap(find.byKey(SheetKeys.allIn));
    await tester.pump();
    expect(buttonByKey(tester, SheetKeys.allIn).selected, isTrue);
    expect(find.text('Confirmar all-in'), findsOneWidget);
  });

  testWidgets('arrastar para baixo fecha o sheet', (tester) async {
    await open(tester, kLegalCheck);
    await tester.drag(find.byKey(SheetKeys.value), const Offset(0, 120));
    await tester.pump();
    expect(find.byKey(SheetKeys.bet), findsNothing);
  });

  testWidgets('tocar no véu fecha o sheet sem enviar nada', (tester) async {
    final cmds = await open(tester, kLegalCheck);
    await tester.tapAt(const Offset(180, 120));
    await tester.pump();
    expect(find.byKey(SheetKeys.bet), findsNothing);
    expect(cmds.sent, isEmpty);
  });

  testWidgets('ack com erro mantém o sheet aberto e mostra o toast', (
    tester,
  ) async {
    final cmds = await open(tester, kLegalCheck);
    cmds.nextAck = (id) => cmds.failure(id, ErrorCodes.invalidAmount);
    await tester.tap(find.byKey(SheetKeys.confirm));
    await tester.pump();
    await tester.pump();
    expect(find.byKey(SheetKeys.bet), findsOneWidget);
    expect(find.textContaining('Valor inválido'), findsOneWidget);
    await tester.pump(const Duration(seconds: 3));
  });

  testWidgets('texto 1,3 sem overflow', (tester) async {
    await open(tester, kLegalCall, textScale: 1.3);
    expect(find.byKey(SheetKeys.bet), findsOneWidget);
  });

  group('BetSheet isolado: atalhos com valor pronto', () {
    Widget sheet({int? half, int? pot, void Function(BetAction, int?)? on}) =>
        pixelHarness(
          Builder(
            builder: (context) => SizedBox(
              width: MediaQuery.sizeOf(context).width,
              child: BetSheet(
                legal: kLegalCheck,
                halfPotTo: half,
                potTo: pot,
                onClose: () {},
                onConfirm: on ?? (_, __) {},
              ),
            ),
          ),
        );

    testWidgets('com valores do servidor dentro da faixa, os atalhos ligam', (
      tester,
    ) async {
      useArtScale(tester, 4, dpr: 2, heightAp: 300);
      BetAction? action;
      int? amount;
      await tester.pumpWidget(
        sheet(
          half: 120,
          pot: 240,
          on: (a, v) {
            action = a;
            amount = v;
          },
        ),
      );
      await tester.tap(find.byKey(SheetKeys.halfPot));
      await tester.pump();
      expect(_shown(tester), '120');
      await tester.tap(find.byKey(SheetKeys.fullPot));
      await tester.pump();
      expect(_shown(tester), '240');
      await tester.tap(find.byKey(SheetKeys.confirm));
      expect(action, BetAction.bet);
      expect(amount, 240);
    });

    testWidgets('valor fora da faixa do servidor mantém o atalho desligado', (
      tester,
    ) async {
      useArtScale(tester, 4, dpr: 2, heightAp: 300);
      await tester.pumpWidget(sheet(half: 5, pot: 9999));
      expect(buttonByKey(tester, SheetKeys.halfPot).onTap, isNull);
      expect(buttonByKey(tester, SheetKeys.fullPot).onTap, isNull);
    });
  });

  group('recompra (RebuyOffer)', () {
    Future<FakeCommands> openOffer(
      WidgetTester tester, {
      VoidCallback? onLeave,
      double textScale = 1,
      int walletBalance = 3150,
    }) async {
      useScreen(
        tester,
        logical: const Size(360, 640),
        dpr: 2,
        safe: const EdgeInsets.only(top: 24),
        textScale: textScale,
      );
      final base = bettingState();
      final s = base.copyWith(
        view: base.view.copyWith(phase: 'WaitingForPlayers', turn: null),
        rebuyOffer: RebuyOfferPayload(
          deadline: 1796320871000,
          min: 200,
          max: 1000,
          walletBalance: walletBalance,
        ),
      );
      final commands = FakeCommands();
      await tester.pumpWidget(
        actionHarness(state: s, commands: commands, onLeave: onLeave),
      );
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 230)); // o sheet sobe
      expect(tester.takeException(), isNull);
      return commands;
    }

    testWidgets('slider de min a max; RECOMPRAR envia Rebuy', (tester) async {
      final cmds = await openOffer(tester);
      expect(find.byKey(SheetKeys.rebuy), findsOneWidget);
      expect(_shown(tester), '200');
      await tester.drag(find.byKey(SheetKeys.slider), const Offset(5000, 0));
      await tester.pump();
      expect(_shown(tester), '1000');
      await tester.tap(find.byKey(SheetKeys.rebuyConfirm));
      await tester.pump();
      expect(cmds.sent.single.name, 'rebuy');
      expect(cmds.sent.single.args['amount'], 1000);
    });

    testWidgets('D-244: o slider para no saldo, que aparece no sheet', (
      tester,
    ) async {
      final cmds = await openOffer(tester, walletBalance: 213);
      expect(find.text('Saldo: 213'), findsOneWidget);
      await tester.drag(find.byKey(SheetKeys.slider), const Offset(5000, 0));
      await tester.pump();
      expect(_shown(tester), '213');
      await tester.tap(find.byKey(SheetKeys.rebuyConfirm));
      await tester.pump();
      expect(cmds.sent.single.args['amount'], 213);
    });

    testWidgets('D-244: saldo igual ao mínimo ainda recompra', (tester) async {
      final cmds = await openOffer(tester, walletBalance: 200);
      await tester.tap(find.byKey(SheetKeys.rebuyConfirm));
      await tester.pump();
      expect(cmds.sent.single.args['amount'], 200);
    });

    testWidgets('D-244: saldo abaixo do mínimo avisa e só deixa SAIR', (
      tester,
    ) async {
      var left = 0;
      final cmds = await openOffer(
        tester,
        walletBalance: 199,
        textScale: 1.3,
        onLeave: () => left++,
      );
      expect(find.text('Saldo: 199. A recompra mínima é 200.'), findsOneWidget);
      expect(buttonByKey(tester, SheetKeys.rebuyConfirm).onTap, isNull);
      await tester.tap(find.byKey(SheetKeys.rebuyLeave));
      expect(left, 1);
      expect(cmds.sent, isEmpty);
    });

    for (final (reason, code, text) in <(String?, String, String)>[
      (
        ErrorReasons.rebuyPending,
        ErrorCodes.serverDraining,
        'A recompra não entrou na mesa. Se o valor saiu da carteira, '
            'ele volta sozinho.',
      ),
      (
        ErrorReasons.tableSuspended,
        ErrorCodes.serverDraining,
        'Esta mesa vai encerrar. Não há recompra nela.',
      ),
      (
        'MOTIVO_NOVO',
        ErrorCodes.serverDraining,
        'Servidor em manutenção. Tente em instantes.',
      ),
      (null, ErrorCodes.insufficientBalance, 'Fichas insuficientes.'),
    ]) {
      testWidgets('recompra recusada com reason $reason: texto certo', (
        tester,
      ) async {
        final cmds = await openOffer(tester);
        cmds.nextAck = (id) => cmds.failure(id, code, reason: reason);
        await tester.tap(find.byKey(SheetKeys.rebuyConfirm));
        await tester.pump();
        await tester.pump();
        expect(find.text(text), findsOneWidget);
        await tester.pump(kReasonToastDuration);
        expect(find.text(text), findsNothing);
      });
    }

    testWidgets('SAIR chama o LeaveTable; sem onLeave fica desabilitado', (
      tester,
    ) async {
      var left = 0;
      await openOffer(tester, onLeave: () => left++);
      await tester.tap(find.byKey(SheetKeys.rebuyLeave));
      expect(left, 1);
      await tester.pumpWidget(const SizedBox());
      await openOffer(tester);
      expect(buttonByKey(tester, SheetKeys.rebuyLeave).onTap, isNull);
    });

    testWidgets('texto 1,3 sem overflow', (tester) async {
      await openOffer(tester, textScale: 1.3);
      expect(find.byKey(SheetKeys.rebuy), findsOneWidget);
    });
  });
}
