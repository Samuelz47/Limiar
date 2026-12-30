/// Peças visuais do lobby, da procura de mesa e do "Como jogar": moldura dourada, botão verde,
/// popup sobre véu e texto com algarismos legíveis. Só desenho: nenhum valor nasce aqui.
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';

/// Texto com os algarismos em Silkscreen: no Pixelify Sans o 5 se lê "S" (`docs/05` §4.11.1).
/// Continua um texto só para o leitor de tela.
class DigitText extends StatelessWidget {
  const DigitText(
    this.text, {
    super.key,
    required this.style,
    this.align = TextAlign.center,
    this.maxLines,
  });

  final String text;
  final TextStyle style;
  final TextAlign align;
  final int? maxLines;

  static final RegExp _digits = RegExp(r'\d+');

  @override
  Widget build(BuildContext context) {
    final digits = LimiarText.digitsIn(style);
    final spans = <TextSpan>[];
    var from = 0;
    for (final m in _digits.allMatches(text)) {
      spans
        ..add(TextSpan(text: text.substring(from, m.start)))
        ..add(TextSpan(text: m[0], style: digits));
      from = m.end;
    }
    spans.add(TextSpan(text: text.substring(from)));
    return Text.rich(
      TextSpan(children: spans),
      textAlign: align,
      maxLines: maxLines,
      overflow: maxLines == null ? null : TextOverflow.ellipsis,
      style: style,
    );
  }
}

/// Ícone de `assets/clareira/<name>.png`. Decorativo: quem o usa dá o nome ao leitor de tela.
class ClareiraIcon extends StatelessWidget {
  const ClareiraIcon(this.name, {super.key, this.size = 24});

  final String name;
  final double size;

  @override
  Widget build(BuildContext context) => Image.asset(
    'assets/clareira/$name.png',
    width: size,
    height: size,
    filterQuality: FilterQuality.none,
    gaplessPlayback: true,
    excludeFromSemantics: true,
  );
}

/// Área de toque de pelo menos 48 dp que afunda enquanto apertada.
class ClareiraTap extends StatefulWidget {
  const ClareiraTap({
    super.key,
    required this.label,
    required this.onTap,
    required this.child,
    this.selected,
  });

  /// O que o leitor de tela fala.
  final String label;
  final VoidCallback? onTap;
  final bool? selected;
  final Widget child;

  @override
  State<ClareiraTap> createState() => _ClareiraTapState();
}

class _ClareiraTapState extends State<ClareiraTap> {
  bool _down = false;

  void _press(bool down) {
    if (_down != down) setState(() => _down = down);
  }

  @override
  Widget build(BuildContext context) {
    final enabled = widget.onTap != null;
    return Semantics(
      button: true,
      enabled: enabled,
      selected: widget.selected,
      label: widget.label,
      onTap: widget.onTap,
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: widget.onTap,
        onTapDown: enabled ? (_) => _press(true) : null,
        onTapUp: enabled ? (_) => _press(false) : null,
        onTapCancel: enabled ? () => _press(false) : null,
        child: ConstrainedBox(
          constraints: const BoxConstraints(
            minWidth: kMinTouchTargetDp,
            minHeight: kMinTouchTargetDp,
          ),
          child: Transform.translate(
            offset: Offset(
              0,
              _down && enabled ? PixelGrid.of(context).toDp(1) : 0,
            ),
            child: Opacity(opacity: enabled ? 1 : 0.45, child: widget.child),
          ),
        ),
      ),
    );
  }
}

/// Moldura dourada de 3 ap com miolo verde, dos botões principais e dos popups.
class ClareiraFrame extends StatelessWidget {
  const ClareiraFrame({
    super.key,
    required this.child,
    this.bright = false,
    this.padding = EdgeInsets.zero,
  });

  final Widget child;

  /// Verde mais claro, do botão principal.
  final bool bright;
  final EdgeInsets padding;

  @override
  Widget build(BuildContext context) {
    final ap = PixelGrid.of(context).ap;
    return CustomPaint(
      painter: _FramePainter(ap: ap, bright: bright),
      child: Padding(padding: EdgeInsets.all(3 * ap) + padding, child: child),
    );
  }
}

class _FramePainter extends CustomPainter {
  const _FramePainter({required this.ap, required this.bright});

  final double ap;
  final bool bright;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()..isAntiAlias = false;
    final box = Offset.zero & size;
    void fill(Rect r, Color c) => canvas.drawRect(r, paint..color = c);
    fill(box.translate(0, 2 * ap), LimiarColors.ink900);
    fill(box, LimiarColors.gold500);
    fill(box.deflate(ap), LimiarColors.gold700);
    fill(box.deflate(2 * ap), LimiarColors.gold300);
    final inner = box.deflate(3 * ap);
    if (bright) {
      const colors = <Color>[
        LimiarColors.felt500,
        LimiarColors.jade700,
        LimiarColors.felt700,
      ];
      final band = inner.height / colors.length;
      for (var i = 0; i < colors.length; i++) {
        fill(
          Rect.fromLTRB(
            inner.left,
            inner.top + band * i,
            inner.right,
            inner.bottom,
          ),
          colors[i],
        );
      }
    } else {
      canvas.drawRect(
        inner,
        Paint()
          ..shader = const LinearGradient(
            begin: Alignment.topCenter,
            end: Alignment.bottomCenter,
            colors: <Color>[LimiarColors.felt700, LimiarColors.felt800],
          ).createShader(inner),
      );
    }
    fill(
      Rect.fromLTWH(inner.left, inner.bottom - ap, inner.width, ap),
      LimiarColors.felt900,
    );
  }

  @override
  bool shouldRepaint(_FramePainter old) => old.ap != ap || old.bright != bright;
}

