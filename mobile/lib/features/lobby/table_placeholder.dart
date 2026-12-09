/// Mesa provisória até a M3-T6: mostra que o jogador está sentado e deixa sair (`LeaveTable`).
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import 'lobby_controller.dart';
import 'lobby_screen.dart' show LobbyButton;

class TablePlaceholder extends StatelessWidget {
  const TablePlaceholder({super.key, required this.controller});

  final LobbyController controller;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: controller,
      builder: (context, _) {
        final leaving = controller.phase == LobbyPhase.leaving;
        return ColoredBox(
          color: LimiarColors.felt900,
          child: SafeArea(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[
                  const Spacer(),
                  Text(
                    'Você está sentado',
                    textAlign: TextAlign.center,
                    style: LimiarText.title,
                  ),
                  const SizedBox(height: 8),
                  Text(
                    'A mesa chega em breve.',
                    textAlign: TextAlign.center,
                    style: LimiarText.caption,
                  ),
                  const Spacer(),
                  if (controller.error != null)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 8),
                      child: PixelPanel(
                        style: PixelPanelStyle.danger,
                        paddingAp: Spacing.s3,
                        child: Text(
                          controller.error!,
                          key: const Key('lobby-error'),
                          style: LimiarText.body.copyWith(
                            color: PixelPanelStyle.danger.onFill,
                          ),
                        ),
                      ),
                    ),
                  LobbyButton(
                    label: 'SAIR',
                    onTap: leaving ? null : controller.leave,
                  ),
                ],
              ),
            ),
          ),
        );
      },
    );
  }
}
