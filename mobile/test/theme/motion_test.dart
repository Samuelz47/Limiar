import 'package:flutter/animation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/motion.dart';

import '../support/docs.dart';

/// `CardMotion` tem que bater com `docs/05` §5.1 e §5.5 (o doc é a fonte; DoD da M3-T7).
void main() {
  final doc = readDoc05();
  final cards = docSection(doc, '### 5.1 Cartas', '### 5.2');
  final reduce = docSection(doc, '### 5.5 Acessibilidade', '## 6.');

  /// Linha da tabela de §5.1 cujo efeito é [name].
  String row(String name) {
    final line = cards
        .split('\n')
        .where((l) => l.startsWith('| **$name**'))
        .toList();
    expect(line, hasLength(1), reason: 'linha "$name" em 05 §5.1');
    return line.single;
  }

  /// "1,06" → 1.06.
  double num(String s) =>
      double.parse(s.replaceAll(',', '.').replaceAll('−', '-'));

  void expectSpring(String text, SpringDescription spring, {String? where}) {
    final m = RegExp(r'(?:mass (\d+), )?stiffness (\d+), damping (\d+)')
        .firstMatch(text);
    expect(m, isNotNull, reason: where);
    expect(spring.mass, num(m!.group(1) ?? '1'), reason: where);
    expect(spring.stiffness, num(m.group(2)!), reason: where);
    expect(spring.damping, num(m.group(3)!), reason: where);
  }

  Duration ms(String text, RegExp re) {
    final m = re.firstMatch(text);
    expect(m, isNotNull, reason: re.pattern);
    return Duration(milliseconds: int.parse(m!.group(1)!));
  }

  test('idle', () {
    final r = row('Idle');
    expect(r, contains('sin(2π·t/P + φ) × 1 ap'));
    expect(CardMotion.idleAmplitudeAp, 1);
    final rot = RegExp(r'P·(\d+,\d+)\) \+ φ\) × (\d+,\d+)°').firstMatch(r)!;
    expect(CardMotion.idleRotationPeriodFactor, num(rot.group(1)!));
    expect(CardMotion.idleRotationDeg, num(rot.group(2)!));
    final p = RegExp(r'\[(\d+,\d+) s; (\d+,\d+) s\]').firstMatch(r)!;
    expect(CardMotion.idlePeriodMin.inMilliseconds, num(p.group(1)!) * 1000);
    expect(CardMotion.idlePeriodMax.inMilliseconds, num(p.group(2)!) * 1000);
  });

  test('distribuir / comprar', () {
    final r = row('Distribuir / comprar');
    expectSpring(r, CardMotion.dealSpring);
    final deg = RegExp(r'rotação inicial (−?\d+)° → 0°').firstMatch(r)!;
    expect(CardMotion.dealStartRotationDeg, num(deg.group(1)!));
    expect(
      CardMotion.dealStagger,
      ms(r, RegExp(r'intervalo de (\d+) ms entre cartas')),
    );
  });

  test('virar', () {
    final r = row('Virar');
    final halves = RegExp(r'\((\d+) ms, (ease\w+)\)').allMatches(r).toList();
    expect(halves, hasLength(2));
    expect(CardMotion.flipHalf.inMilliseconds, int.parse(halves[0].group(1)!));
    expect(CardMotion.flipHalf.inMilliseconds, int.parse(halves[1].group(1)!));
    expect(halves[0].group(2), 'easeIn');
    expect(halves[1].group(2), 'easeOut');
    expect(CardMotion.flipInCurve, Curves.easeIn);
    expect(CardMotion.flipOutCurve, Curves.easeOut);
    expectSpring(r, CardMotion.flipOvershootSpring);
    final v = RegExp(r'velocidade (\d+(?:,\d+)?)/s').firstMatch(r)!;
    expect(CardMotion.flipOvershootVelocity, num(v.group(1)!));
  });

  test('selecionar', () {
    final r = row('Selecionar');
    final lift = RegExp(r'Sobe (−?\d+) ap, escala (\d+,\d+)').firstMatch(r)!;
    expect(CardMotion.selectLiftAp, num(lift.group(1)!));
    expect(CardMotion.selectScale, num(lift.group(2)!));
    expectSpring(r, CardMotion.selectSpring);
    final dim = RegExp(r'escurecem para (\d+)%').firstMatch(r)!;
    expect(
      CardMotion.dimmedBrightness * 100,
      closeTo(num(dim.group(1)!), 1e-9),
    );
  });

  test('tilt pseudo-3D', () {
    final r = row('Tilt pseudo-3D');
    final p = RegExp(r'setEntry\(3, 2, (\d+\.\d+)\)').firstMatch(r)!;
    expect(CardMotion.tiltPerspective, num(p.group(1)!));
    final theta = RegExp(r'`θ` máx\. (\d+)°').firstMatch(r)!;
    expect(CardMotion.tiltMaxDeg, num(theta.group(1)!));
    final glare = RegExp(
      r'faixa de brilho de (\d+) ap \(`paper100` → branco (\d+)%\)',
    ).firstMatch(r)!;
    expect(CardMotion.glareWidthAp, num(glare.group(1)!));
    expect(
      CardMotion.glareWhiteOpacity * 100,
      closeTo(num(glare.group(2)!), 1e-9),
    );
    expectSpring(
      r.substring(r.indexOf('Ao soltar')),
      CardMotion.tiltReleaseSpring,
    );
  });

  test('desistir', () {
    final r = row('Desistir');
    final m = RegExp(
      r'deslizam (\d+) ap para baixo, inclinam (\d+)° e somem \((\d+) ms, (\w+)\)',
    ).firstMatch(r)!;
    expect(CardMotion.foldSlideAp, num(m.group(1)!));
    expect(CardMotion.foldRotationDeg, num(m.group(2)!));
    expect(CardMotion.foldDuration.inMilliseconds, int.parse(m.group(3)!));
    expect(m.group(4), 'easeIn');
    expect(CardMotion.foldCurve, Curves.easeIn);
  });

  test('revelação simultânea e showdown', () {
    expect(
      CardMotion.revealStagger,
      ms(row('Revelação simultânea'), RegExp(r'(\d+) ms de diferença')),
    );
    final s = row('Showdown');
    expect(CardMotion.showdownStagger, ms(s, RegExp(r'\((\d+) ms\)')));
    final lift = RegExp(r'sobe (\d+) ap').firstMatch(s)!;
    expect(CardMotion.showdownLiftAp, num(lift.group(1)!));
  });

  test('reduzir movimento: molas viram transições de 150 ms (§5.5)', () {
    expect(
      CardMotion.reducedTransition,
      ms(reduce, RegExp(r'Molas viram transições de (\d+) ms')),
    );
  });
}
