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
  const Friend(
    this.friendId,
    this.nickname,
    this.avatarSku,
    this.since, {
    this.previousNickname,
    this.online,
    this.muted,
  });

  final String friendId;
  final String? nickname;
  final String? avatarSku;
  final int since;
  final String? previousNickname;

  /// Presença, só entre amigos. Null: o servidor não informou.
  final bool? online;

  /// Convites deste amigo silenciados por mim. Null: o servidor não informou.
  final bool? muted;

  factory Friend.fromJson(Object? json) {
    final data = _object(json);
    return Friend(
      _required<String>(data, 'friendId'),
      _optional<String>(data, 'nickname'),
      _optional<String>(data, 'avatarSku'),
      _required<int>(data, 'since'),
      previousNickname: _optional<String>(data, 'previousNickname'),
      online: _optional<bool>(data, 'online'),
      muted: _optional<bool>(data, 'muted'),
    );
  }
}

class IncomingFriendRequest {
  const IncomingFriendRequest(
    this.requestId,
    this.nickname,
    this.avatarSku,
    this.createdAt, {
    required this.similarToFriend,
  });

  final String requestId;
  final String? nickname;
  final String? avatarSku;
  final int createdAt;
  final bool similarToFriend;

  factory IncomingFriendRequest.fromJson(Object? json) {
    final data = _object(json);
    return IncomingFriendRequest(
      _required<String>(data, 'requestId'),
      _optional<String>(data, 'nickname'),
      _optional<String>(data, 'avatarSku'),
      _required<int>(data, 'createdAt'),
      similarToFriend: _required<bool>(data, 'similarToFriend'),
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
  final String? nickname;
  final int since;

  factory BlockedFriend.fromJson(Object? json) {
    final data = _object(json);
    return BlockedFriend(
      _required<String>(data, 'blockId'),
      _optional<String>(data, 'nickname'),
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

/// Alvo de denúncia com um id de relação recebido do servidor.
sealed class SocialTarget {
  const SocialTarget._(this._key, this._id);
  const factory SocialTarget.block(String blockId) = _BlockedSocialTarget;

  final String _key;
  final String _id;

  Map<String, String> toJson() => {_key: _id};
}

final class _BlockedSocialTarget extends SocialTarget {
  const _BlockedSocialTarget(String blockId) : super._('blockId', blockId);
}

/// Alvo que também pode ser bloqueado. Para pedidos, a origem é a lista recebida.
final class SocialBlockTarget extends SocialTarget {
  const SocialBlockTarget.friend(String friendId)
    : super._('friendId', friendId);

  SocialBlockTarget.incoming(IncomingFriendRequest request)
    : super._('requestId', request.requestId);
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
