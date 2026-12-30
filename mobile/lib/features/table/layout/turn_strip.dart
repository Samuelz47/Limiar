/// Tira do turno, no alto da zona do polegar (`docs/05` §4.1, linha "Esperando"): texto de quem
/// joga e o timer. Só exibe o que o servidor mandou (`turn`, `reveal`, `phase`).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_store.dart';
import '../../../core/time/server_clock.dart';
import '../widgets/clareira.dart';
import 'hand_banners.dart' show kEndingWindow;
import 'table_clock.dart';
import 'timer_ring.dart';

/// Chave do texto do turno (para teste).
const Key kTurnTextKey = Key('turn-text');

/// Chave da barra de tempo de Showdown/Payout (`docs/05` §4.4, D-305).
const Key kEndingBarKey = Key('ending-progress-bar');

/// O que a tira mostra: texto e prazo (epoch ms do servidor) do timer, se houver.
final class TurnStatus {
  const TurnStatus(this.text, {this.deadline, this.mine = false});

  final String text;
  final int? deadline;

  /// É a sua vez (o texto fica dourado).
  final bool mine;
}

/// Tira na escolha da revelada (`docs/05` §4.1, D-049). A dica "Toque numa carta" mora sob o
/// leque (`hand_fan.dart`), perto do que o jogador precisa tocar.
const String kChooseRevealText = 'Escolha a carta para mostrar';
const String kWaitOthersText = 'Aguardando os outros jogadores';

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
      return TurnStatus('Aguardando a próxima mão', deadline: reveal.deadline);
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
      return TurnStatus('Sua vez', deadline: turn.deadline, mine: true);
    }
    final who = (turnName == null || turnName.isEmpty) ? '' : ' $turnName';
    return TurnStatus('Vez de$who', deadline: turn.deadline);
  }
  if (yourStatus == SeatStatus.folded) {
    return const TurnStatus('Você desistiu');
  }
  return switch (phase) {
    TablePhases.waitingForPlayers => const TurnStatus('Aguardando jogadores'),
    TablePhases.showdown ||
    TablePhases.payout => const TurnStatus('Fim da mão'),
    _ => const TurnStatus('Aguardando'),
  };
}

final TextStyle _style = Clareira.text(17);

/// Altura da tira: o anel de 14 ap ou duas linhas do texto (escala de texto incluída).
double turnStripHeightDp(BuildContext context) {
  final grid = PixelGrid.of(context);
  final line =
      MediaQuery.textScalerOf(context).scale(_style.fontSize!) *
      (_style.height ?? 1.2);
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
    final ending = ref.watch(endingProvider);
    final leaveAfterHand = ref.watch(leaveAfterHandProvider);
    final clock = ref.watch(serverClockProvider);
    final grid = PixelGrid.of(context);

    // Showdown (contagem até `payoutAt`) e Payout (até `nextHandAt`) com barra de tempo do servidor.
    if (ending != null &&
        (phase.phase == TablePhases.showdown ||
            phase.phase == TablePhases.payout)) {
      final isShowdown = phase.phase == TablePhases.showdown;
      return _EndingStrip(
        clock: clock,
        deadline: isShowdown ? ending.payoutAt : ending.nextHandAt,
        isShowdown: isShowdown,
        leaving: leaveAfterHand == true,
      );
    }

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
    final deadline = status.deadline;
    return Padding(
      padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s2)),
      child: Row(
        mainAxisAlignment: MainAxisAlignment.center,
        children: <Widget>[
          if (deadline != null) ...<Widget>[
            _Seconds(clock: clock, deadline: deadline),
            SizedBox(width: grid.toDp(Spacing.s2)),
          ],
          Flexible(
            child: Text(
              status.text,
              key: kTurnTextKey,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: _style.copyWith(
                color: status.mine ? Clareira.gold : Clareira.cream,
              ),
            ),
          ),
        ],
      ),
    );
  }
}

/// Barra de tempo de Showdown (`payoutAt`) e Payout (`nextHandAt`), sempre pelo relógio do
/// servidor (`docs/05` §4.4, D-305). Em "Reduzir movimento", avança em passos inteiros de 1 s.
class _EndingStrip extends StatelessWidget {
  const _EndingStrip({
    required this.clock,
    required this.deadline,
    required this.isShowdown,
    required this.leaving,
  });

  final ServerClock clock;
  final int deadline;
  final bool isShowdown;
  final bool leaving;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    final barColor = isShowdown
        ? const Color(0xFFFFDC82)
        : const Color(0xFF95BFAF);
    return Padding(
      padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s4)),
      child: Countdown(
        clock: clock,
        deadline: deadline,
        window: kEndingWindow,
        steps: reduce ? 3 : 120,
        builder: (context, fraction, seconds) {
          final label = isShowdown
              ? 'Revelação'
              : '${leaving ? 'Saindo' : 'Próxima mão'} em $seconds s';
          return Column(
            mainAxisAlignment: MainAxisAlignment.center,
            children: <Widget>[
              Text(
                label,
                key: kTurnTextKey,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: _style.copyWith(
                  color: isShowdown ? Clareira.gold : const Color(0xFFC8DBD2),
                ),
              ),
              SizedBox(height: grid.toDp(1)),
              FractionallySizedBox(
                widthFactor: 0.78,
                child: ClipRRect(
                  borderRadius: BorderRadius.circular(grid.toDp(1)),
                  child: SizedBox(
                    key: kEndingBarKey,
                    height: grid.toDp(2),
                    child: ColoredBox(
                      color: const Color(0xFF285046),
                      child: Align(
                        alignment: Alignment.centerLeft,
                        child: FractionallySizedBox(
                          widthFactor: fraction.clamp(0.0, 1.0),
                          heightFactor: 1,
                          child: ColoredBox(color: barColor),
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ],
          );
        },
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
