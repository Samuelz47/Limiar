import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/features/profile/profile_api.dart';

import '../../support/auth_fakes.dart';
import '../../support/shop_fakes.dart';

void main() {
  late FakeRestClient rest;
  late ProfileApi api;

  setUp(() {
    rest = FakeRestClient();
    api = ProfileApi(authedFor(rest));
  });

  test('me: lê o contrato e ignora equipped vazio', () async {
    rest.script.add(
      const RestResponse(200, <String, Object?>{
        'userId': 'u-1',
        'displayName': 'Jogador_482',
        'equipped': <String, Object?>{},
        'seatedTableId': null,
      }),
    );
    final me = await api.me();
    expect(rest.requests.single.path, '/api/me');
    expect(me.displayName, 'Jogador_482');
    expect(me.equipped, isEmpty);
    expect(me.seatedTableId, isNull);
  });

  test('me: lê o equipped por tipo', () async {
    rest.script.add(
      const RestResponse(200, <String, Object?>{
        'userId': 'u-1',
        'displayName': 'x',
        'equipped': <String, Object?>{
          'card_back': 'back_waves',
          'table_theme': 'theme_copper',
          'avatar': 7,
        },
        'seatedTableId': 'T1',
      }),
    );
    final me = await api.me();
    expect(me.equipped, <String, String>{
      'card_back': 'back_waves',
      'table_theme': 'theme_copper',
    });
    expect(me.seatedTableId, 'T1');
  });

  test('wallet: saldo e inPlay do servidor', () async {
    rest.script.add(
      const RestResponse(200, <String, Object?>{
        'balance': 3150,
        'inPlay': 600,
      }),
    );
    final w = await api.wallet();
    expect(rest.requests.single.path, '/api/wallet');
    expect((w.balance, w.inPlay), (3150, 600));
  });

  test(
    'rooms: números do servidor, nome da tabela local, playersOnline',
    () async {
      rest.script.add(
        const RestResponse(200, <Object?>[
          <String, Object?>{
            'tier': 'mid',
            'ante': 50,
            'minBuyIn': 1000,
            'maxBuyIn': 5000,
            'playersOnline': 12,
          },
          <String, Object?>{
            'tier': 'vip',
            'ante': 500,
            'minBuyIn': 9000,
            'maxBuyIn': 90000,
            'playersOnline': 0,
          },
        ]),
      );
      final rooms = await api.rooms();
      expect(rest.requests.single.path, '/api/rooms');
      expect(rooms.first.name, 'Intermediária');
      expect(rooms.first.playersOnline, 12);
      expect(rooms.last.name, 'vip'); // tier novo: o próprio tier
      expect(rooms.last.maxBuyIn, 90000);
    },
  );

  test(
    'status ruim, lista vazia ou campo ausente: ProfileFormatException',
    () async {
      rest.script
        ..add(const RestResponse(500, null))
        ..add(const RestResponse(200, <Object?>[]))
        ..add(const RestResponse(200, <String, Object?>{'balance': 'x'}));
      await expectLater(api.me(), throwsA(isA<ProfileFormatException>()));
      await expectLater(api.rooms(), throwsA(isA<ProfileFormatException>()));
      await expectLater(api.wallet(), throwsA(isA<ProfileFormatException>()));
    },
  );

  test('sem rede: RestNetworkException sobe', () async {
    rest.script.add(const RestNetworkException('timeout'));
    await expectLater(api.wallet(), throwsA(isA<RestNetworkException>()));
  });
}
