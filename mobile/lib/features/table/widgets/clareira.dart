/// Peças visuais da mesa Clareira: paleta por cenário, moldura de botão e de painel, ícones e
/// texto com contorno para ler sobre a arte. Só desenho, sem estado de jogo.
library;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';
import '../../../core/scenery.dart';
import '../../profile/equipped_store.dart' show TableThemeScope;

abstract final class Clareira {
  static const Color cream = Color(0xFFFFF3C8);
  static const Color gold = Color(0xFFFFDC8A);
  static const Color goldEdge = Color(0xFFFFDF94);
  static const Color bronze = Color(0xFFB69050);
  static const Color bark = Color(0xFF49351C);
  static const Color night = Color(0xFF061610);
  static const Color cardEdge = Color(0xFF856935);
  static const Color cardPaper = Color(0xFFFFF2CB);
  static const Color cardInk = Color(0xFF132D24);

  /// Sombra dura que separa o texto do cenário (claro ou escuro).
  static const List<Shadow> shadows = <Shadow>[
    Shadow(offset: Offset(0, 2), color: Color(0xFF19161C)),
    Shadow(offset: Offset(1, 0), blurRadius: 2, color: Color(0xFF18161A)),
    Shadow(offset: Offset(-1, 0), blurRadius: 2, color: Color(0xFF18161A)),
  ];

  /// Pixelify Sans em [size] dp e [weight]; [onScene] liga a sombra.
  static TextStyle text(
    double size, {
    int weight = 500,
    Color color = cream,
    bool onScene = true,
  }) => LimiarText.body.copyWith(
    fontSize: size,
    fontWeight: FontWeight.values[(weight ~/ 100) - 1],
    fontVariations: <FontVariation>[FontVariation('wght', weight * 1.0)],
    color: color,
    shadows: onScene ? shadows : null,
  );
}

/// Cores da interface que acompanham o cenário equipado.
@immutable
final class TablePalette {
  const TablePalette({
    required this.plate,
    required this.primary,
    required this.secondary,
  });

  /// Fundo das placas (pote, legendas da mão).
  final Color plate;

  /// Degradê (alto, baixo) do botão principal e do secundário.
  final (Color, Color) primary;
  final (Color, Color) secondary;

  static const (Color, Color) _green = (Color(0xFF477C4A), Color(0xFF143622));
  static const (Color, Color) _moss = (Color(0xFF435C51), Color(0xFF1A3229));

  static const Map<String, TablePalette> _byScene = <String, TablePalette>{
    'classic': TablePalette(
      plate: Color(0xFF0C2920),
      primary: _green,
      secondary: _moss,
    ),
    'jade': TablePalette(
      plate: Color(0xFF102C24),
      primary: _green,
      secondary: _moss,
    ),
    'lunar': TablePalette(
      plate: Color(0xFF392B1A),
      primary: (Color(0xFF785830), Color(0xFF503818)),
      secondary: (Color(0xFF405647), Color(0xFF1C352B)),
    ),
    'sequoia': TablePalette(
      plate: Color(0xFF162D23),
      primary: _green,
      secondary: (Color(0xFF405647), Color(0xFF1C352B)),
    ),
    'horizon': TablePalette(
      plate: Color(0xFF110F20),
      primary: (Color(0xFF874B51), Color(0xFF422139)),
      secondary: (Color(0xFF534881), Color(0xFF231E42)),
    ),
    'spring': TablePalette(
      plate: Color(0xFF042534),
      primary: (Color(0xFF1E746E), Color(0xFF085260)),
      secondary: (Color(0xFF375B72), Color(0xFF193143)),
    ),
  };

  static TablePalette of(BuildContext context) =>
      _byScene[sceneForTheme(TableThemeScope.of(context).sku)] ??
      _byScene['classic']!;

  /// Degradê e cor do texto de um botão no [style] pedido.
  ({Color top, Color bottom, Color text}) button(PixelPanelStyle style) {
    if (style == PixelPanelStyle.primary) {
      return (top: primary.$1, bottom: primary.$2, text: Clareira.cream);
    }
    if (style == PixelPanelStyle.button) {
      return (top: secondary.$1, bottom: secondary.$2, text: Clareira.cream);
    }
    return (top: style.fill, bottom: style.shadow, text: style.onFill);
  }
}

/// Ícone da Clareira (`assets/clareira/<nome>.png`).
class ClareiraIcon extends StatelessWidget {
  const ClareiraIcon(
    this.name, {
    super.key,
    this.sizeAp = 8,
    this.dimmed = false,
  });

  final String name;
  final int sizeAp;
  final bool dimmed;

