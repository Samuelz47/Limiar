import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/action_bar_controller.dart';

import '../../../support/action_harness.dart';
import '../../../support/contrast.dart';
import '../../../support/table_harness.dart';

/// Barra de ações por fase (`docs/05` §4.1) e DoD da M3-T8: os botões só habilitam pelo `legal`
/// do servidor; `legal: null` não habilita nada.
void main() {
  setUpAll(loadAppFonts);

  Future<FakeCommands> open(
    WidgetTester tester,
    TableState state, {
    VoidCallback? onLeave,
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
      actionHarness(state: state, commands: commands, onLeave: onLeave),
    );
    await tester.pump();
    expect(tester.takeException(), isNull);
    return commands;
  }

  group('fases (docs/05 §4.1)', () {
    testWidgets('esperando (vez de outro): nenhum botão', (tester) async {
      await open(tester, hitOrStayState());
      expect(find.byType(ActionButton), findsNothing);
    });

    testWidgets(
      'Betting, toCall == 0: PASSAR e APOSTAR, sem DESISTIR (D-006)',
      (tester) async {
        await open(
          tester,
          myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
        );
        expect(find.text('PASSAR'), findsOneWidget);
        expect(find.text('APOSTAR'), findsOneWidget);
        expect(find.text('DESISTIR'), findsNothing);
        expect(find.text('AUMENTAR'), findsNothing);
        expect(enabledButtons(tester), hasLength(2));
      },
    );

    testWidgets('Betting, toCall > 0: DESISTIR, PAGAR {x} e AUMENTAR', (
      tester,
    ) async {
      await open(
        tester,
        myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
      );
      expect(find.text('DESISTIR'), findsOneWidget);
      expect(find.text('PAGAR 40'), findsOneWidget);
      expect(find.text('AUMENTAR'), findsOneWidget);
      expect(find.text('PASSAR'), findsNothing);
      expect(enabledButtons(tester), hasLength(3));
    });

    testWidgets('HitOrStay: PUXAR e PARAR grandes, 50/50', (tester) async {
      await open(
        tester,
        myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
      );
      final hit = tester.getRect(find.byKey(ActionKeysUi.hit));
      final stay = tester.getRect(find.byKey(ActionKeysUi.stay));
      expect(hit.width, closeTo(stay.width, 0.01));
      expect(hit.height, greaterThanOrEqualTo(48));
      expect(buttonByKey(tester, ActionKeysUi.hit).large, isTrue);
      expect(find.text('PUXAR'), findsOneWidget);
      expect(find.text('PARAR'), findsOneWidget);
    });

    testWidgets('ChoosingReveal: MOSTRAR desabilitado até tocar numa carta', (
      tester,
    ) async {
      await open(tester, choosingState());
      expect(find.text('MOSTRAR'), findsOneWidget);
      expect(buttonByKey(tester, ActionKeysUi.reveal).onTap, isNull);
      await tester.tap(find.byKey(cardTouchKey(1)));
      await tester.pump();
      expect(buttonByKey(tester, ActionKeysUi.reveal).onTap, isNotNull);
    });

    testWidgets('fim da mão e espera: a barra fica sem botões (P-54, D-049)', (
      tester,
    ) async {
      for (final phase in <String>['Showdown', 'Payout', 'WaitingForPlayers']) {
        final base = bettingState();
        await open(
          tester,
          base.copyWith(view: base.view.copyWith(phase: phase, turn: null)),
        );
        expect(find.byType(ActionButton), findsNothing, reason: phase);
        expect(find.text('SAIR DA MESA'), findsNothing, reason: phase);
        await tester.pumpWidget(const SizedBox());
      }
    });

    testWidgets('layout sem overflow com texto 1,3 em cada fase', (
      tester,
    ) async {
      for (final s in <TableState>[
        myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
        myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
        myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
        choosingState(),
      ]) {
        await open(tester, s, textScale: 1.3);
        await tester.pumpWidget(const SizedBox());
      }
    });
  });

  group('só o legal do servidor habilita (regra de ouro 1)', () {
    testWidgets('Betting com legal: null → nada habilitado', (tester) async {
      await open(tester, myTurn(bettingState(), phase: 'Betting', legal: null));
      expect(find.byType(ActionButton), findsWidgets);
      expect(enabledButtons(tester), isEmpty);
    });

    testWidgets('HitOrStay com legal: null → nada habilitado', (tester) async {
      await open(
        tester,
        myTurn(hitOrStayState(), phase: 'HitOrStay', legal: null),
      );
      expect(find.byType(ActionButton), findsNWidgets(2));
      expect(enabledButtons(tester), isEmpty);
    });

    testWidgets('legal de outro tipo para a fase → nada habilitado', (
      tester,
    ) async {
      await open(
        tester,
        myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalCheck),
      );
      expect(enabledButtons(tester), isEmpty);
      await tester.pumpWidget(const SizedBox());
      await open(
        tester,
        myTurn(bettingState(), phase: 'Betting', legal: kLegalHit),
      );
      expect(enabledButtons(tester), isEmpty);
    });

    testWidgets('canHit: false desliga PUXAR e mantém PARAR', (tester) async {
      await open(
        tester,
        myTurn(
          hitOrStayState(),
          phase: 'HitOrStay',
          legal: const HitOrStayLegalDto(canHit: false, canStay: true),
        ),
      );
      expect(buttonByKey(tester, ActionKeysUi.hit).onTap, isNull);
      expect(buttonByKey(tester, ActionKeysUi.stay).onTap, isNotNull);
    });

    testWidgets('canFold: false desliga DESISTIR', (tester) async {
      await open(
        tester,
        myTurn(
          bettingState(),
          phase: 'Betting',
          legal: const BettingLegalDto(
            canCheck: false,
            callAmount: 30,
            canFold: false,
            minBet: null,
            minRaiseTo: null,
            maxRaiseTo: null,
            allInAmount: null,
          ),
        ),
      );
      expect(buttonByKey(tester, ActionKeysUi.fold).onTap, isNull);
      expect(buttonByKey(tester, ActionKeysUi.call).onTap, isNotNull);
      // sem faixa de aposta nem all-in, AUMENTAR não abre nada
      expect(buttonByKey(tester, ActionKeysUi.bet).onTap, isNull);
    });

    testWidgets('sem faixa de aposta mas com all-in, APOSTAR abre o sheet', (
      tester,
    ) async {
      await open(
        tester,
        myTurn(
          bettingState(),
          phase: 'Betting',
          legal: const BettingLegalDto(
            canCheck: true,
            callAmount: 0,
            canFold: false,
            minBet: null,
            minRaiseTo: null,
            maxRaiseTo: null,
            allInAmount: 8,
          ),
        ),
      );
      expect(buttonByKey(tester, ActionKeysUi.bet).onTap, isNotNull);
    });

    testWidgets('com a comunicação indisponível, o toque não envia nada', (
      tester,
    ) async {
      useScreen(tester, logical: const Size(360, 640), dpr: 2);
      await tester.pumpWidget(
        actionHarness(
          state: myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
          commands: null,
        ),
      );
      await tester.pump();
      await tester.tap(find.byKey(ActionKeysUi.hit));
      await tester.pump();
      expect(tester.takeException(), isNull);
    });
  });

  group('envio de comandos', () {
    testWidgets('PASSAR → PlaceBet check com tableId, handId e turnId', (
      tester,
    ) async {
      final s = myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck);
      final cmds = await open(tester, s);
      await tester.tap(find.byKey(ActionKeysUi.check));
      await tester.pump();
      expect(cmds.sent, hasLength(1));
      final c = cmds.sent.single;
      expect(c.name, 'placeBet');
      expect(c.args['action'], BetAction.check);
      expect(c.args['amount'], isNull);
      expect(c.args['turnId'], 77);
      expect(c.args['tableId'], s.tableId);
      expect(c.args['handId'], s.handId);
      expect(c.commandId, isNotEmpty);
    });

    testWidgets('DESISTIR e PAGAR enviam fold e call', (tester) async {
      final s = myTurn(bettingState(), phase: 'Betting', legal: kLegalCall);
      final cmds = await open(tester, s);
      await tester.tap(find.byKey(ActionKeysUi.fold));
      await tester.pump();
      expect(cmds.sent.last.args['action'], BetAction.fold);
      // novo turno aberto: a UI libera de novo
      await tester.pumpWidget(const SizedBox());
      final cmds2 = await open(tester, s);
      await tester.tap(find.byKey(ActionKeysUi.call));
      await tester.pump();
      expect(cmds2.sent.single.args['action'], BetAction.call);
      expect(cmds2.sent.single.args['amount'], isNull);
    });

    testWidgets('PUXAR e PARAR enviam HitOrStay com o turnId', (tester) async {
      final s = myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit);
      final cmds = await open(tester, s);
      await tester.tap(find.byKey(ActionKeysUi.hit));
      await tester.pump();
      expect(cmds.sent.single.name, 'hitOrStay');
      expect(cmds.sent.single.args['decision'], HitDecision.hit);
      expect(cmds.sent.single.args['turnId'], 77);
      await tester.pumpWidget(const SizedBox());
      final cmds2 = await open(tester, s);
      await tester.tap(find.byKey(ActionKeysUi.stay));
      await tester.pump();
      expect(cmds2.sent.single.args['decision'], HitDecision.stay);
    });

    testWidgets(
      'enviando: botão apertado, os outros desligados, sem 2º envio',
      (tester) async {
        final s = myTurn(
          hitOrStayState(),
          phase: 'HitOrStay',
          legal: kLegalHit,
        );
        final cmds = await open(tester, s);
        cmds.hold = Completer<void>();
        await tester.tap(find.byKey(ActionKeysUi.hit));
        await tester.pump();
        expect(buttonByKey(tester, ActionKeysUi.hit).pressed, isTrue);
        expect(enabledButtons(tester), isEmpty);
        // toque duplo e toque no outro botão não geram novos comandos
        await tester.tap(find.byKey(ActionKeysUi.hit), warnIfMissed: false);
        await tester.tap(find.byKey(ActionKeysUi.stay), warnIfMissed: false);
        await tester.pump();
        expect(cmds.sent, hasLength(1));
        cmds.hold!.complete();
        await tester.pump();
        await tester.pump();
        // ack ok: segue desligado até o servidor abrir outro turno
        expect(buttonByKey(tester, ActionKeysUi.hit).pressed, isFalse);
        expect(enabledButtons(tester), isEmpty);
      },
    );

    testWidgets('ack com erro: volta ao normal e mostra um toast em PT-BR', (
      tester,
    ) async {
      final s = myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit);
      final cmds = await open(tester, s);
      cmds.nextAck = (id) => cmds.failure(id, ErrorCodes.staleTurn);
      await tester.tap(find.byKey(ActionKeysUi.hit));
      await tester.pump();
      expect(find.text(actionErrorText(ErrorCodes.staleTurn)), findsOneWidget);
      expect(enabledButtons(tester), hasLength(2));
      expect(buttonByKey(tester, ActionKeysUi.hit).pressed, isFalse);
      // o toast some sozinho
      await tester.pump(kToastDuration);
      expect(find.text(actionErrorText(ErrorCodes.staleTurn)), findsNothing);
    });

    testWidgets('cada toque cria um commandId novo', (tester) async {
      final s = myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit);
      final cmds = await open(tester, s);
      cmds.nextAck = (id) => cmds.failure(id, ErrorCodes.rateLimited);
      await tester.tap(find.byKey(ActionKeysUi.hit));
      await tester.pump();
      await tester.tap(find.byKey(ActionKeysUi.hit));
      await tester.pump();
      expect(cmds.sent, hasLength(2));
      expect(cmds.sent[0].commandId, isNot(cmds.sent[1].commandId));
      await tester.pump(kToastDuration);
    });
  });

  group('escolha da revelada (P-23)', () {
    testWidgets('tocar numa carta sobe a carta; MOSTRAR envia ChooseReveal', (
      tester,
    ) async {
      final s = choosingState();
      final cmds = await open(tester, s);
      expect(tester.widget<HandFan>(find.byType(HandFan)).selectedSlot, isNull);
      await tester.tap(find.byKey(cardTouchKey(2)));
      await tester.pump();
      expect(tester.widget<HandFan>(find.byType(HandFan)).selectedSlot, 2);
      // nada foi enviado só com a seleção
      expect(cmds.sent, isEmpty);

      await tester.tap(find.byKey(ActionKeysUi.reveal));
      await tester.pump();
      final c = cmds.sent.single;
      expect(c.name, 'chooseReveal');
      expect(c.args['slot'], 2);
      expect(c.args['tableId'], s.tableId);
      expect(c.args['handId'], s.handId);
      // ack ok: o store registra a escolha e MOSTRAR desliga até trocar de carta
      final container = ProviderScope.containerOf(
        tester.element(find.byType(TableScreen)),
      );
      expect(container.read(revealProvider)!.yourChoice!.slot, 2);
      expect(buttonByKey(tester, ActionKeysUi.reveal).onTap, isNull);
    });

    testWidgets('dá para trocar de carta até o fim do tempo', (tester) async {
      final cmds = await open(tester, choosingState());
      await tester.tap(find.byKey(cardTouchKey(0)));
      await tester.pump();
      await tester.tap(find.byKey(ActionKeysUi.reveal));
      await tester.pump();
      expect(buttonByKey(tester, ActionKeysUi.reveal).onTap, isNull);
      await tester.tap(find.byKey(cardTouchKey(1)));
      await tester.pump();
      expect(buttonByKey(tester, ActionKeysUi.reveal).onTap, isNotNull);
      await tester.tap(find.byKey(ActionKeysUi.reveal));
      await tester.pump();
      expect(cmds.sent.map((c) => c.args['slot']), <Object?>[0, 1]);
      expect(cmds.sent[0].commandId, isNot(cmds.sent[1].commandId));
    });

    testWidgets('o alvo de toque do leque segue >= 48 dp ao ligar o toque', (
      tester,
    ) async {
      await open(tester, choosingState());
      for (var i = 0; i < 3; i++) {
        final box = tester.getSize(find.byKey(cardTouchKey(i)));
        expect(box.width, greaterThanOrEqualTo(48));
        expect(box.height, greaterThanOrEqualTo(48));
      }
    });

    testWidgets('fora da janela de revelação, tocar na carta não seleciona', (
      tester,
    ) async {
      await open(
        tester,
        myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
      );
      await tester.tap(find.byKey(cardTouchKey(1)), warnIfMissed: false);
      await tester.pump();
      expect(tester.widget<HandFan>(find.byType(HandFan)).selectedSlot, isNull);
    });

    testWidgets('ack com erro no ChooseReveal: toast e a escolha não vale', (
      tester,
    ) async {
      final cmds = await open(tester, choosingState());
      cmds.nextAck = (id) => cmds.failure(id, ErrorCodes.wrongPhase);
      await tester.tap(find.byKey(cardTouchKey(1)));
      await tester.pump();
      await tester.tap(find.byKey(ActionKeysUi.reveal));
      await tester.pump();
      final container = ProviderScope.containerOf(
        tester.element(find.byType(TableScreen)),
      );
      expect(container.read(revealProvider)!.yourChoice!.slot, isNull);
      expect(find.text(actionErrorText(ErrorCodes.wrongPhase)), findsOneWidget);
      await tester.pump(kToastDuration);
    });
  });

  test('texto dos botões passa de 4,5:1 sobre o próprio fundo (AA)', () {
    for (final style in <PixelPanelStyle>[
      PixelPanelStyle.button,
      PixelPanelStyle.primary,
      PixelPanelStyle.danger,
      PixelPanelStyle.sheet,
      kFoldStyle,
    ]) {
      expect(
        contrastRatio(style.onFill, style.fill),
        greaterThanOrEqualTo(4.5),
        reason: 'fill ${style.fill}',
      );
    }
  });

  test(
    'o toast usa texto próprio por código (nunca a mensagem do servidor)',
    () {
      for (final code in ErrorCodes.all) {
        expect(actionErrorText(code), isNotEmpty);
      }
    },
  );

  test('recompra recusada na partida entre amigos diz o motivo', () {
    addTearDown(() => debugDefaultTargetPlatformOverride = null);
    for (final (platform, store) in [
      (TargetPlatform.android, 'Google Play Games'),
      (TargetPlatform.iOS, 'Game Center'),
    ]) {
      debugDefaultTargetPlatformOverride = platform;
      expect(
        actionErrorText('STORE_ACCOUNT_REQUIRED'),
        'Para jogar com fichas entre amigos, salve sua conta no $store.',
      );
    }
    expect(
      actionErrorText('PRIVATE_LOSS_LIMIT'),
      'Esta recompra passaria do limite de fichas perdidas em 24 horas na '
      'sala de amigos.',
    );
    expect(
      actionErrorText('CHIP_DEBT'),
      'Sua conta tem uma dívida de fichas. Por enquanto, ela não entra em '
      'partidas com amigos.',
    );
    expect(
      actionErrorText('ENTRY_NOT_ALLOWED'),
      'Sua conta não pode entrar numa partida privada agora.',
    );
    expect(
      actionErrorText('QUALQUER'),
      'Não foi possível concluir. Tente de novo.',
    );
  });

  group('APP-T7-08 e APP-T7-10: recompra recusada na partida privada', () {
    for (final code in const <String>[
      'PRIVATE_LOSS_LIMIT',
      'CHIP_DEBT',
      'STORE_ACCOUNT_REQUIRED',
      'ENTRY_NOT_ALLOWED',
    ]) {
      testWidgets('ActionController.rebuy com $code mostra toast por 6 s', (
        tester,
      ) async {
        final cmds = await open(tester, hitOrStayState());
        cmds.nextAck = (id) => cmds.failure(id, code);
        final container = ProviderScope.containerOf(
          tester.element(find.byType(TableScreen)),
        );
        await container.read(actionControllerProvider.notifier).rebuy(200);
        await tester.pump();

        final expected = actionErrorText(code);
        expect(find.text(expected), findsOneWidget);

        // Após 3 s (kToastDuration) o toast longo ainda precisa estar visível.
        await tester.pump(kToastDuration);
        expect(find.text(expected), findsOneWidget);

        // Após mais 3 s (total 6 s = kReasonToastDuration) o toast some.
        await tester.pump(kReasonToastDuration - kToastDuration);
        expect(find.text(expected), findsNothing);
      });
    }
  });
}
