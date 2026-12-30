import 'dart:math' as math;

import 'package:flutter/widgets.dart';

/// Os SKUs continuam identificando as mesmas compras no servidor.
const _themes = {
  'theme_graphite': 'classic',
  'theme_night_neon': 'lunar',
  'theme_copper': 'sequoia',
  'theme_aurora': 'horizon',
  'theme_jade': 'jade',
  'theme_spring': 'spring',
};
String sceneForTheme(String? sku) => _themes[sku] ?? 'classic';
const _names = {
  'theme_graphite': 'Clássica',
  'theme_night_neon': 'Cratera Lunar',
  'theme_copper': 'Sequoia',
  'theme_aurora': 'Horizonte',
  'theme_jade': 'Jade',
  'theme_spring': 'Nascente',
  'avatar_fox': 'Ivo',
  'avatar_wolf': 'Cerne',
  'avatar_owl': 'Náira',
  'avatar_robot': 'Dólmen',
  'avatar_cat': 'Minguim',
  'avatar_astronaut': 'Vélar',
};
String cosmeticName(String sku, String fallback) => _names[sku] ?? fallback;

/// Avatares do jogo; qualquer outro SKU (inclusive os aposentados) mostra o Ivo.
const Set<String> kAvatars = <String>{
  'avatar_fox',
  'avatar_wolf',
  'avatar_owl',
  'avatar_robot',
  'avatar_cat',
  'avatar_astronaut',
};
String portraitAsset(String? sku) =>
    'assets/clareira/${kAvatars.contains(sku) ? sku : 'avatar_fox'}.png';

/// Cenário em pixels com uma camada de movimento isolada da interface.
class Scenery extends StatefulWidget {
  const Scenery({super.key, required this.scene, this.animate = true});
  final String scene;
  final bool animate;
  @override
  State<Scenery> createState() => _SceneryState();
}

class _SceneryState extends State<Scenery> with SingleTickerProviderStateMixin {
  late final _time = AnimationController(
    vsync: this,
    duration: const Duration(seconds: 12),
  );
  @override
  void dispose() {
    _time.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final scene = widget.scene;
    final moving =
        widget.animate &&
        !MediaQuery.disableAnimationsOf(context) &&
        const {
          'forest',
          'shop',
          'lake',
          'classic',
          'spring',
          'horizon',
        }.contains(scene);
    if (moving && !_time.isAnimating) {
      _time.repeat();
    }
    if (!moving && _time.isAnimating) {
      _time.stop();
    }
    final wide =
        const {'forest', 'shop', 'lake'}.contains(scene) &&
        MediaQuery.sizeOf(context).shortestSide >= 600;
    return IgnorePointer(
      child: wide
          ? LayoutBuilder(
              builder: (context, box) {
                // Tablet: a arte guarda a proporção e as bordas continuam espelhadas.
                final lake = scene == 'lake';
                final width = box.maxHeight * 200 / (lake ? 176 : 400);
                if (width >= box.maxWidth) return _layers(scene, moving);
                if (lake) {
                  // O lago cobre a largura; corta céu e água, com o horizonte no lugar.
                  return DecoratedBox(
                    position: DecorationPosition.foreground,
                    decoration: const BoxDecoration(
                      gradient: LinearGradient(
                        begin: Alignment.topCenter,
                        end: Alignment.bottomCenter,
                        colors: [Color(0x0004120e), Color(0xff04120e)],
                        stops: [.7, 1],
                      ),
                    ),
                    child: ClipRect(
                      child: OverflowBox(
                        alignment: const Alignment(0, -.31),
                        minHeight: 0,
                        maxHeight: box.maxWidth * 176 / 200,
                        child: SizedBox(
                          height: box.maxWidth * 176 / 200,
                          child: _layers(scene, moving),
                        ),
                      ),
                    ),
                  );
                }
                return ClipRect(
                  child: Stack(
                    alignment: Alignment.center,
                    children: [
                      for (final side in [-1.0, 1.0])
                        Positioned(
                          left: (box.maxWidth - width) / 2 + side * width,
                          width: width,
                          top: 0,
                          bottom: 0,
                          child: Transform.flip(
                            flipX: true,
                            child: _layers(scene, false),
                          ),
                        ),
                      SizedBox(
                        width: width,
                        height: box.maxHeight,
                        child: _layers(scene, moving),
                      ),
                      if (scene == 'shop')
                        // Esconde nas pontas o mercador espelhado.
                        const Positioned.fill(
                          child: DecoratedBox(
                            decoration: BoxDecoration(
                              gradient: LinearGradient(
                                colors: [
                                  Color(0xff04120e),
                                  Color(0x0004120e),
                                  Color(0x0004120e),
                                  Color(0xff04120e),
                                ],
                                stops: [.02, .14, .86, .98],
                              ),
                            ),
                          ),
                        ),
                    ],
                  ),
                );
              },
            )
          : _layers(scene, moving),
    );
  }