/// Botão principal: moldura dourada, miolo verde e um losango de cada lado do rótulo.
class ClareiraButton extends StatelessWidget {
  const ClareiraButton({
    super.key,
    required this.label,
    required this.onTap,
    this.large = false,
  });

  final String label;
  final VoidCallback? onTap;

  /// `JOGAR`.
  final bool large;

  @override
  Widget build(BuildContext context) {
    final style = LimiarText.title.copyWith(fontSize: large ? 28 : 20);
    return ClareiraTap(
      label: label,
      onTap: onTap,
      child: ClareiraFrame(
        bright: true,
        child: ConstrainedBox(
          constraints: BoxConstraints(minHeight: large ? 52 : 40),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 10),
            child: Row(
              children: <Widget>[
                const _Diamond(),
                Expanded(
                  child: Center(
                    heightFactor: 1,
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      child: Text(label, maxLines: 1, style: style),
                    ),
                  ),
                ),
                const _Diamond(),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _Diamond extends StatelessWidget {
  const _Diamond();

  @override
  Widget build(BuildContext context) =>
      const CustomPaint(size: Size.square(10), painter: _DiamondPainter());
}

class _DiamondPainter extends CustomPainter {
  const _DiamondPainter();

  @override
  void paint(Canvas canvas, Size size) =>
      paintPixelDiamond(canvas, size.center(Offset.zero), size.width / 5);

  @override
  bool shouldRepaint(_DiamondPainter old) => false;
}

/// Losango de 5×5 quadrados de lado [unit], centrado em [center].
void paintPixelDiamond(Canvas canvas, Offset center, double unit) {
  final paint = Paint()
    ..isAntiAlias = false
    ..color = LimiarColors.gold300;
  for (var row = -2; row <= 2; row++) {
    canvas.drawRect(
      Rect.fromCenter(
        center: center + Offset(0, row * unit),
        width: (5 - 2 * row.abs()) * unit,
        height: unit,
      ),
      paint,
    );
  }
}

/// Popup centrado sobre um véu que escurece e bloqueia a tela de baixo.
class ClareiraPopup extends StatelessWidget {
  const ClareiraPopup({
    super.key,
    required this.title,
    required this.onClose,
    required this.child,
    this.closeKey,
    this.closeOnVeil = false,
    this.showTitle = true,
    this.maxWidth = 440,
    this.height,
  });

  final String title;
  final VoidCallback onClose;
  final Widget child;
  final Key? closeKey;

  /// Tocar fora também fecha.
  final bool closeOnVeil;

  /// `false`: o conteúdo já traz o título; [title] segue sendo o nome para o leitor de tela.
  final bool showTitle;
  final double maxWidth;

  /// Altura desejada, limitada à tela. `null`: a do conteúdo, que rola se não couber.
  final double? height;

  @override
  Widget build(BuildContext context) {
    final still = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    final header = Padding(
      padding: const EdgeInsets.fromLTRB(40, 12, 40, 4),
      child: Semantics(
        header: true,
        child: Text(
          title,
          textAlign: TextAlign.center,
          style: LimiarText.title.copyWith(
            fontSize: 24,
            color: LimiarColors.gold300,
          ),
        ),
      ),
    );
    final body = Padding(
      padding: EdgeInsets.fromLTRB(12, showTitle ? 0 : 8, 12, 12),
      child: child,
    );
    final panel = ClareiraFrame(
      child: Stack(
        children: <Widget>[
          if (height != null)
            Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: <Widget>[
                if (showTitle) header,
                Expanded(child: body),
              ],
            )
          else
            SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[if (showTitle) header, body],
              ),
            ),
          Positioned(
            top: 0,
            right: 0,
            child: ClareiraTap(
              key: closeKey,
              label: 'Fechar',
              onTap: onClose,
              child: const Center(
                widthFactor: 1,
                heightFactor: 1,
                child: ClareiraIcon('fechar', size: 16),
              ),
            ),
          ),
        ],
      ),
    );
    return BlockSemantics(
      child: Stack(
        fit: StackFit.expand,
        children: <Widget>[
          GestureDetector(
            behavior: HitTestBehavior.opaque,
            excludeFromSemantics: true,
            onTap: closeOnVeil ? onClose : () {},
            child: ColoredBox(color: LimiarColors.abyss.withAlpha(0xCC)),
          ),
          SafeArea(
            minimum: const EdgeInsets.symmetric(vertical: 8),
            child: Center(
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 12),
                child: ConstrainedBox(
                  constraints: BoxConstraints(
                    maxWidth: maxWidth,
                    maxHeight: height ?? double.infinity,
                  ),
                  child: Semantics(
                    scopesRoute: true,
                    namesRoute: true,
                    explicitChildNodes: true,
                    label: title,
                    child: TweenAnimationBuilder<double>(
                      tween: Tween<double>(begin: still ? 1 : 0, end: 1),
                      duration: still
                          ? Duration.zero
                          : const Duration(milliseconds: 260),
                      curve: Curves.easeOutBack,
                      builder: (context, t, child) => Transform.translate(
                        offset: Offset(0, 40 * (1 - t)),
                        child: Transform.scale(
                          scale: 0.85 + 0.15 * t,
                          child: child,
                        ),
                      ),
                      // toque no painel não chega ao véu
                      child: GestureDetector(
                        behavior: HitTestBehavior.opaque,
                        excludeFromSemantics: true,
                        onTap: () {},
                        child: panel,
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}
