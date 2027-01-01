/// Sala de espera e convites (`03` §3.11), só como o servidor manda. Prazos em epoch ms UTC.
library;

import 'social_invites.dart';

typedef _Json = Map<String, dynamic>;

class WaitingRoom {
  WaitingRoom({
    required this.roomId,
    required this.yourMemberId,
    required this.version,
    required this.refreshAfterMs,
    required this.blockedPresent,
    required this.tier,
    required this.buyIn,
    required this.link,
    required this.youAreHost,
    required this.fillWithBots,
    required this.minHumans,
    required this.canStart,
    required this.startBlockedReason,
    required Iterable<RoomMember> members,
    required this.expiresAt,
  }) : members = List.unmodifiable(members);

  final String roomId;
  final String yourMemberId;
  final int version;
  final int refreshAfterMs;
  final int blockedPresent;
  final String tier;
  final int buyIn;
  final RoomLink? link;
  final bool youAreHost;
  final bool fillWithBots;
  final int minHumans;
  final bool canStart;
  final String? startBlockedReason;
  final List<RoomMember> members;
  final int expiresAt;

  factory WaitingRoom.fromJson(Object? json) {
    final data = _object(json);
    final host = _required<bool>(data, 'youAreHost');
    final delay = _required<int>(data, 'refreshAfterMs');
    final blocked = _required<int>(data, 'blockedPresent');
    if (blocked < 0) throw _malformed;
    return WaitingRoom(
      roomId: _required(data, 'roomId'),
      youAreHost: host,
      yourMemberId: _required(data, 'yourMemberId'),
      version: _required(data, 'version'),
      refreshAfterMs: delay.clamp(2000, 60000),
      blockedPresent: blocked,
      tier: _required(data, 'tier'),
      buyIn: _required(data, 'buyIn'),
      link: host && data['link'] != null
          ? RoomLink.fromJson(data['link'])
          : null,
      fillWithBots: _required(data, 'fillWithBots'),
      minHumans: _required(data, 'minHumans'),
      canStart: _required(data, 'canStart'),
      startBlockedReason: _optional(data, 'startBlockedReason'),
      members: _required<List<dynamic>>(
        data,
        'members',
      ).map(RoomMember.fromJson),
      expiresAt: _required(data, 'expiresAt'),
    );
  }
}

class RoomMember {
  const RoomMember(
    this.memberId,
    this.nickname,
    this.avatarSku, {
    required this.isHost,
  });

  final String memberId;
  final String? nickname;
  final String? avatarSku;
  final bool isHost;

  factory RoomMember.fromJson(Object? json) {
    final data = _object(json);
    return RoomMember(
      _required(data, 'memberId'),
      _optional(data, 'nickname'),
      _optional(data, 'avatarSku'),
      isHost: _required(data, 'isHost'),
    );
  }
}

class RoomLink {
  const RoomLink(this.code, this.expiresAt);

  final String code;
  final int expiresAt;

  factory RoomLink.fromJson(Object? json) {
    final data = _object(json);
    final code = _required<String>(data, 'code');
    if (!isCanonicalFriendCode(code)) throw _malformed;
    return RoomLink(code, _required(data, 'expiresAt'));
  }
}

class RoomPreview {
  const RoomPreview({
    required this.fillWithBots,
    required this.members,
    required this.expiresAt,
  });

  final bool fillWithBots;

  /// Quantas pessoas estão na sala. O contrato não diz quem.
  final int members;
  final int expiresAt;

  factory RoomPreview.fromJson(Object? json) {
    final data = _object(json);
    return RoomPreview(
      fillWithBots: _required(data, 'fillWithBots'),
      members: _required(data, 'members'),
      expiresAt: _required(data, 'expiresAt'),
    );
  }
}

class RoomInvite {
  const RoomInvite({
    required this.inviteId,
    required this.hostNickname,
    required this.avatarSku,
    required this.fillWithBots,
    required this.expiresAt,
  });

  final String inviteId;
  final String? hostNickname;
  final String? avatarSku;
  final bool fillWithBots;
  final int expiresAt;

  factory RoomInvite.fromJson(Object? json) {
    final data = _object(json);
    return RoomInvite(
      inviteId: _required(data, 'inviteId'),
      hostNickname: _optional(data, 'hostNickname'),
      avatarSku: _optional(data, 'avatarSku'),
      fillWithBots: _required(data, 'fillWithBots'),
      expiresAt: _required(data, 'expiresAt'),
    );
  }

  static List<RoomInvite> listFromJson(Object? json) => json is List<dynamic>
      ? List.unmodifiable(json.map(RoomInvite.fromJson))
      : throw _malformed;
}

const _malformed = FormatException('Resposta da sala fora do contrato');

_Json _object(Object? json) => json is _Json ? json : throw _malformed;

T _required<T>(_Json data, String key) {
  final value = data[key];
  return value is T ? value : throw _malformed;
}

T? _optional<T>(_Json data, String key) {
  final value = data[key];
  return value == null || value is T ? value as T? : throw _malformed;
}
