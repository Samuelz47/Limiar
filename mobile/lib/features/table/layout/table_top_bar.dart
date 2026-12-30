/// Barra superior (`docs/05` §4): voltar, sala e ante. Os botões de som e ajustes ficam no
/// [trailing] (M3-T10: `TableTopBarActions`).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../../lobby/clareira.dart' show DigitText;
import '../widgets/clareira.dart';

/// Chave do botão voltar (alvo de toque de 48 dp).
const Key kTableBackKey = Key('table-back');

class TableTopBar extends StatelessWidget {
  const TableTopBar({
    super.key,
    required this.title,
    this.onBack,
    this.backLabel,
    this.backHighlighted = false,
    this.backSemanticsLabel,
    this.trailing,
    this.trailingSlots = 1,
  }) : assert(trailingSlots >= 1);

  /// "Ante 10".
  final String title;

  /// Sair da mesa / Sair ao fim / Cancelar saída. `null` desabilita (saindo ou aguardando ack).
  final VoidCallback? onBack;

  /// Rótulo discreto ao lado da seta ("Sair ao fim", "Cancelar saída", "Sair"). `null` = só seta.
  final String? backLabel;

  /// Destaque suave quando a saída ao fim está confirmada pelo servidor ("Cancelar saída").
  final bool backHighlighted;

  /// Rótulo de acessibilidade do botão de saída.
  final String? backSemanticsLabel;

  /// Botões à direita (ajustes).
  final Widget? trailing;

  /// Quantos alvos de toque de 48 dp o [trailing] ocupa. A esquerda reserva a mesma largura para
  /// o título continuar centrado quando não há [backLabel].
  final int trailingSlots;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final side = math.max(kMinTouchTargetDp, grid.toDp(16));
    final sideBox = side * trailingSlots;
    final label = backLabel;
    final backButton = Semantics(
      button: true,
      enabled: onBack != null,
      toggled: label == null ? null : backHighlighted,
      label: backSemanticsLabel ?? label ?? 'Sair da mesa',
      excludeSemantics: true,
      child: GestureDetector(
        key: kTableBackKey,
        behavior: HitTestBehavior.opaque,
        onTap: onBack,
        child: ConstrainedBox(
          constraints: BoxConstraints(minWidth: side, minHeight: side),
          child: label == null
              ? SizedBox(
                  width: side,
                  height: side,
                  child: Center(
                    child: Transform.flip(
                      flipX: true, // o sprite aponta para a direita
                      child: ClareiraIcon(
                        'seta',
                        sizeAp: 12,
                        dimmed: onBack == null,
                      ),
                    ),
                  ),
                )
              : Padding(
                  padding: EdgeInsets.symmetric(horizontal: grid.toDp(1)),
                  child: Row(
                    mainAxisSize: MainAxisSize.min,
                    children: <Widget>[
                      Transform.flip(
                        flipX: true,
                        child: ClareiraIcon(
                          'seta',
                          sizeAp: 8,
                          dimmed: onBack == null,
                        ),
                      ),
                      SizedBox(width: grid.toDp(1)),
                      Flexible(
                        child: FittedBox(
                          fit: BoxFit.scaleDown,
                          alignment: Alignment.centerLeft,
                          child: Text(
                            label,
                            key: const Key('table-back-label'),
                            maxLines: 1,
                            style: Clareira.text(
                              13,
                              weight: 500,
                              color: onBack == null
                                  ? const Color(0x88C7DCD0)
                                  : backHighlighted
                                  ? const Color(0xFFE4EFD8)
                                  : const Color(0xFFC7DCD0),
                            ),
                          ),
                        ),
                      ),
                    ],
                  ),
                ),
        ),
      ),
    );

    if (label != null) {
      return Padding(
        padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s1)),
        child: Row(
          children: <Widget>[
            Expanded(
              child: Align(alignment: Alignment.centerLeft, child: backButton),
            ),
            Padding(
              padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s1)),
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: DigitText(
                  title,
                  key: const Key('table-title'),
                  maxLines: 1,
                  style: Clareira.text(17),
                ),
              ),
            ),
            Expanded(
              child: Align(
                alignment: Alignment.centerRight,
                child: SizedBox(width: side, height: side, child: trailing),
              ),
            ),
          ],
        ),
      );
    }

    return Padding(
      padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s1)),
      child: Row(
        children: <Widget>[
          SizedBox(
            width: sideBox,
            child: Align(alignment: Alignment.centerLeft, child: backButton),
          ),
          Expanded(
            child: Center(
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: DigitText(
                  title,
                  key: const Key('table-title'),
                  maxLines: 1,
                  style: Clareira.text(17),
                ),
              ),
            ),
          ),
          SizedBox(width: sideBox, height: side, child: trailing),
        ],
      ),
    );
  }
}
