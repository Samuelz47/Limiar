import 'dart:math' as math;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';

import '../../support/fx_fakes.dart';

/// `docs/05` §6: variação de pitch, até 3 `sfx_chip` sobrepostos, tick que sobe e "Som".
void main() {
  late RecordingSfxBackend backend;
  late SfxService sfx;

  setUp(() {
    backend = RecordingSfxBackend();
    sfx = SfxService(backend: backend, random: math.Random(1));
  });

  test('pitch aleatório dentro da faixa de cada SFX', () {
    for (final s in Sfx.values) {
      for (var i = 0; i < 20; i++) {
        sfx.play(s);
      }
    }
    for (final p in backend.played) {
      expect(p.rate, inInclusiveRange(p.sfx.pitchMin, p.sfx.pitchMax));
    }
    final flips = backend.played.where((p) => p.sfx == Sfx.flip);
    expect(<double>{for (final p in flips) p.rate}.length, greaterThan(1));
    expect(Sfx.flip.pitchMin, 0.90);
    expect(Sfx.flip.pitchMax, 1.12);
    expect(Sfx.chip.pitchMax, 1.08);
    expect(Sfx.deal.pitchMin, 0.95);
  });

  test('sfx_chip usa até 3 vozes; os outros, 1', () {
    for (var i = 0; i < 5; i++) {
      sfx
        ..play(Sfx.chip)
        ..play(Sfx.fold);
    }
    expect(
      <int>[
        for (final p in backend.played)
          if (p.sfx == Sfx.chip) p.voice,
      ],
      <int>[0, 1, 2, 0, 1],
    );
    expect(
      <int>{
        for (final p in backend.played)
          if (p.sfx == Sfx.fold) p.voice,
      },
      <int>{0},
    );
  });

  test('tick de 3, 2, 1 s: pitch 1,0 → 1,12 → 1,25', () {
    sfx
      ..tick(3)
      ..tick(2)
      ..tick(1);
    expect(<double>[for (final p in backend.played) p.rate], kTickPitches);
    expect(backend.sounds, everyElement(Sfx.tick));
  });

  test('Som desligado: nada toca', () {
    sfx
      ..enabled = false
      ..play(Sfx.win)
      ..tick(3);
    expect(backend.played, isEmpty);
  });

  test('erro do player não sobe', () async {
    final s = SfxService(backend: _Throwing());
    s.play(Sfx.win);
    await Future<void>.delayed(Duration.zero);
  });
}

class _Throwing implements SfxBackend {
  @override
  Future<void> play(Sfx sfx, {required double rate, required int voice}) =>
      Future<void>.error(StateError('sem plugin'));

  @override
  Future<void> dispose() async {}
}