  Widget _layers(String scene, bool moving) => Stack(
    alignment: Alignment.center,
    fit: StackFit.expand,
    children: [
      Image.asset(
        'assets/clareira/$scene.png',
        filterQuality: FilterQuality.none,
        fit: BoxFit.fill,
        excludeFromSemantics: true,
        gaplessPlayback: true,
      ),
      if (moving)
        RepaintBoundary(child: CustomPaint(painter: _Motion(scene, _time))),
    ],
  );
}

class _Motion extends CustomPainter {
  _Motion(this.scene, this.time) : super(repaint: time);
  final String scene;
  final Animation<double> time;
  @override
  void paint(Canvas canvas, Size size) {
    final t = time.value * math.pi * 2;
    final paint = Paint()..isAntiAlias = false;
    canvas.scale(size.width / 200, size.height / (scene == 'lake' ? 176 : 400));
    void pixel(num x, num y, num width, num height, int color) {
      paint.color = Color(color);
      canvas.drawRect(
        Rect.fromLTWH(
          x.floorToDouble(),
          y.floorToDouble(),
          width.toDouble(),
          height.toDouble(),
        ),
        paint,
      );
    }

    void glow(double x, double y, double radius, Color color) {
      final center = Offset(x, y);
      final rect = Rect.fromCircle(center: center, radius: radius);
      canvas.drawCircle(
        center,
        radius,
        Paint()
          ..shader = RadialGradient(colors: [color, color.withAlpha(0)])
              .createShader(rect),
      );
    }

    switch (scene) {
      case 'forest':
        glow(100, 119, 21 + math.sin(t * 5) * 4, const Color(0x75ffd663));
        for (var i = 0; i < 28; i++) {
          pixel(
            44 + i * 7 % 19,
            113 + ((i * 37 + i * i * 7) % 30 + time.value * 180) % 30,
            1,
            3,
            0x60e7ffda,
          );
        }
        for (var i = 0; i < 40; i++) {
          final y = 148 + i % 29;
          pixel(
            91 +
                math.sin((y - 136) * .088) * 39 +
                math.sin(i * 32) * (20 + (y - 135) * .52) * .4 +
                math.cos(i + t * 2) * 3,
            y,
            4,
            1,
            0x80deeed0,
          );
        }
        for (var i = 0; i < 36; i++) {
          final u = (i * .618 + time.value) % 1;
          final x = 100 + math.sin(i * 73 + u * 3.6) * 90 * math.sin(u * 2.8);
          final y = 119 + u * 124 + math.sin(t * 2 + i * 51) * 3;
          pixel(
            x,
            y,
            1,
            1,
            const Color(0xffffdf7a)
                .withAlpha((180 * math.sin(u * math.pi)).round())
                .toARGB32(),
          );
        }
      case 'lake':
        for (var i = 0; i < 24; i++) {
          pixel(
            96 + math.sin(i * 71 + t * 2) * 10,
            102 + i,
            2 + i % 7,
            1,
            0x48ffeda3,
          );
        }
      case 'shop':
        for (final x in [26.0, 174.0]) {
          glow(x, 65, 22 + math.sin(t * 14 + x) * 3, const Color(0x60ffba50));
          glow(x, 173, 13 + math.sin(t * 18 + x) * 2, const Color(0x70ffc452));
        }
      case 'classic':
        for (var i = 0; i < 6; i++) {
          final x = ((time.value * 2 + i * .167) % 1) * 290 - 50;
          final y = [32, 342, 16, 365, 43, 326][i];
          for (var j = 0; j < 34; j++) {
            pixel(
              x + j,
              y + math.sin((x + j) / 19 + i) * 4,
              1,
              1,
              j < 14 ? 0x17e3ffe0 : 0x40e3ffe0,
            );
          }
        }
      case 'horizon':
        for (var i = 0; i < 50; i++) {
          final x = i * 131 % 200, y = i * 73 % 340;
          if (math.pow((x - 100) / 94, 2) + math.pow((y - 179) / 134, 2) >
                  1.1 &&
              math.sin(t * 3 + i) > .4) {
            pixel(x, y, 1, 1, 0xafeceeff);
          }
        }
      case 'spring':
        for (var i = 0; i < 25; i++) {
          final angle = i * 3.14 / 12.5 + t;
          pixel(
            100 + math.cos(angle) * 95,
            179 + math.sin(angle) * 135,
            2,
            1,
            0x99b5fff5,
          );
        }
    }
  }

  @override
  bool shouldRepaint(_Motion oldDelegate) =>
      scene != oldDelegate.scene || time != oldDelegate.time;
}
