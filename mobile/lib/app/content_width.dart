import 'package:flutter/widgets.dart';

/// Largura máxima do conteúdo das telas de menu e dos avisos (`docs/05` §4.7). No telefone (no
/// máximo 430 dp) não muda nada; no iPad o conteúdo fica centrado em vez de esticado.
const double kMaxContentWidthDp = 600;

/// Centra [child] no alto, com no máximo [kMaxContentWidthDp] de largura. Só limita a largura:
/// a altura continua a de quem chama.
class ContentWidth extends StatelessWidget {
  const ContentWidth({
    super.key,
    required this.child,
    this.alignment = Alignment.topCenter,
  });

  final Widget child;
  final Alignment alignment;

  @override
  Widget build(BuildContext context) => Align(
        alignment: alignment,
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: kMaxContentWidthDp),
          child: child,
        ),
      );
}
