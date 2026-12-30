import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_commands.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';

import 'table_harness.dart';

/// Uma chamada de comando registrada pelo [FakeCommands].
final class SentCommand {
  SentCommand(this.name, this.commandId, this.args);

  final String name;
  final String commandId;
  final Map<String, Object?> args;

  @override
  String toString() => '$name($commandId, $args)';
}

/// Comandos de mesa em memória: registra o que a UI mandou e responde com [nextAck] (ou fica
/// pendente em [hold], para testar o estado "enviando").
class FakeCommands implements TableCommands {
  final List<SentCommand> sent = <SentCommand>[];

  /// Próxima resposta. `null` = ack ok.
  CommandAck Function(String commandId)? nextAck;

  /// Se não nulo, a próxima chamada espera por ele.
  Completer<void>? hold;

  CommandAck ok(String id) => CommandAck(ok: true, commandId: id);

  CommandAck failure(String id, String code, {String? reason}) => CommandAck(
    ok: false,
    commandId: id,
    error: ErrorDto(code: code, message: 'x', reason: reason),
  );

  Future<CommandAck> _answer(
    String name,
    String id,
    Map<String, Object?> args,
  ) async {
    sent.add(SentCommand(name, id, args));
    final h = hold;
    if (h != null) await h.future;
    return (nextAck ?? ok)(id);
  }

  @override
  Future<CommandAck> chooseReveal({
    required String commandId,
    required String tableId,
    required String handId,
    required int slot,
  }) => _answer('chooseReveal', commandId, <String, Object?>{
    'tableId': tableId,
    'handId': handId,
    'slot': slot,
  });

  @override
  Future<CommandAck> placeBet({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required BetAction action,
    int? amount,
  }) => _answer('placeBet', commandId, <String, Object?>{
    'tableId': tableId,
    'handId': handId,
    'turnId': turnId,
    'action': action,
    'amount': amount,
  });

  @override
  Future<CommandAck> hitOrStay({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required HitDecision decision,
  }) => _answer('hitOrStay', commandId, <String, Object?>{
    'tableId': tableId,
    'handId': handId,
    'turnId': turnId,
    'decision': decision,
  });

  @override
  Future<CommandAck> rebuy({
    required String commandId,
    required String tableId,
    required int amount,
  }) => _answer('rebuy', commandId, <String, Object?>{
    'tableId': tableId,
    'amount': amount,
  });

  @override
  Future<CommandAck> setLeaveAfterHand({
    required String commandId,
    required String tableId,
    required String handId,
    required bool enabled,
  }) => _answer('setLeaveAfterHand', commandId, <String, Object?>{
    'tableId': tableId,
    'handId': handId,
    'enabled': enabled,
  });
}

class _FixedStore extends TableStore {
  _FixedStore(this.initial);

  final TableState? initial;

  @override
  TableState? build() => initial;
}

/// Mesa completa (`TableScreen`) com [state] no store e [commands] ligados. [onLeave] é o
/// `LeaveTable` da tela. Com [route], a tela vai numa rota (o voltar do sistema precisa dela).
Widget actionHarness({
  required TableState? state,
  FakeCommands? commands,
  VoidCallback? onLeave,
  ServerClock? clock,
  bool route = false,
}) {
  final screen = Builder(
    builder: (context) => MediaQuery.fromView(
      view: View.of(context),
      child: PixelGrid(child: TableScreen(onLeave: onLeave)),
    ),
  );
  return ProviderScope(
    overrides: [
      tableStoreProvider.overrideWith(() => _FixedStore(state)),
      serverClockProvider.overrideWithValue(
        clock ?? (state == null ? ServerClock() : clockFor(state)),
      ),
      tableCommandsProvider.overrideWithValue(commands),
    ],
    child: route
        ? WidgetsApp(
            color: const Color(0xFF000000),
            pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
              settings: settings,
              pageBuilder: (context, a, b) => builder(context),
            ),
            home: screen,
          )
        : Directionality(textDirection: TextDirection.ltr, child: screen),
  );
}

/// Turno aberto do jogador local em [base], com o [legal] dado.
TableState myTurn(
  TableState base, {
  required String phase,
  required LegalDto? legal,
  int turnId = 77,
  int? bettingRound,
}) {
  return base.copyWith(
    view: base.view.copyWith(
      phase: phase,
      step: null,
      reveal: null,
      turn: TurnDto(
        turnId: turnId,
        seat: base.yourSeat,
        phase: phase,
        bettingRound: phase == 'Betting' ? (bettingRound ?? 1) : null,
        deadline: base.view.turn?.deadline ?? 1796320810000,
        legal: legal,
      ),
    ),
  );
}

/// `legal` de apostas sem aposta na rodada (`toCall == 0`).
const BettingLegalDto kLegalCheck = BettingLegalDto(
  canCheck: true,
  callAmount: 0,
  canFold: false,
  minBet: 10,
  minRaiseTo: null,
  maxRaiseTo: 590,
  allInAmount: 590,
);

/// `legal` com aposta a pagar (`toCall > 0`).
const BettingLegalDto kLegalCall = BettingLegalDto(
  canCheck: false,
  callAmount: 40,
  canFold: true,
  minBet: null,
  minRaiseTo: 80,
  maxRaiseTo: 590,
  allInAmount: 590,
);

/// [kLegalCall] com os alvos prontos dos atalhos (valores sem relação com conta nenhuma).
const BettingLegalDto kLegalShortcuts = BettingLegalDto(
  canCheck: false,
  callAmount: 40,
  canFold: true,
  minBet: null,
  minRaiseTo: 80,
  maxRaiseTo: 590,
  allInAmount: 590,
  halfPotTo: 137,
  potTo: 421,
);

const HitOrStayLegalDto kLegalHit = HitOrStayLegalDto(
  canHit: true,
  canStay: true,
);

/// Botões da barra que estão habilitados (`onTap != null`).
List<ActionButton> enabledButtons(WidgetTester tester) => tester
    .widgetList<ActionButton>(find.byType(ActionButton))
    .where((b) => b.onTap != null)
    .toList();

ActionButton buttonByKey(WidgetTester tester, Key key) =>
    tester.widget<ActionButton>(find.byKey(key));
