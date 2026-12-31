import 'social_invites.dart';

/// Link da sala de espera, `https://<site>/sala#CODIGO` (`03` §3.11.2). O código tem o formato e a
/// leitura estrita do link de amizade, mas um nunca vale como o outro.
class RoomInviteLinks {
  RoomInviteLinks(String siteHost)
    : _friend = FriendInviteLinks(siteHost),
      _prefix = 'https://$siteHost/sala#',
      _friendPrefix = 'https://$siteHost/amigo#';

  final FriendInviteLinks _friend;
  final String _prefix;
  final String _friendPrefix;

  Uri? build(String input) {
    final code = normalizeFriendCode(input);
    return code == null ? null : Uri.parse('$_prefix$code');
  }

  String? read(String raw) => raw.startsWith(_prefix)
      ? _friend.read('$_friendPrefix${raw.substring(_prefix.length)}')
      : null;
}
