import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';

const String _uuid = 'e1c2a3b4-0000-4000-8000-000000000001';

Map<String, dynamic> _env(String type, Map<String, dynamic> payload) =>
    <String, dynamic>{
      'type': type,
      'tableId': 'tbl',
      'handId': null,
      'stateVersion': 3,
      'serverTime': 1796320800000,
      'payload': payload,
    };

void main() {
  group('cobertura dos schemas', () {
    final schemaDir = Directory('../backend/src/Limiar.Contracts/schemas');
    final names = schemaDir
        .listSync()
        .whereType<File>()
        .map((f) => f.uri.pathSegments.last.replaceAll('.json', ''))
        .toList();

    test('todo event.*.json tem leitor em decodeEventPayload', () {
      final eventNames = names
          .where((n) => n.startsWith('event.'))
          .map((n) => n.substring(6).replaceAll('.private', ''))
          .toSet();
      expect(eventNames, isNotEmpty);
      expect(kEventTypes.toSet(), eventNames);
      for (final type in kEventTypes) {
        // payload vazio: tipo conhecido lê (sem campos obrigatórios) ou reclama do campo
        // que falta; só um tipo SEM leitor devolveria UnknownEventPayload
        try {
          expect(
            decodeEventPayload(type, <String, dynamic>{}),
            isNot(isA<UnknownEventPayload>()),
            reason: type,
          );
        } on ContractFormatException {
          // conhecido
        }
      }
    });

    test('o schema declara o mesmo protocolVersion que o cliente', () {
      // docs/03 §3.1: `pv=1`; mudar o contrato quebrando compatibilidade muda os dois
      final c = File('../backend/src/Limiar.Contracts/Protocol.cs')
          .readAsStringSync();
      expect(c, contains('ProtocolVersion = $kProtocolVersion;'));
      final codes = RegExp(r'"([A-Z_]+)"')
          .allMatches(c.substring(c.indexOf('class ErrorCodes')))
          .map((m) => m.group(1)!)
          .toSet();
      expect(ErrorCodes.all.toSet(), codes);
    });
  });

  group('payloads sem fixture', () {
    test('ServerNotice, ClientOutdated e SessionReplaced', () {
      final notice = EventEnvelope.fromJson(
        _env('ServerNotice', {'code': 'SERVER_DRAINING', 'message': 'x'}),
      );
      expect(notice.payload, isA<ServerNoticePayload>());
      expect(
        (notice.payload as ServerNoticePayload).code,
        ErrorCodes.serverDraining,
      );
      expect(
        EventEnvelope.fromJson(_env('ClientOutdated', {})).payload,
        isA<ClientOutdatedPayload>(),
      );
      expect(
        EventEnvelope.fromJson(_env('SessionReplaced', {})).payload,
        const SessionReplacedPayload(),
      );
    });

    test(
      'tipo de evento desconhecido não quebra: vira UnknownEventPayload',
      () {
        final e = EventEnvelope.fromJson(_env('FuturoEvento', {'x': 1}));
        expect(e.payload, isA<UnknownEventPayload>());
        expect((e.payload as UnknownEventPayload).type, 'FuturoEvento');
      },
    );

    test('RebuyOffer', () {
      final e = EventEnvelope.fromJson(
        _env('RebuyOffer', {
          'deadline': 10,
          'min': 100,
          'max': 600,
          'walletBalance': 900,
        }),
      );
      expect(
        e.payload,
        const RebuyOfferPayload(
          deadline: 10,
          min: 100,
          max: 600,
          walletBalance: 900,
        ),
      );
    });
  });

  group('acks', () {
    test('CommandAck de sucesso e de erro', () {
      final ok = CommandAck.fromJson({
        'ok': true,
        'commandId': _uuid,
        'stateVersion': 1843,
      });
      expect(ok.ok, isTrue);
      expect(ok.stateVersion, 1843);
      expect(ok.error, isNull);

      final err = CommandAck.fromJson({
        'ok': false,
        'commandId': _uuid,
        'error': {'code': 'STALE_TURN', 'message': 'Turno encerrado.'},
      });
      expect(err.ok, isFalse);
      expect(err.error?.code, ErrorCodes.staleTurn);
    });

    test('SyncClockAck traz serverTime', () {
      final ack = SyncClockAck.fromJson({
        'ok': true,
        'commandId': _uuid,
        'payload': {'serverTime': 1796320800123},
      });
      expect(ack.payload?.serverTime, 1796320800123);
    });

    test('ResyncAck de falha não tem payload', () {
      final ack = ResyncAck.fromJson({
        'ok': false,
        'commandId': _uuid,
        'payload': null,
        'error': {'code': 'NOT_SEATED', 'message': 'x'},
      });
      expect(ack.payload, isNull);
      expect(ack.error?.code, ErrorCodes.notSeated);
    });
  });

  group('comandos (docs/03 §3.3)', () {
    test('JoinMatchmaking', () {
      expect(
        const JoinMatchmakingCommand(
          commandId: _uuid,
          tier: 'rookie',
          buyIn: 600,
        ).toJson(),
        {'commandId': _uuid, 'tier': 'rookie', 'buyIn': 600},
      );
    });

    test('PlaceBet: amount só em bet/raise, omitido nas demais', () {
      expect(
        const PlaceBetCommand(
          commandId: _uuid,
          tableId: 'tbl',
          handId: 'h',
          turnId: 57,
          action: BetAction.raise,
          amount: 120,
        ).toJson(),
        {
          'commandId': _uuid,
          'tableId': 'tbl',
          'handId': 'h',
          'turnId': 57,
          'action': 'raise',
          'amount': 120,
        },
      );
      final allIn = const PlaceBetCommand(
        commandId: _uuid,
        tableId: 'tbl',
        handId: 'h',
        turnId: 58,
        action: BetAction.allIn,
      ).toJson();
      expect(allIn['action'], 'allIn');
      expect(allIn.containsKey('amount'), isFalse);
    });

    test('HitOrStay, ChooseReveal, Rebuy, LeaveTable, Resync, SyncClock', () {
      expect(
        const HitOrStayCommand(
          commandId: _uuid,
          tableId: 'tbl',
          handId: 'h',
          turnId: 63,
          decision: HitDecision.hit,
        ).toJson(),
        {
          'commandId': _uuid,
          'tableId': 'tbl',
          'handId': 'h',
          'turnId': 63,
          'decision': 'hit',
        },
      );
      expect(
        const ChooseRevealCommand(
          commandId: _uuid,
          tableId: 'tbl',
          handId: 'h',
          slot: 2,
        ).toJson()['slot'],
        2,
      );
      expect(
        const RebuyCommand(
          commandId: _uuid,
          tableId: 'tbl',
          amount: 400,
        ).toJson()['amount'],
        400,
      );
      expect(
        const LeaveTableCommand(commandId: _uuid, tableId: 'tbl').toJson(),
        {'commandId': _uuid, 'tableId': 'tbl'},
      );
      expect(const ResyncCommand(tableId: 'tbl').toJson(), {'tableId': 'tbl'});
      expect(const SyncClockCommand(clientTime: 5).toJson(), {'clientTime': 5});
      expect(const CancelMatchmakingCommand(commandId: _uuid).toJson(), {
        'commandId': _uuid,
      });
    });
  });

  group('Legal de Betting (docs/03 §3.5): null nunca vira 0', () {
    test('minRaiseTo e allInAmount nulos sobrevivem à leitura', () {
      final legal = LegalDto.fromJson({
        'canCheck': false,
        'callAmount': 40,
        'canFold': true,
        'minBet': null,
        'minRaiseTo': null,
        'maxRaiseTo': null,
        'allInAmount': null,
      }) as BettingLegalDto;
      expect(legal.minRaiseTo, isNull);
      expect(legal.allInAmount, isNull);
      expect(legal.callAmount, 40);
    });

    test('HitOrStay é escolhido por canHit', () {
      final legal = LegalDto.fromJson({'canHit': true, 'canStay': true});
      expect(legal, isA<HitOrStayLegalDto>());
    });
  });

  group('payload inválido vira ContractFormatException com o campo', () {
    test('campo ausente', () {
      expect(
        () => EventEnvelope.fromJson(_env('LimitRolled', {})),
        throwsA(
          isA<ContractFormatException>().having(
            (e) => e.message,
            'message',
            contains('"limit"'),
          ),
        ),
      );
    });

    test('tipo errado', () {
      expect(
        () => EventEnvelope.fromJson(_env('LimitRolled', {'limit': 'sete'})),
        throwsA(isA<ContractFormatException>()),
      );
    });

    test('enum desconhecido', () {
      expect(
        () => EventEnvelope.fromJson(
          _env('PlayerRemoved', {'seat': 1, 'reason': 'abduzido'}),
        ),
        throwsA(isA<ContractFormatException>()),
      );
    });

    test('envelope sem campos obrigatórios', () {
      expect(
        () => EventEnvelope.fromJson(<String, dynamic>{'type': 'X'}),
        throwsA(isA<ContractFormatException>()),
      );
    });
  });

  test('igualdade profunda: dois snapshots iguais são ==', () {
    final line = File('../backend/tests/fixtures/frames/05-raise.jsonl')
        .readAsLinesSync()
        .first;
    final frame =
        (jsonDecode(line) as Map<String, dynamic>)['frame']
            as Map<String, dynamic>;
    final a = EventEnvelope.fromJson(frame);
    final b = EventEnvelope.fromJson(
      jsonDecode(jsonEncode(frame)) as Map<String, dynamic>,
    );
    expect(a, b);
    expect(a.hashCode, b.hashCode);
  });
}
