import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';

/// Fixtures da M2-T11: o fio real do servidor, um `.jsonl` por assento (docs/03 §3).
final Directory _framesDir = Directory('../backend/tests/fixtures/frames');

List<File> _fixtureFiles() {
  final files =
      _framesDir
          .listSync()
          .whereType<File>()
          .where((f) => f.path.endsWith('.jsonl'))
          .toList()
        ..sort((a, b) => a.path.compareTo(b.path));
  return files;
}

List<Map<String, dynamic>> _lines(File f) => f
    .readAsLinesSync()
    .where((l) => l.trim().isNotEmpty)
    .map((l) => jsonDecode(l) as Map<String, dynamic>)
    .toList();

/// O servidor omite `null` em uns objetos (`SeatDto`) e escreve `"error": null` em outros
/// (`CommandAck`): o schema não distingue os dois. Para o round-trip, ausente == `null`.
Object? _dropNulls(Object? v) {
  if (v is Map<String, dynamic>) {
    return <String, dynamic>{
      for (final e in v.entries)
        if (e.value != null) e.key: _dropNulls(e.value),
    };
  }
  if (v is List<dynamic>) return v.map(_dropNulls).toList();
  return v;
}

void main() {
  final files = _fixtureFiles();

  test('as 20 fixtures da M2-T11 existem', () {
    expect(files, hasLength(20));
  });

  group('desserializa e reserializa idêntico ao fio', () {
    for (final file in files) {
      final name = file.uri.pathSegments.last;
      test(name, () {
        final lines = _lines(file);
        expect(lines, isNotEmpty);
        for (final line in lines) {
          final kind = line['kind'] as String;
          final frame = line['frame'] as Map<String, dynamic>;
          final where = '$name seq=${line['seq']}';
          if (kind == 'event') {
            final env = EventEnvelope.fromJson(frame);
            expect(
              env.payload,
              isNot(isA<UnknownEventPayload>()),
              reason: '$where: tipo ${env.type} sem DTO',
            );
            expect(
              _dropNulls(env.toJson()),
              _dropNulls(frame),
              reason: '$where ${env.type}',
            );
            // o que o fio manda e o DTO lê tem de voltar igual (== profundo)
            expect(EventEnvelope.fromJson(env.toJson()), env);
          } else if (kind == 'ack:Resync') {
            final ack = ResyncAck.fromJson(frame);
            expect(ack.ok, isTrue, reason: where);
            expect(ack.payload?.payload, isA<TableSnapshotPayload>());
            expect(_dropNulls(ack.toJson()), _dropNulls(frame), reason: where);
          } else {
            fail('$where: kind desconhecido "$kind"');
          }
        }
      });
    }
  });

  test('as fixtures cobrem os tipos de evento que o servidor empurra', () {
    final seen = <String>{};
    for (final file in files) {
      for (final line in _lines(file)) {
        if (line['kind'] == 'event') {
          seen.add((line['frame'] as Map<String, dynamic>)['type'] as String);
        }
      }
    }
    // ServerNotice e ClientOutdated não saem em nenhuma das 20 mãos: ver payloads_test.dart
    final notInFixtures = kEventTypes.toSet().difference(seen);
    expect(notInFixtures, <String>{'ClientOutdated', 'ServerNotice'});
  });

  test(
    'uniões: carta aberta, própria fechada, alheia fechada; legal só do dono',
    () {
      var open = 0,
          own = 0,
          hidden = 0,
          betting = 0,
          hitOrStay = 0,
          nullLegal = 0;
      for (final file in files) {
        for (final line in _lines(file)) {
          if (line['kind'] != 'event') continue;
          final env = EventEnvelope.fromJson(
            line['frame'] as Map<String, dynamic>,
          );
          final p = env.payload;
          if (p is TableSnapshotPayload) {
            for (final s in p.seats) {
              for (final c in s.cards ?? const <CardDto>[]) {
                switch (c) {
                  case PublicCardDto():
                    open++;
                  case OwnCardDto():
                    own++;
                  case HiddenCardDto():
                    hidden++;
                }
              }
            }
          }
          if (p is TurnStartedPayload) {
            switch (p.legal) {
              case BettingLegalDto():
                betting++;
              case HitOrStayLegalDto():
                hitOrStay++;
              case null:
                nullLegal++;
            }
          }
        }
      }
      expect(open, greaterThan(0));
      expect(own, greaterThan(0));
      expect(hidden, greaterThan(0));
      expect(betting, greaterThan(0));
      expect(hitOrStay, greaterThan(0));
      expect(nullLegal, greaterThan(0));
    },
  );
}
