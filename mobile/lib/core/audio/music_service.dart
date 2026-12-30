/// Trilha "Luz na mata" (`docs/05` §6, D-305): um loop de 60 s em volume de fundo.
///
/// Só toca com "Som" e "Música" ligados, o app em primeiro plano, sem anúncio na tela e sem áudio
/// de outro app. Há um único [MusicService] por fluxo do app, e os pedidos dele ao player são
/// enfileirados, então a trilha nunca se sobrepõe a ela mesma.
library;

import 'dart:async';

import 'package:audioplayers/audioplayers.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';

import 'audio_session.dart';

/// Arquivo da trilha, relativo ao prefixo `assets/` do `AudioCache`.
const String kMusicCacheKey = 'music/luz_na_mata.m4a';

/// Volume da trilha (o mesmo da prévia aprovada).
const double kMusicVolume = 0.36;

/// Canal nativo que diz se outro app está tocando áudio.
const MethodChannel kAudioChannel = MethodChannel('limiar/audio');

/// Onde a trilha sai de fato. O app usa [AudioplayersMusicBackend]; os testes, um fake.
abstract interface class MusicBackend {
  /// Começa o loop, ou retoma de onde parou.
  Future<void> start();

  Future<void> pause();

  /// Há áudio de outro app tocando.
  Future<bool> otherAudioPlaying();

  Future<void> dispose();
}

class MusicService {
  MusicService(this._backend);

  final MusicBackend _backend;

  bool _enabled = false;
  bool _foreground = true;
  bool _adShowing = false;
  bool _playing = false;
  bool _disposed = false;
  Future<void> _queue = Future<void>.value();

  /// "Som" e "Música" ligados. Começa desligado, até os ajustes serem lidos.
  set enabled(bool on) {
    if (_enabled == on) return;
    _enabled = on;
    _sync();
  }

  /// O app está em primeiro plano (`AppLifecycleState.resumed`).
  set foreground(bool on) {
    if (_foreground == on) return;
    _foreground = on;
    _sync();
  }

  /// Um anúncio está abrindo ou na tela.
  set adShowing(bool on) {
    if (_adShowing == on) return;
    _adShowing = on;
    _sync();
  }

  bool get _wanted => !_disposed && _enabled && _foreground && !_adShowing;

  /// Espera os pedidos já feitos ao player.
  @visibleForTesting
  Future<void> get settled => _queue;

  void _sync() {
    _queue = _queue.then((_) => _apply()).catchError((Object e) {
      // som não derruba o app
      debugPrint('MusicService: $e');
    });
  }

  Future<void> _apply() async {
    if (_disposed || _wanted == _playing) return;
    if (!_wanted) {
      await _backend.pause();
      _playing = false;
      return;
    }
    // Música ou podcast de outro app: a trilha fica calada até a próxima volta ao app ou ajuste.
    if (await _backend.otherAudioPlaying() || !_wanted) return;
    await _backend.start();
    _playing = true;
  }

  Future<void> dispose() {
    if (_disposed) return _queue;
    _disposed = true;
    return _queue = _queue
        .then((_) => _backend.dispose())
        .catchError((Object e) => debugPrint('MusicService: $e'));
  }
}

/// Backend real: um `AudioPlayer` em loop, criado no primeiro [start].
class AudioplayersMusicBackend implements MusicBackend {
  AudioPlayer? _player;
  bool _prepared = false;

  @override
  Future<void> start() async {
    // De novo a cada começo: o SDK de anúncios pode ter trocado a sessão de áudio.
    try {
      await AudioPlayer.global.setAudioContext(kAmbientAudioContext);
    } on PlatformException catch (e) {
      debugPrint('MusicService: contexto de áudio: $e');
    }
    final p = _player ??= AudioPlayer();
    if (!_prepared) {
      await p.setReleaseMode(ReleaseMode.loop);
      await p.setVolume(kMusicVolume);
      await p.setSource(AssetSource(kMusicCacheKey));
      _prepared = true;
    }
    await p.resume();
  }

  @override
  Future<void> pause() async => _player?.pause();

  @override
  Future<bool> otherAudioPlaying() async {
    try {
      return await kAudioChannel.invokeMethod<bool>('otherAudioPlaying') ??
          false;
    } on PlatformException catch (e) {
      debugPrint('MusicService: áudio externo: $e');
    } on MissingPluginException catch (e) {
      debugPrint('MusicService: áudio externo: $e');
    }
    return false;
  }

  @override
  Future<void> dispose() async {
    final p = _player;
    _player = null;
    _prepared = false;
    await p?.dispose();
  }
}

/// Backend mudo (testes de widget, ambientes sem plugin).
class SilentMusicBackend implements MusicBackend {
  const SilentMusicBackend();

  @override
  Future<void> start() async {}

  @override
  Future<void> pause() async {}

  @override
  Future<bool> otherAudioPlaying() async => false;

  @override
  Future<void> dispose() async {}
}
