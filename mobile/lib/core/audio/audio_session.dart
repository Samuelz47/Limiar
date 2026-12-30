/// Contexto de áudio dos efeitos e da trilha (`docs/05` §6).
library;

import 'package:audioplayers/audioplayers.dart';

/// iOS: categoria `ambient` (respeita o modo silencioso e mistura com outros apps; a opção
/// `mixWithOthers` não pode ser posta nela à mão). Android: uso de toque de chamada (segue o modo
/// silencioso) e sem foco de áudio (não pausa o som de outro app).
final AudioContext kAmbientAudioContext = AudioContext(
  android: const AudioContextAndroid(
    usageType: AndroidUsageType.notificationRingtone,
    audioFocus: AndroidAudioFocus.none,
  ),
  iOS: AudioContextIOS(category: AVAudioSessionCategory.ambient),
);
