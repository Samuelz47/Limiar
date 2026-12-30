/// Ajustes de juice (`docs/05` §5.5 e §6): "Som", "Música", "Vibração" e "Reduzir movimento".
///
/// - **Som** (padrão ligado): interruptor geral; desligado, nem SFX nem trilha.
/// - **Música** (padrão ligado): só a trilha. Desligar o Som não muda essa preferência.
/// - **Vibração** (padrão ligado): desligada, nenhum haptic dispara (`docs/05` §5.5).
/// - **Reduzir movimento** (padrão = `MediaQuery.disableAnimations`): desliga idle, shake, tilt e
///   `uTime`; molas viram transições de 150 ms. A mesa aplica o ajuste reescrevendo
///   `MediaQuery.disableAnimations` para a subárvore (as cartas e o feltro já leem esse valor).
///
/// Os quatro ficam guardados no aparelho ([JuiceSettingsStore], P-45); nada vai ao servidor.
library;

import 'dart:async';
import 'dart:io' show Platform;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../../core/audio/music_service.dart';
import '../../../core/audio/sfx_service.dart';
import 'haptics.dart';

@immutable
final class JuiceSettings {
  const JuiceSettings({
    this.sound = true,
    this.music = true,
    this.vibration = true,
    this.reduceMotion,
  });

  /// "Som" (ícone na barra superior).
  final bool sound;

  /// "Música" (a trilha, sob o [sound]).
  final bool music;

  /// "Vibração".
  final bool vibration;

  /// "Reduzir movimento". `null` segue o sistema (`MediaQuery.disableAnimations`).
  final bool? reduceMotion;

  /// "Reduzir movimento" efetivo para [context].
  bool reduceMotionIn(BuildContext context) =>
      reduceMotion ?? MediaQuery.maybeDisableAnimationsOf(context) ?? false;

  JuiceSettings copyWith({
    bool? sound,
    bool? music,
    bool? vibration,
    Object? reduceMotion = _keep,
  }) => JuiceSettings(
    sound: sound ?? this.sound,
    music: music ?? this.music,
    vibration: vibration ?? this.vibration,
    reduceMotion: identical(reduceMotion, _keep)
        ? this.reduceMotion
        : reduceMotion as bool?,
  );

  @override
  bool operator ==(Object other) =>
      other is JuiceSettings &&
      other.sound == sound &&
      other.music == music &&
      other.vibration == vibration &&
      other.reduceMotion == reduceMotion;

  @override
  int get hashCode => Object.hash(sound, music, vibration, reduceMotion);
}

const Object _keep = Object();

/// Ajustes guardados no aparelho (`shared_preferences`, P-45). O app cria um só, chama [load]
/// antes do `runApp` e o mantém vivo; [current] é o valor da sessão.
///
/// Falha de leitura ou de gravação nunca sobe: vale o padrão, e o ajuste segue em memória.
class JuiceSettingsStore {
  JuiceSettingsStore({Future<SharedPreferences> Function()? open})
    : _open = open ?? SharedPreferences.getInstance;

  static const String soundKey = 'juice.sound';
  static const String musicKey = 'juice.music';
  static const String vibrationKey = 'juice.vibration';

  /// Ausente = segue o sistema.
  static const String reduceMotionKey = 'juice.reduceMotion';

  final Future<SharedPreferences> Function() _open;

  JuiceSettings _current = const JuiceSettings();
  JuiceSettings get current => _current;

  /// Lê o que foi salvo. [timeout] impede que um armazenamento travado segure a abertura do app.
  Future<void> load({Duration timeout = const Duration(seconds: 2)}) async {
    try {
      final prefs = await _open().timeout(timeout);
      bool? read(String key) {
        try {
          return prefs.getBool(key);
        } on Object catch (e) {
          debugPrint('JuiceSettingsStore: leitura de $key falhou: $e');
          return null;
        }
      }

      const defaults = JuiceSettings();
      _current = JuiceSettings(
        sound: read(soundKey) ?? defaults.sound,
        music: read(musicKey) ?? defaults.music,
        vibration: read(vibrationKey) ?? defaults.vibration,
        reduceMotion: read(reduceMotionKey),
      );
    } on Object catch (e) {
      debugPrint('JuiceSettingsStore: leitura falhou: $e');
    }
  }

  /// Grava só o que mudou, para uma leitura que falhou não apagar os outros ajustes salvos.
  Future<void> save(JuiceSettings next) async {
    final before = _current;
    _current = next;
    try {
      final prefs = await _open();
      await <Future<bool>>[
        if (next.sound != before.sound) prefs.setBool(soundKey, next.sound),
        if (next.music != before.music) prefs.setBool(musicKey, next.music),
        if (next.vibration != before.vibration)
          prefs.setBool(vibrationKey, next.vibration),
        if (next.reduceMotion != before.reduceMotion)
          next.reduceMotion == null
              ? prefs.remove(reduceMotionKey)
              : prefs.setBool(reduceMotionKey, next.reduceMotion!),
      ].wait;
    } on Object catch (e) {
      debugPrint('JuiceSettingsStore: gravação falhou: $e');
    }
  }
}

/// O [JuiceSettingsStore] do app. `null` (testes, ferramentas): ajustes só em memória.
final juiceSettingsStoreProvider = Provider<JuiceSettingsStore?>((ref) => null);

final juiceSettingsProvider =
    NotifierProvider<JuiceSettingsNotifier, JuiceSettings>(
      JuiceSettingsNotifier.new,
    );

class JuiceSettingsNotifier extends Notifier<JuiceSettings> {
  @override
  JuiceSettings build() =>
      ref.read(juiceSettingsStoreProvider)?.current ?? const JuiceSettings();

  void setSound(bool on) => _set(state.copyWith(sound: on));

  void setMusic(bool on) => _set(state.copyWith(music: on));

  void setVibration(bool on) => _set(state.copyWith(vibration: on));

  /// [on] `null` volta a seguir o sistema.
  void setReduceMotion(bool? on) => _set(state.copyWith(reduceMotion: on));

  void _set(JuiceSettings next) {
    state = next;
    final store = ref.read(juiceSettingsStoreProvider);
    if (store != null) unawaited(store.save(next));
  }
}

/// Onde os SFX saem. Padrão: `audioplayers`; nos testes (`FLUTTER_TEST`), mudo, para nenhum
/// teste de widget depender do plugin. Os testes de áudio sobrescrevem com um fake que grava.
final sfxBackendProvider = Provider<SfxBackend>((ref) {
  final SfxBackend backend = _underTest
      ? const SilentSfxBackend()
      : AudioplayersSfxBackend();
  ref.onDispose(backend.dispose);
  return backend;
});

/// Onde a trilha sai. Padrão: `audioplayers`; nos testes, mudo. Quem cuida do `dispose` é o
/// `MusicService` dono do backend.
final musicBackendProvider = Provider<MusicBackend>(
  (ref) => _underTest ? const SilentMusicBackend() : AudioplayersMusicBackend(),
);

/// Onde os haptics saem. Padrão: `HapticFeedback` do sistema.
final hapticsSinkProvider = Provider<HapticsSink>(
  (ref) => const SystemHapticsSink(),
);

bool get _underTest =>
    !kIsWeb && Platform.environment.containsKey('FLUTTER_TEST');
