import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/social_invites.dart';

void main() {
  const code = 'K7Q2M9XR4T';
  final rooms = RoomInviteLinks('limiar.example');
  final friends = FriendInviteLinks('limiar.example');

  test('monta e lê o link da sala; o de amizade nunca vale como ele', () {
    final link = rooms.build('k7q2m-9xr4t').toString();
    expect(link, 'https://limiar.example/sala#$code');
    expect(rooms.read(link), code);
    expect(friends.read(link), isNull);
    expect(rooms.read(friends.build(code).toString()), isNull);
    expect(rooms.build('curto'), isNull);
  });

  test('leitura estrita', () {
    for (final raw in [
      'http://limiar.example/sala#$code',
      'https://limiar.example:443/sala#$code',
      'https://@limiar.example/sala#$code',
      'https://limiar.example.evil.test/sala#$code',
      'https://limiar.example/sala/#$code',
      'https://limiar.example/sala?x=1#$code',
      'https://limiar.example/s%61la#$code',
      'https://limiar.example/sala#${code.toLowerCase()}',
      'https://limiar.example/sala#${code}A',
      'https://limiar.example/sala#K7Q2M9XR4O',
      'https://limiar.example/sala#$code\n',
      ' https://limiar.example/sala#$code',
      'https://limiar.example/sala#https://limiar.example/amigo#$code',
      '',
    ]) {
      expect(rooms.read(raw), isNull, reason: raw);
    }
    expect(() => RoomInviteLinks('a/b'), throwsArgumentError);
  });
}
