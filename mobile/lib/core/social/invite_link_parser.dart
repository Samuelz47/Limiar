import 'room_links.dart';
import 'social_invites.dart';

enum InviteLinkKind { friend, room }

/// Link de convite validado pelos leitores estritos do app (`03` §3.10.3 e §3.11.2).
/// Nunca imprime o código em `toString()`.
final class ParsedInviteLink {
  const ParsedInviteLink({required this.kind, required this.code});

  final InviteLinkKind kind;
  final String code;

  @override
  bool operator ==(Object other) =>
      other is ParsedInviteLink && other.kind == kind && other.code == code;

  @override
  int get hashCode => Object.hash(kind, code);

  @override
  String toString() => 'ParsedInviteLink(${kind.name})';
}

/// Lê links nativos (App Links / Universal Links) passando sempre por [FriendInviteLinks] e
/// [RoomInviteLinks], aceitando também a barra final única `/amigo/#CODIGO` e `/sala/#CODIGO`.
class InviteLinkParser {
  InviteLinkParser(String siteHost)
    : this.from(
        friendLinks: FriendInviteLinks(siteHost),
        roomLinks: RoomInviteLinks(siteHost),
      );

  InviteLinkParser.from({required this.friendLinks, required this.roomLinks})
    : _friendSlashPrefix = 'https://${friendLinks.siteHost}/amigo/#',
      _friendPrefix = 'https://${friendLinks.siteHost}/amigo#',
      _roomSlashPrefix = 'https://${friendLinks.siteHost}/sala/#',
      _roomPrefix = 'https://${friendLinks.siteHost}/sala#';

  final FriendInviteLinks friendLinks;
  final RoomInviteLinks roomLinks;
  final String _friendSlashPrefix;
  final String _friendPrefix;
  final String _roomSlashPrefix;
  final String _roomPrefix;

  ParsedInviteLink? parse(String raw) {
    final friend = _readFriend(raw);
    if (friend != null) {
      return ParsedInviteLink(kind: InviteLinkKind.friend, code: friend);
    }
    final room = _readRoom(raw);
    if (room != null) {
      return ParsedInviteLink(kind: InviteLinkKind.room, code: room);
    }
    return null;
  }

  /// URL canônica (sem barra antes do `#`), aceita por `SocialStore` e `RoomStore`.
  String canonicalUrl(ParsedInviteLink link) => switch (link.kind) {
    InviteLinkKind.friend => friendLinks.build(link.code).toString(),
    InviteLinkKind.room => roomLinks.build(link.code).toString(),
  };

  String? _readFriend(String raw) {
    final direct = friendLinks.read(raw);
    if (direct != null) return direct;
    if (raw.startsWith(_friendSlashPrefix)) {
      return friendLinks.read(
        '$_friendPrefix${raw.substring(_friendSlashPrefix.length)}',
      );
    }
    return null;
  }

  String? _readRoom(String raw) {
    final direct = roomLinks.read(raw);
    if (direct != null) return direct;
    if (raw.startsWith(_roomSlashPrefix)) {
      return roomLinks.read(
        '$_roomPrefix${raw.substring(_roomSlashPrefix.length)}',
      );
    }
    return null;
  }
}