  @override
  Widget build(BuildContext context) {
    final side = PixelGrid.of(context).toDp(sizeAp);
    return Image.asset(
      'assets/clareira/$name.png',
      width: side,
      height: side,
      fit: BoxFit.contain,
      // os ícones têm 64 px e quase sempre encolhem: `none` comeria linhas do desenho
      filterQuality: FilterQuality.medium,
      gaplessPlayback: true,
      excludeFromSemantics: true,
      color: dimmed ? const Color(0xFF777777) : null,
      colorBlendMode: dimmed ? BlendMode.modulate : null,
    );
  }
}

/// Moldura tripla (bronze, casca, ouro) com miolo em degradê.
class ClareiraFramePainter extends CustomPainter {
  const ClareiraFramePainter({
    required this.apDp,
    required this.top,
    required this.bottom,
    this.edges = const <Color>[
      Clareira.bronze,
      Clareira.bark,
      Clareira.goldEdge,
    ],
    this.diagonal = false,
    this.scanlines = false,
  });

  final double apDp;
  final Color top;
  final Color bottom;

  /// Contornos de 1 ap, de fora para dentro.
  final List<Color> edges;
  final bool diagonal;
  final bool scanlines;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()..isAntiAlias = false;
    var rect = Offset.zero & size;
    // sombra dura no pé
    canvas.drawRect(rect.shift(Offset(0, apDp)), paint..color = Clareira.night);
    for (final c in edges) {
      canvas.drawRect(rect, paint..color = c);
      rect = rect.deflate(apDp);
    }
    if (rect.isEmpty) return;
    canvas.drawRect(
      rect,
      Paint()
        ..isAntiAlias = false
        ..shader = LinearGradient(
          begin: diagonal ? Alignment.topLeft : Alignment.topCenter,
          end: diagonal ? Alignment.bottomRight : Alignment.bottomCenter,
          colors: <Color>[top, bottom],
        ).createShader(rect),
    );
    if (scanlines) {
      paint.color = const Color(0x18061610);
      for (var y = rect.top + 2 * apDp; y < rect.bottom; y += 2 * apDp) {
        canvas.drawRect(Rect.fromLTWH(rect.left, y, rect.width, apDp), paint);
      }
    }
    canvas
      ..drawRect(
        Rect.fromLTWH(rect.left, rect.top, rect.width, apDp),
        paint..color = const Color(0x24FFFFFF),
      )
      ..drawRect(
        Rect.fromLTWH(rect.left, rect.bottom - apDp, rect.width, apDp),
        paint..color = const Color(0xFF041E19),
      );
  }

  @override
  bool shouldRepaint(ClareiraFramePainter old) =>
      old.apDp != apDp ||
      old.top != top ||
      old.bottom != bottom ||
      old.edges != edges ||
      old.diagonal != diagonal ||
      old.scanlines != scanlines;
}

/// Painel dos sheets e diálogos da mesa.
class ClareiraPanel extends StatelessWidget {
  const ClareiraPanel({
    super.key,
    required this.child,
    this.paddingAp = Spacing.s2,
  });

  final Widget child;
  final int paddingAp;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return CustomPaint(
      painter: ClareiraFramePainter(
        apDp: grid.ap,
        top: const Color(0xFF214935),
        bottom: const Color(0xFF0A2922),
        diagonal: true,
      ),
      child: Padding(
        padding: EdgeInsets.all(grid.toDp(3 + paddingAp)),
        child: child,
      ),
    );
  }
}

/// Placa arredondada sobre a mesa (pote, legendas).
class ScenePlate extends StatelessWidget {
  const ScenePlate({super.key, required this.child, this.outlined = false});

  final Widget child;
  final bool outlined;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: BoxDecoration(
      color: TablePalette.of(context).plate,
      borderRadius: BorderRadius.circular(20),
      border: outlined ? Border.all(color: const Color(0xFF827447)) : null,
    ),
    child: child,
  );
}

/// Sheet que sobe do pé da tela (220 ms); com "Reduzir movimento", aparece pronto.
class SheetRise extends StatelessWidget {
  const SheetRise({super.key, required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) {
    if (MediaQuery.maybeDisableAnimationsOf(context) ?? false) return child;
    return TweenAnimationBuilder<double>(
      tween: Tween<double>(begin: 1, end: 0),
      duration: const Duration(milliseconds: 220),
      curve: Curves.easeOut,
      child: child,
      // só o desenho desliza: o alvo de toque já vale no lugar final
      builder: (context, t, child) => FractionalTranslation(
        translation: Offset(0, t),
        transformHitTests: false,
        child: child,
      ),
    );
  }
}
