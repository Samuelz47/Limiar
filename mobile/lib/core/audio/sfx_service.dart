/// Efeitos sonoros do MVP (`docs/05` §6): 15 `.ogg` em `assets/sfx/`, sem música.
///
/// O serviço só **toca**: quem decide o gatilho é a camada de juice da mesa (`features/table/fx`),
/// que reage aos eventos do servidor. "Som" desligado (`docs/05` §6, ícone na barra superior) não
/// toca nada. A variação de pitch é cosmética e sorteada por um [math.Random] injetável.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:audioplayers/audioplayers.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart' show PlatformException;

/// Os 15 SFX de `docs/05` §6, com arquivo e faixa de pitch.
enum Sfx {
  shuffle('shuffle.ogg'),
  deal('deal.ogg', pitchMin: 0.95, pitchMax: 1.05),
  flip('flip.ogg', pitchMin: 0.90, pitchMax: 1.12),
  chip('chip.ogg', pitchMin: 0.95, pitchMax: 1.08, maxOverlap: 3),
  chipsCollect('chips_collect.ogg'),
  check('check.ogg'),
  fold('fold.ogg'),
  allin('allin.ogg'),
  turn('turn.ogg'),
  tick('tick.ogg'),
  win('win.ogg'),
  bust('bust.ogg'),
  save('save.ogg'),
  ui('ui_click.ogg'),
  purchase('purchase.ogg');

  const Sfx(
    this.file, {
    this.pitchMin = 1,
    this.pitchMax = 1,
    this.maxOverlap = 1,
  });

  /// Nome do arquivo em `assets/sfx/`.
  final String file;

  /// Faixa do pitch aleatório (`1..1` = sem variação).
  final double pitchMin;
  final double pitchMax;

  /// Quantas instâncias podem tocar sobrepostas (`sfx_chip`: até 3).
  final int maxOverlap;

  /// Caminho do asset (como o `pubspec.yaml` registra).
  String get asset => 'assets/sfx/$file';

  /// Caminho relativo ao prefixo `assets/` do `AudioCache`.
  String get cacheKey => 'sfx/$file';
}

/// Pitch do `sfx_tick` nos segundos 3, 2 e 1 do seu turno (`docs/05` §6: 1,0 → 1,12 → 1,25).
const List<double> kTickPitches = <double>[1.0, 1.12, 1.25];

/// Onde o som sai de fato. O app usa [AudioplayersSfxBackend]; os testes, um fake que grava.
abstract interface class SfxBackend {
  /// Toca [sfx] com [rate] (1 = original), na [voice] (0..`maxOverlap − 1`).
  Future<void> play(Sfx sfx, {required double rate, required int voice});

  Future<void> dispose();
}

/// Toca os SFX respeitando "Som" e a sobreposição máxima de cada um.
class SfxService {
  SfxService({required SfxBackend backend, math.Random? random})
      : _backend = backend,
        _random = random ?? math.Random();

  final SfxBackend _backend;
  final math.Random _random;
  final Map<Sfx, int> _nextVoice = <Sfx, int>{};

  /// "Som" (padrão ligado).
  bool enabled = true;

  /// Toca [sfx]. [pitch] força o pitch (o `sfx_tick` usa [kTickPitches]); sem ele, sorteia na
  /// faixa do SFX. Erros do player (asset, plataforma) nunca sobem: som não derruba a mesa.
  void play(Sfx sfx, {double? pitch}) {
    if (!enabled) return;
    final rate = pitch ?? _pitchFor(sfx);
    final voice = _nextVoice[sfx] ?? 0;
    _nextVoice[sfx] = (voice + 1) % sfx.maxOverlap;
    unawaited(
      _backend.play(sfx, rate: rate, voice: voice).catchError((Object e) {
        debugPrint('SfxService: ${sfx.name} falhou: $e');
      }),
    );
  }

  /// `sfx_tick` do segundo [secondsLeft] (3, 2 ou 1) do seu turno.
  void tick(int secondsLeft) {
    final i = (3 - secondsLeft).clamp(0, kTickPitches.length - 1);
    play(Sfx.tick, pitch: kTickPitches[i]);
  }

  double _pitchFor(Sfx sfx) => sfx.pitchMin == sfx.pitchMax
      ? sfx.pitchMin
      : sfx.pitchMin + _random.nextDouble() * (sfx.pitchMax - sfx.pitchMin);

  Future<void> dispose() => _backend.dispose();
}

/// Backend real (`audioplayers`, `docs/05` §6): um `AudioPlayer` por voz, em modo
/// `lowLatency`, criado na primeira vez. O contexto de áudio é "ambient" no iOS (respeita o modo
/// silencioso) e não pede foco no Android (não pausa a música de outro app).
class AudioplayersSfxBackend implements SfxBackend {
  AudioplayersSfxBackend();

  final Map<(Sfx, int), AudioPlayer> _players = <(Sfx, int), AudioPlayer>{};
  bool _contextSet = false;

  static final AudioContext _context = AudioContextConfig(
    respectSilence: true,
    focus: AudioContextConfigFocus.mixWithOthers,
  ).build();

  Future<AudioPlayer> _player(Sfx sfx, int voice) async {
    if (!_contextSet) {
      _contextSet = true;
      try {
        await AudioPlayer.global.setAudioContext(_context);
      } on PlatformException catch (e) {
        debugPrint('SfxService: contexto de áudio: $e');
      }
    }
    final existing = _players[(sfx, voice)];
    if (existing != null) return existing;
    final p = AudioPlayer(playerId: 'sfx_${sfx.name}_$voice');
    await p.setPlayerMode(PlayerMode.lowLatency);
    await p.setReleaseMode(ReleaseMode.stop);
    await p.setSource(AssetSource(sfx.cacheKey));
    _players[(sfx, voice)] = p;
    return p;
  }

  @override
  Future<void> play(Sfx sfx, {required double rate, required int voice}) async {
    final p = await _player(sfx, voice);
    await p.stop();
    await p.setPlaybackRate(rate);
    await p.resume();
  }

  @override
  Future<void> dispose() async {
    final all = _players.values.toList();
    _players.clear();
    for (final p in all) {
      await p.dispose();
    }
  }
}

/// Backend mudo (testes de widget que não ouvem som, ambientes sem plugin).
class SilentSfxBackend implements SfxBackend {
  const SilentSfxBackend();

  @override
  Future<void> play(
    Sfx sfx, {
    required double rate,
    required int voice,
  }) async {}

  @override
  Future<void> dispose() async {}
}
