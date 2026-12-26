/// Confirmação de "sair da mesa" (`docs/05` §4.4, D-049; P-54).
///
/// `SAIR DA MESA` saiu da barra de ações (a zona do polegar, onde um toque atrasado ou repetido
/// tirava o jogador da mesa). O único caminho é o `←` da barra superior, e ele sempre abre este
/// painel. O véu **engole o toque** (não fecha nem confirma nada): só `FICAR` e `SAIR` agem.
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/content_width.dart';
import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';
import 'action_bar.dart';

/// Chaves, para os testes.
abstract final class LeaveConfirmKeys {
  static const Key panel = Key('leave-confirm');
  static const Key scrim = Key('leave-confirm-scrim');
  static const Key stay = Key('leave-confirm-stay');
  static const Key leave = Key('leave-confirm-leave');
}

/// Painel de confirmação aberto.
final leaveConfirmOpenProvider = NotifierProvider<LeaveConfirmOpen, bool>(
  LeaveConfirmOpen.new,
);

class LeaveConfirmOpen extends Notifier<bool> {
  @override
  bool build() => false;

  void open() => state = true;
  void close() => state = false;
}

/// O painel (com véu) quando aberto; nada quando fechado.
class LeaveConfirmHost extends ConsumerWidget {
  const LeaveConfirmHost({super.key, this.onLeave});

  /// `LeaveTable`. `null` (já saindo) desabilita `SAIR`.
  final VoidCallback? onLeave;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    if (!ref.watch(leaveConfirmOpenProvider)) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final ctl = ref.read(leaveConfirmOpenProvider.notifier);
    final leave = onLeave;
    return Stack(
      children: <Widget>[
        // Véu opaco ao toque, sem `onTap`: tocar fora não fecha (um toque repetido não decide).
        const Positioned.fill(
          child: AbsorbPointer(
            child: ColoredBox(
              key: LeaveConfirmKeys.scrim,
              color: Color(0xB3000000),
            ),
          ),
        ),
        Positioned.fill(
          child: Center(
            child: Padding(
              padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s4)),
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: kMaxContentWidthDp),
                child: Semantics(
                  container: true,
                  explicitChildNodes: true,
                  liveRegion: true,
                  label: 'Sair da mesa?',
                  child: PixelPanel(
                    key: LeaveConfirmKeys.panel,
                    style: PixelPanelStyle.sheet,
                    paddingAp: Spacing.s2,
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: <Widget>[
                        Text(
                          'SAIR DA MESA?',
                          textAlign: TextAlign.center,
                          style: LimiarText.title.copyWith(
                            color: LimiarColors.text100,
                          ),
                        ),
                        SizedBox(height: grid.toDp(Spacing.s2)),
                        Text(
                          'Você deixa a mesa e volta ao lobby.',
                          textAlign: TextAlign.center,
                          style: LimiarText.body.copyWith(
                            color: LimiarColors.text300,
                          ),
                        ),
                        SizedBox(height: grid.toDp(Spacing.s3)),
                        Row(
                          children: <Widget>[
                            Expanded(
                              child: ActionButton(
                                key: LeaveConfirmKeys.stay,
                                label: 'FICAR',
                                style: PixelPanelStyle.primary,
                                onTap: ctl.close,
                              ),
                            ),
                            SizedBox(width: grid.toDp(Spacing.s2)),
                            Expanded(
                              child: ActionButton(
                                key: LeaveConfirmKeys.leave,
                                label: 'SAIR',
                                icon: 'leave',
                                onTap: leave == null
                                    ? null
                                    : () {
                                        ctl.close();
                                        leave();
                                      },
                              ),
                            ),
                          ],
                        ),
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ],
    );
  }
}
