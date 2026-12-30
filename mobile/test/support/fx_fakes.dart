import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/audio/music_service.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

import 'hub_fakes.dart';

/// Backend de som que grava cada `play` (SFX e pitch).
class RecordingSfxBackend implements SfxBackend {
  final List<({Sfx sfx, double rate, int voice})> played =
      <({Sfx sfx, double rate, int voice})>[];

  List<Sfx> get sounds => <Sfx>[for (final p in played) p.sfx];

  @override
  Future<void> play(Sfx sfx, {required double rate, required int voice}) async {
    played.add((sfx: sfx, rate: rate, voice: voice));
  }

  @override
  Future<void> dispose() async {}
}

/// Backend da trilha que grava os pedidos e permite simular áudio de outro app.
class RecordingMusicBackend implements MusicBackend {
  final List<String> calls = <String>[];
  bool otherAudio = false;

  bool get playing => calls.lastOrNull == 'start';

  @override
  Future<void> start() async => calls.add('start');

  @override
  Future<void> pause() async => calls.add('pause');

  @override
  Future<bool> otherAudioPlaying() async => otherAudio;

  @override
  Future<void> dispose() async => calls.add('dispose');
}

/// Saída de haptics que grava cada impacto.
class RecordingHaptics implements HapticsSink {
  final List<HapticKind> fired = <HapticKind>[];

  @override
  void fire(HapticKind kind) => fired.add(kind);
}

/// Envelopes `event` da fixture [name] (sem o `ack:Resync` final).
List<EventEnvelope> fixtureEvents(String name) {
  final file = fixtureFiles().firstWhere((f) => f.path.contains(name));
  return <EventEnvelope>[
    for (final line in fixtureLines(file))
      if (line['kind'] == 'event')
        EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>),
  ];
}

/// Uma batida e o evento que a gerou.
typedef BeatOf = ({EventEnvelope event, JuiceBeat beat, TableState after});

/// Reproduz a fixture [name] pelo `reduceTable` do app e devolve as batidas de juice.
List<BeatOf> replayBeats(String name) {
  TableState? s;
  final out = <BeatOf>[];
  for (final e in fixtureEvents(name)) {
    final before = s;
    s = reduceTable(s, e);
    if (s == null || identical(s, before)) continue;
    final beat = beatFor(before, s);
    if (beat != null) out.add((event: e, beat: beat, after: s));
  }
  return out;
}

/// Nomes das 20 fixtures.
List<String> fixtureNames() => <String>[
  for (final f in fixtureFiles()) f.uri.pathSegments.last,
];
