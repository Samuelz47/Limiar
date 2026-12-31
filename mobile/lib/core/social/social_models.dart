import 'social_invites.dart';

typedef _Json = Map<String, dynamic>;

class SocialNickname {
  const SocialNickname(this.nickname, this.nextChangeAt);

  final String? nickname;

  /// Epoch ms UTC.
  final int? nextChangeAt;

  factory SocialNickname.fromJson(Object? json) {
    final data = _object(json);
    if (!data.containsKey('nickname')) throw _malformed;
    return SocialNickname(
      _optional<String>(data, 'nickname'),
      _optional<int>(data, 'nextChangeAt'),
    );
  }
}

class FriendsSnapshot {
  FriendsSnapshot({
    required this.code,
    required Iterable<Friend> friends,
    required Iterable<IncomingFriendRequest> incoming,
    required Iterable<OutgoingFriendRequest> outgoing,
    required Iterable<BlockedFriend> blocked,
  }) : friends = List.unmodifiable(friends),
       incoming = List.unmodifiable(incoming),
       outgoing = List.unmodifiable(outgoing),
       blocked = List.unmodifiable(blocked);

  final String code;
  final List<Friend> friends;
  final List<IncomingFriendRequest> incoming;
  final List<OutgoingFriendRequest> outgoing;
  final List<BlockedFriend> blocked;

  factory FriendsSnapshot.fromJson(Object? json) {
    final data = _object(json);
    return FriendsSnapshot(
      code: parseFriendCode(data),
      friends: _list(data, 'friends', Friend.fromJson),
      incoming: _list(data, 'incoming', IncomingFriendRequest.fromJson),
      outgoing: _list(data, 'outgoing', OutgoingFriendRequest.fromJson),
      blocked: _list(data, 'blocked', BlockedFriend.fromJson),
    );
  }
}

class Friend {
  const Friend(this.friendId, this.nickname, this.avatarSku, this.since);

  final String friendId;
  final String nickname;
  final String? avatarSku;
  final int since;

  factory Friend.fromJson(Object? json) {
    final data = _object(json);
    return Friend(
      _required<String>(data, 'friendId'),
      _required<String>(data, 'nickname'),
      _optional<String>(data, 'avatarSku'),
      _required<int>(data, 'since'),
    );
  }
}

class IncomingFriendRequest {
  const IncomingFriendRequest(
    this.requestId,
    this.nickname,
    this.avatarSku,
    this.createdAt,
  );

  final String requestId;
  final String nickname;
  final String? avatarSku;
  final int createdAt;

  factory IncomingFriendRequest.fromJson(Object? json) {
    final data = _object(json);
    return IncomingFriendRequest(
      _required<String>(data, 'requestId'),
      _required<String>(data, 'nickname'),
      _optional<String>(data, 'avatarSku'),
      _required<int>(data, 'createdAt'),
    );
  }
}

class OutgoingFriendRequest {
  const OutgoingFriendRequest(this.requestId, this.createdAt, this.expiresAt);

  final String requestId;
  final int createdAt;
  final int expiresAt;

  factory OutgoingFriendRequest.fromJson(Object? json) {
    final data = _object(json);
    return OutgoingFriendRequest(
      _required<String>(data, 'requestId'),
      _required<int>(data, 'createdAt'),
      _required<int>(data, 'expiresAt'),
    );
  }
}

class BlockedFriend {
  const BlockedFriend(this.blockId, this.nickname, this.since);

  final String blockId;
  final String nickname;
  final int since;

  factory BlockedFriend.fromJson(Object? json) {
    final data = _object(json);
    return BlockedFriend(
      _required<String>(data, 'blockId'),
      _required<String>(data, 'nickname'),
      _required<int>(data, 'since'),
    );
  }
}

enum FriendRequestStatus { pending, friends }

enum SocialReportReason {
  offensiveName('offensive_name'),
  harassment('harassment'),
  other('other');

  const SocialReportReason(this.wireName);

  final String wireName;
}

/// Identifica uma relação pelo id que o servidor devolveu ao jogador.
class SocialTarget {
  const SocialTarget.friend(String id) : _key = 'friendId', _id = id;
  const SocialTarget.request(String id) : _key = 'requestId', _id = id;

  final String _key;
  final String _id;

  Map<String, String> toJson() => {_key: _id};
}

const _malformed = FormatException('Resposta social fora do contrato');

String parseFriendCode(Object? json) {
  final code = _required<String>(_object(json), 'code');
  if (!isCanonicalFriendCode(code)) throw _malformed;
  return code;
}

_Json _object(Object? json) => json is _Json ? json : throw _malformed;

T _required<T>(_Json data, String key) {
  final value = data[key];
  return value is T ? value : throw _malformed;
}

T? _optional<T>(_Json data, String key) {
  final value = data[key];
  return value == null || value is T ? value as T? : throw _malformed;
}

Iterable<T> _list<T>(_Json data, String key, T Function(Object?) parse) =>
    _required<List<dynamic>>(data, key).map(parse);
