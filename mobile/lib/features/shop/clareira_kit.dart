/// Peças visuais comuns da Loja e das Recompensas (redesign "clareira"): botões de pedra, barra
/// sobre o cenário e texto com algarismos legíveis. Só desenho.
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';

abstract final class Clareira {
  static const Color night = Color(0xFF031913);
  static const Color cream = Color(0xFFFFF1CC);
  static const Color title = Color(0xFFFFDF9B);
  static const Color gold = Color(0xFFF6D48C);
  static const Color bronze = Color(0xFFAC8450);
  static const Color mist = Color(0xFFC0D2C2);

  /// Painel opaco sobre o cenário.
  static const PixelPanelStyle panel = PixelPanelStyle(
    fill: Color(0xFF122C23),
    highlight: Color(0xFF425042),
    shadow: Color(0xFF061714),
    border: Color(0xFF070E0D),
    onFill: cream,
  );

  /// 1% da largura útil: os tamanhos do protótipo são em `cqw`. Limitado para o iPad.
  static double unit(BuildContext context) =>
      math.min(MediaQuery.sizeOf(context).width, 480) / 100;

  static const String coin = 'assets/clareira/ficha.png';
}

final RegExp _digits = RegExp(r'[0-9][0-9.,:]*');

/// [text] em Pixelify, com os algarismos em Silkscreen (no Pixelify o 5 se lê "S").
class MixedText extends StatelessWidget {
  const MixedText(
    this.text, {
    super.key,
    required this.style,
    this.maxLines,
    this.align = TextAlign.center,
  });

  final String text;
  final TextStyle style;
  final int? maxLines;
  final TextAlign align;

  @override
  Widget build(BuildContext context) {
    final digits = LimiarText.digitsIn(style);
    final spans = <TextSpan>[];
    var at = 0;
    for (final m in _digits.allMatches(text)) {
      if (m.start > at) spans.add(TextSpan(text: text.substring(at, m.start)));
      spans.add(TextSpan(text: m[0], style: digits));
      at = m.end;
    }
    if (at < text.length) spans.add(TextSpan(text: text.substring(at)));
    return Text.rich(
      TextSpan(children: spans),
      style: style,
      maxLines: maxLines,
      textAlign: align,
    );
  }
}

/// Imagem em pixels, sem suavização e fora da árvore de acessibilidade.
class PixelImage extends StatelessWidget {
  const PixelImage(this.asset, {super.key, this.width, this.height});

  final String asset;
  final double? width;
  final double? height;

  @override
  Widget build(BuildContext context) => Image.asset(
    asset,
    width: width,
    height: height,
    fit: BoxFit.contain,
    filterQuality: FilterQuality.none,
    isAntiAlias: false,
    gaplessPlayback: true,
    excludeFromSemantics: true,
  );
}

enum StoneKind { plain, primary, hero }

/// Botão do redesign. [StoneKind.hero] é o principal da tela, com moldura dupla e losangos.
class StoneButton extends StatelessWidget {
  const StoneButton({
    super.key,
    required this.label,
    required this.onTap,
    this.kind = StoneKind.plain,
    this.semanticsLabel,
    this.play = false,
  });

  final String label;
  final VoidCallback? onTap;
  final StoneKind kind;
  final String? semanticsLabel;

  /// Triângulo de reprodução antes do texto.
  final bool play;

  @override
  Widget build(BuildContext context) {
    final enabled = onTap != null;
    final hero = kind == StoneKind.hero;
    final plain = kind == StoneKind.plain;
    final u = Clareira.unit(context);
    final style = LimiarText.body.copyWith(
      fontSize: u * (hero ? 5.7 : 4.7),
      fontWeight: hero ? FontWeight.w600 : FontWeight.w500,
      fontVariations: <FontVariation>[FontVariation('wght', hero ? 600 : 500)],
      color: Clareira.cream,
    );
    Widget face = Container(
      constraints: BoxConstraints(minHeight: hero ? 46 : kMinTouchTargetDp - 4),
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
      decoration: BoxDecoration(
        gradient: LinearGradient(
          begin: Alignment.topCenter,
          end: Alignment.bottomCenter,
          colors: plain
              ? const <Color>[Color(0xFF26332B), Color(0xFF18221C)]
              : const <Color>[Color(0xFF477C4A), Color(0xFF194732)],
        ),
        border: Border.all(
          color: plain ? Clareira.bronze : Clareira.gold,
          width: 2,
        ),
      ),
      child: Row(
        children: <Widget>[
          if (hero) const _Mark(play: false),
          Expanded(
            child: Center(
              heightFactor: 1,
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: Row(
                  children: <Widget>[
                    if (play) ...<Widget>[
                      const _Mark(play: true),
                      const SizedBox(width: 6),
                    ],
                    MixedText(label, style: style, maxLines: 1),
                  ],
                ),
              ),
            ),
          ),
          if (hero) const _Mark(play: false),
        ],
      ),
    );
    face = DecoratedBox(
      decoration: BoxDecoration(
        color: hero
            ? const Color(0xFF49351C)
            : plain
            ? const Color(0xFF070E0D)
            : const Color(0xFF674621),
        border: hero
            ? Border.all(color: const Color(0xFFB69050), width: 2)
            : null,
      ),
      child: Padding(
        padding: hero
            ? const EdgeInsets.all(3)
            : const EdgeInsets.only(bottom: 4),
        child: face,
      ),
    );
    return Semantics(
      button: true,
      enabled: enabled,
      label: semanticsLabel ?? label,
      excludeSemantics: true,
      onTap: onTap,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: Opacity(opacity: enabled ? 1 : 0.7, child: face),
      ),
    );
  }
}

