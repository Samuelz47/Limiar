/// Tira do turno, no alto da zona do polegar (`docs/05` §4.1, linha "Esperando"): texto de quem
/// joga e o timer. Só exibe o que o servidor mandou (`turn`, `reveal`, `phase`).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_store.dart';
import '../../../core/time/server_clock.dart';
import 'table_clock.dart';
import 'timer_ring.dart';

/// Chave do texto do turno (para teste).
const Key kTurnTextKey = Key('turn-text');

/// O que a tira mostra: texto e prazo (epoch ms do servidor) do timer, se houver.
final class TurnStatus {
  const TurnStatus(this.text, {this.deadline, this.mine = false});

  final String text;
  final int? deadline;

  /// É a sua vez (o texto fica dourado).
  final bool mine;
}

/// Tira na escolha da revelada (`docs/05` §4.1, D-049). A dica "TOQUE NUMA CARTA" mora sob o
/// leque (`hand_fan.dart`), perto do que o jogador precisa tocar.
const String kChooseRevealText = 'ESCOLHA A CARTA PARA MOSTRAR';
const String kWaitOthersText = 'AGUARDANDO OS OUTROS JOGADORES';

/// Texto e prazo da tira, a partir de campos já prontos do snapshot.
TurnStatus describeTurn({
  required String phase,
  required String? step,
  required TurnDto? turn,
  required int yourSeat,
  required String? turnName,
  required RevealWindowDto? reveal,
  required bool inHand,
  required SeatStatus? yourStatus,
}) {
  if (reveal != null) {
    // `yourChoice == null`: o servidor diz que você não participa da mão (`docs/03` §3.6)
    if (!inHand || reveal.yourChoice == null) {
      return TurnStatus('AGUARDANDO A PRÓXIMA MÃO', deadline: reveal.deadline);
    }
    // `yourChoice.slot == null` = participa e ainda não escolheu (`docs/03` §3.6); com `slot` o
    // servidor já registrou a escolha e só resta esperar os outros.
    if (reveal.yourChoice?.slot == null) {
      return TurnStatus(
        kChooseRevealText,
        deadline: reveal.deadline,
        mine: true,
      );
    }
    return TurnStatus(kWaitOthersText, deadline: reveal.deadline);
  }
  if (turn != null) {
    if (turn.seat == yourSeat) {
      return TurnStatus('SUA VEZ', deadline: turn.deadline, mine: true);
    }
    final who = (turnName == null || turnName.isEmpty) ? '' : ' $turnName';
    return TurnStatus('VEZ DE${who.toUpperCase()}', deadline: turn.deadline);
  }
  if (yourStatus == SeatStatus.folded) {
    return const TurnStatus('VOCÊ DESISTIU');
  }
  return switch (phase) {
    TablePhases.waitingForPlayers => const TurnStatus('AGUARDANDO JOGADORES'),
    TablePhases.showdown ||
    TablePhases.payout => const TurnStatus('FIM DA MÃO'),
    _ => const TurnStatus('AGUARDANDO'),
  };
}

/// Altura da tira: o anel de 14 ap ou duas linhas do texto (escala de texto incluída).
double turnStripHeightDp(BuildContext context) {
  final grid = PixelGrid.of(context);
  final line =
      MediaQuery.textScalerOf(context).scale(LimiarText.label.fontSize!) *
      (LimiarText.label.height ?? 1.2);
  return (2 * line > grid.toDp(18) ? 2 * line : grid.toDp(18)) +
      grid.toDp(Spacing.s1);
}

class TurnStrip extends ConsumerWidget {
  const TurnStrip({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final phase = ref.watch(phaseProvider);
    if (phase == null) return const SizedBox.shrink();
    final turn = ref.watch(turnProvider);
    final reveal = ref.watch(revealProvider);
    final you = ref.watch(yourSeatProvider) ?? -1;
    final turnName = turn == null
        ? null
        : ref.watch(seatProvider(turn.seat).select((s) => s?.displayName));
    final yours = ref.watch(seatProvider(you));
    final status = describeTurn(
      phase: phase.phase,
      step: phase.step,
      turn: turn,
      yourSeat: you,
      turnName: turnName,
      reveal: reveal,
      inHand: yours?.cards?.isNotEmpty ?? false,
      yourStatus: yours?.status,
    );
    final clock = ref.watch(serverClockProvider);
    final grid = PixelGrid.of(context);
    final deadline = status.deadline;
    return Padding(
      padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s2)),
      child: Row(
        children: <Widget>[
          if (deadline != null) ...<Widget>[
            _Seconds(clock: clock, deadline: deadline),
            SizedBox(width: grid.toDp(Spacing.s2)),
          ],
          Expanded(
            child: Text(
              status.text,
              key: kTurnTextKey,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: LimiarText.label.copyWith(
                color: status.mine
                    ? LimiarColors.gold300
                    : LimiarColors.text100,
              ),
            ),
          ),
        ],
      ),
    );
  }
}

/// Segundos restantes em `PixelDigits` dentro do anel (sempre `deadline − serverNow`).
class _Seconds extends StatelessWidget {
  const _Seconds({required this.clock, required this.deadline});

  final ServerClock clock;
  final int deadline;

  @override
  Widget build(BuildContext context) {
    return TimerRing(
      clock: clock,
      deadline: deadline,
      child: Countdown(
        clock: clock,
        deadline: deadline,
        builder: (context, fraction, seconds) {
          final grid = PixelGrid.of(context);
          return SizedBox(
            width: grid.toDp(24),
            height: grid.toDp(16),
            child: Center(
              child: PixelDigits.chips(
                seconds,
                key: const Key('turn-seconds'),
                scale: 2,
                color: ringDigitsColorForSeconds(seconds),
              ),
            ),
          );
        },
      ),
    );
  }
}
