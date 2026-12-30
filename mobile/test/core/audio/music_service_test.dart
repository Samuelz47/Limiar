import 'dart:async';
import 'dart:io';

import 'package:audioplayers/audioplayers.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/audio_session.dart';
import 'package:limiar/core/audio/music_service.dart';
import 'package:limiar/core/audio/sfx_service.dart';

import '../../support/fx_fakes.dart';

/// `docs/05` §6 (D-305): a trilha toca uma só vez, e só quando pode.
void main() {
  late RecordingMusicBackend backend;
  late MusicService music;

  setUp(() {
    backend = RecordingMusicBackend();
    music = MusicService(backend);
  });

  Future<void> set(void Function() change) async {
    change();
    await music.settled;
  }

  test('desligada até os ajustes ligarem; ligar de novo não repete', () async {
    expect(backend.calls, isEmpty);
    await set(() => music.enabled = true);
    await set(() => music.enabled = true);
    expect(backend.calls, <String>['start']);
    await set(() => music.enabled = false);
    expect(backend.calls, <String>['start', 'pause']);
  });

  test('segundo plano pausa e só retoma se ligada', () async {
    await set(() => music.enabled = true);
    await set(() => music.foreground = false);
    expect(backend.playing, isFalse);
    await set(() => music.foreground = true);
    expect(backend.playing, isTrue);
    await set(() => music.foreground = false);
    await set(() => music.enabled = false);
    await set(() => music.foreground = true);
    expect(backend.calls, <String>['start', 'pause', 'start', 'pause']);
  });

  test('anúncio na tela pausa; voltar ao app não toca por cima dele', () async {
    await set(() => music.enabled = true);
    await set(() => music.adShowing = true);
    await set(() => music.foreground = false);
    await set(() => music.foreground = true);
    expect(backend.playing, isFalse);
    await set(() => music.adShowing = false);
    expect(backend.playing, isTrue);
  });

  test('com áudio de outro app não começa; tenta de novo na volta', () async {
    backend.otherAudio = true;
    await set(() => music.enabled = true);
    expect(backend.calls, isEmpty);
    backend.otherAudio = false;
    await set(() => music.foreground = false);
    await set(() => music.foreground = true);
    expect(backend.calls, <String>['start']);
  });

  test('mudanças em rajada terminam no último estado', () async {
    music
      ..enabled = true
      ..enabled = false
      ..enabled = true
      ..foreground = false;
    await music.settled;
    expect(backend.playing, isFalse);
  });

  test('dispose libera o player e nada mais toca', () async {
    await set(() => music.enabled = true);
    await music.dispose();
    await set(() => music.foreground = false);
    await set(() => music.foreground = true);
    expect(backend.calls, <String>['start', 'dispose']);
  });

  test('o pubspec leva a trilha e os 17 SFX; a origem fica fora', () {
    final pubspec = File('pubspec.yaml').readAsStringSync();
    expect(Sfx.values, hasLength(17));
    for (final asset in <String>[
      'assets/$kMusicCacheKey',
      for (final s in Sfx.values) s.asset,
    ]) {
      expect(pubspec, contains('- $asset\n'));
      expect(File(asset).existsSync(), isTrue, reason: asset);
    }
    expect(pubspec, isNot(contains('- assets/sfx/sources.json')));
    expect(pubspec, isNot(contains('- assets/music/sources.json')));
    var total = 0;
    for (final s in Sfx.values) {
      final size = File(s.asset).lengthSync();
      expect(size, lessThan(40000), reason: s.file);
      total += size;
    }
    expect(total, lessThan(600 * 1024));
    expect(File('assets/$kMusicCacheKey').lengthSync(), lessThan(800 * 1024));
  });

  test('desligar enquanto checa áudio externo não inicia a trilha', () async {
    final gate = Completer<bool>();
    final slow = _GatedMusicBackend(gate);
    final m = MusicService(slow);
    m.enabled = true;
    await Future<void>.delayed(Duration.zero);
    m.enabled = false;
    gate.complete(false);
    await m.settled;
    expect(slow.calls, isEmpty);
  });

  test('contexto de áudio respeita modo silencioso e não toma foco', () {
    expect(kAmbientAudioContext.iOS.category, AVAudioSessionCategory.ambient);
    expect(
      kAmbientAudioContext.android.usageType,
      AndroidUsageType.notificationRingtone,
    );
    expect(kAmbientAudioContext.android.audioFocus, AndroidAudioFocus.none);
  });
}

class _GatedMusicBackend implements MusicBackend {
  _GatedMusicBackend(this._gate);

  final Completer<bool> _gate;
  final List<String> calls = <String>[];

  @override
  Future<void> start() async => calls.add('start');

  @override
  Future<void> pause() async => calls.add('pause');

  @override
  Future<bool> otherAudioPlaying() => _gate.future;

  @override
  Future<void> dispose() async => calls.add('dispose');
}