/// Losango ou triângulo em pixels: as fontes do app não têm esses glifos.
class _Mark extends StatelessWidget {
  const _Mark({required this.play});

  final bool play;

  @override
  Widget build(BuildContext context) => CustomPaint(
    size: play ? const Size(10, 14) : const Size.square(10),
    painter: _MarkPainter(play),
  );
}

class _MarkPainter extends CustomPainter {
  const _MarkPainter(this.play);

  final bool play;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..isAntiAlias = false
      ..color = play ? const Color(0xFFFFE3A2) : const Color(0xFFFFDA8C);
    final rows = play ? 7 : 5;
    for (var i = 0; i < rows; i++) {
      final reach = rows ~/ 2 - (i - rows ~/ 2).abs();
      final width = play ? 2.0 + reach * 2 : 2.0 + reach * 4;
      final left = play ? 0.0 : (size.width - width) / 2;
      canvas.drawRect(Rect.fromLTWH(left, i * 2, width, 2), paint);
    }
  }

  @override
  bool shouldRepaint(_MarkPainter old) => old.play != play;
}

/// Barra sobre o cenário: seta de voltar, título e saldo.
class SceneBar extends StatelessWidget {
  const SceneBar({
    super.key,
    required this.title,
    this.onBack,
    this.balance,
    this.centered = true,
  });

  final String title;
  final VoidCallback? onBack;

  /// Número do saldo (o `Semantics` é de quem chama).
  final Widget? balance;
  final bool centered;

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    final text = Semantics(
      header: true,
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: Text(
          title,
          maxLines: 1,
          style: LimiarText.title.copyWith(
            fontSize: u * 6,
            color: Clareira.title,
            shadows: const <Shadow>[
              Shadow(color: Color(0xFF031510), offset: Offset(0, 2)),
            ],
          ),
        ),
      ),
    );
    final amount = balance;
    return Padding(
      padding: EdgeInsets.symmetric(horizontal: u * 2.5),
      child: SizedBox(
        height: kMinTouchTargetDp,
        child: Row(
          children: <Widget>[
            Expanded(
              flex: centered ? 1 : 0,
              child: Align(
                alignment: Alignment.centerLeft,
                widthFactor: 1,
                child: onBack == null
                    ? const SizedBox.shrink()
                    : Semantics(
                        button: true,
                        label: 'Voltar',
                        onTap: onBack,
                        excludeSemantics: true,
                        child: GestureDetector(
                          key: const Key('scene-back'),
                          behavior: HitTestBehavior.opaque,
                          onTap: onBack,
                          child: SizedBox.square(
                            dimension: kMinTouchTargetDp,
                            child: Center(
                              // a seta do asset aponta para a direita
                              child: Transform.flip(
                                flipX: true,
                                child: PixelImage(
                                  'assets/clareira/seta.png',
                                  width: u * 5.5,
                                ),
                              ),
                            ),
                          ),
                        ),
                      ),
              ),
            ),
            if (centered)
              Flexible(child: Center(child: text))
            else
              Expanded(
                flex: 3,
                child: Align(alignment: Alignment.centerLeft, child: text),
              ),
            Expanded(
              flex: centered ? 1 : 2,
              child: Align(
                alignment: Alignment.centerRight,
                child: amount == null
                    ? const SizedBox.shrink()
                    : FittedBox(
                        fit: BoxFit.scaleDown,
                        child: Row(
                          children: <Widget>[
                            PixelImage(Clareira.coin, width: u * 5),
                            SizedBox(width: u * 1.2),
                            amount,
                          ],
                        ),
                      ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Aviso curto, anunciado pelo leitor de tela.
class SceneNotice extends StatelessWidget {
  const SceneNotice({
    super.key,
    required this.text,
    required this.textKey,
    this.style = Clareira.panel,
  });

  final String text;
  final Key textKey;
  final PixelPanelStyle style;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: PixelPanel(
      style: style,
      paddingAp: Spacing.s3,
      child: Text(
        text,
        key: textKey,
        textAlign: TextAlign.center,
        style: LimiarText.body.copyWith(color: style.onFill),
      ),
    ),
  );
}
