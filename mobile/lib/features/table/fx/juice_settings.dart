/// Ajustes de juice da mesa (`docs/05` §5.5 e §6): "Som", "Vibração" e "Reduzir movimento".
///
/// - **Som** (padrão ligado): desligado, nenhum SFX toca.
/// - **Vibração** (padrão ligado): desligada, nenhum haptic dispara (`docs/05` §5.5).
/// - **Reduzir movimento** (padrão = `MediaQuery.disableAnimations`): desliga idle, shake, tilt e
///   `uTime`; molas viram transições de 150 ms. A mesa aplica o ajuste reescrevendo
///   `MediaQuery.disableAnimations` para a subárvore (as cartas e o feltro já leem esse valor).
///
/// Os ajustes vivem em memória nesta task (sem pacote de persistência): ver pendência no PR.
library;

import 'dart:io' show Platform;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/audio/sfx_service.dart';
import 'haptics.dart';

@immutable
final class JuiceSettings {
  const JuiceSettings({
    this.sound = true,
    this.vibration = true,
    this.reduceMotion,
  });

  /// "Som" (ícone na barra superior).
  final bool sound;

  /// "Vibração".
  final bool vibration;

  /// "Reduzir movimento". `null` segue o sistema (`MediaQuery.disableAnimations`).
  final bool? reduceMotion;

  /// "Reduzir movimento" efetivo para [context].
  bool reduceMotionIn(BuildContext context) =>
      reduceMotion ?? MediaQuery.maybeDisableAnimationsOf(context) ?? false;

  JuiceSettings copyWith({
    bool? sound,
    bool? vibration,
    Object? reduceMotion = _keep,
  }) =>
      JuiceSettings(
        sound: sound ?? this.sound,
        vibration: vibration ?? this.vibration,
        reduceMotion: identical(reduceMotion, _keep)
            ? this.reduceMotion
            : reduceMotion as bool?,
      );

  @override
  bool operator ==(Object other) =>
      other is JuiceSettings &&
      other.sound == sound &&
      other.vibration == vibration &&
      other.reduceMotion == reduceMotion;

  @override
  int get hashCode => Object.hash(sound, vibration, reduceMotion);
}

const Object _keep = Object();

final juiceSettingsProvider =
    NotifierProvider<JuiceSettingsNotifier, JuiceSettings>(
  JuiceSettingsNotifier.new,
);

class JuiceSettingsNotifier extends Notifier<JuiceSettings> {
  @override
  JuiceSettings build() => const JuiceSettings();

  void setSound(bool on) => state = state.copyWith(sound: on);

  void setVibration(bool on) => state = state.copyWith(vibration: on);

  /// [on] `null` volta a seguir o sistema.
  void setReduceMotion(bool? on) => state = state.copyWith(reduceMotion: on);
}

/// Onde os SFX saem. Padrão: `audioplayers`; nos testes (`FLUTTER_TEST`), mudo, para nenhum
/// teste de widget depender do plugin. Os testes de áudio sobrescrevem com um fake que grava.
final sfxBackendProvider = Provider<SfxBackend>((ref) {
  final SfxBackend backend =
      _underTest ? const SilentSfxBackend() : AudioplayersSfxBackend();
  ref.onDispose(backend.dispose);
  return backend;
});

/// Onde os haptics saem. Padrão: `HapticFeedback` do sistema.
final hapticsSinkProvider = Provider<HapticsSink>(
  (ref) => const SystemHapticsSink(),
);

bool get _underTest =>
    !kIsWeb && Platform.environment.containsKey('FLUTTER_TEST');
