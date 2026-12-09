import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/lobby/rooms.dart';

void main() {
  test('kRooms espelha rooms de economy.json', () {
    final json = jsonDecode(
      File('../backend/src/Limiar.Server/config/economy.json')
          .readAsStringSync(),
    ) as Map<String, dynamic>;
    final rooms = (json['rooms'] as List<dynamic>).cast<Map<String, dynamic>>();
    expect(kRooms.length, rooms.length);
    for (var i = 0; i < rooms.length; i++) {
      expect(kRooms[i].tier, rooms[i]['tier']);
      expect(kRooms[i].ante, rooms[i]['ante']);
      expect(kRooms[i].minBuyIn, rooms[i]['minBuyIn']);
      expect(kRooms[i].maxBuyIn, rooms[i]['maxBuyIn']);
      expect(kRooms[i].minBalance, rooms[i]['minBalance']);
    }
  });

  test('atalhos de buy-in ficam dentro dos limites', () {
    for (final r in kRooms) {
      for (final v in r.buyInPresets) {
        expect(v, inInclusiveRange(r.minBuyIn, r.maxBuyIn));
      }
    }
  });
}
