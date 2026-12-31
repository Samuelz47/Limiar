import '../../features/profile/profile_api.dart';
import '../auth/auth_api.dart';
import '../auth/authed_rest_client.dart';
import '../auth/rest_client.dart';
import 'social_invites.dart';
import 'social_models.dart';

enum SocialFailure {
  nicknameInvalid,
  nicknameNotAllowed,
  nicknameCooldown,
  nicknameRequired,
  rulesRequired,
  friendCodeInvalid,
  self,
  alreadyFriends,
  blockedByYou,
  friendsFull,
  notFound,
  suspended,
  rateLimited,
  invalidRequest,
  sessionUnavailable,
  network,
  server,
}

class SocialException implements Exception {
  const SocialException(this.failure, {this.status, this.nextChangeAt});

  final SocialFailure failure;
  final int? status;

  /// Epoch ms UTC, quando a recusa é NICKNAME_COOLDOWN.
  final int? nextChangeAt;

  @override
  String toString() => 'SocialException($failure, status: $status)';
}

class SocialApi {
  SocialApi(this._client);

  final AuthedRestClient _client;
  static const _friends = '/api/friends';
  static const _requests = '$_friends/requests';
  static const _blocks = '$_friends/blocks';

  Future<SocialNickname> nickname() async {
    final res = await _send('GET', '/api/me');
    return _decode(res, () {
      final me = ProfileApi.parseMe(res.json);
      return SocialNickname(me.nickname, me.nicknameNextChangeAt);
    });
  }

  Future<SocialNickname> setNickname(
    String? nickname, {
    bool? rulesAccepted,
  }) async {
    final res = await _send(
      'PUT',
      '/api/me/nickname',
      body: {
        'nickname': nickname,
        if (rulesAccepted != null) 'rulesAccepted': rulesAccepted,
      },
    );
    return _decode(res, () => SocialNickname.fromJson(res.json));
  }

  /// Null indica o recurso social desligado.
  Future<FriendsSnapshot?> friends() async {
    final res = await _send('GET', _friends, allowNotFound: true);
    if (res.status == 404) return null;
    return _decode(res, () => FriendsSnapshot.fromJson(res.json));
  }

  Future<String> rotateCode() async {
    final res = await _send('POST', '$_friends/code/rotate');
    return _decode(res, () => parseFriendCode(res.json));
  }

  Future<FriendRequestStatus> request(String input) async {
    final code = normalizeFriendCode(input);
    if (code == null) {
      throw const SocialException(SocialFailure.friendCodeInvalid);
    }
    final res = await _send('POST', _requests, body: {'code': code});
    final json = res.json;
    final status = json is Map<String, dynamic> ? json['status'] : null;
    return switch ((res.status, status)) {
      (202, 'pending') => FriendRequestStatus.pending,
      (200, 'friends') => FriendRequestStatus.friends,
      _ => throw SocialException(SocialFailure.server, status: res.status),
    };
  }

  Future<void> accept(String requestId) async {
    final res = await _send(
      'POST',
      '$_requests/accept',
      body: {'requestId': requestId},
    );
    final json = res.json;
    if (res.status != 200 ||
        json is! Map<String, dynamic> ||
        json['status'] != 'friends') {
      throw SocialException(SocialFailure.server, status: res.status);
    }
  }

  Future<void> decline(String requestId) =>
      _noContent('$_requests/decline', {'requestId': requestId});

  Future<void> cancel(String requestId) =>
      _noContent('$_requests/cancel', {'requestId': requestId});

  Future<void> remove(String friendId) =>
      _noContent('$_friends/remove', {'friendId': friendId});

  Future<void> block(SocialBlockTarget target, {SocialReportReason? report}) =>
      _noContent(_blocks, {
        ...target.toJson(),
        if (report != null) 'report': report.wireName,
      });

  Future<void> unblock(String blockId) =>
      _noContent('$_blocks/remove', {'blockId': blockId});

  Future<void> report(SocialTarget target, SocialReportReason reason) =>
      _noContent('$_friends/reports', {
        ...target.toJson(),
        'reason': reason.wireName,
      });

  Future<void> _noContent(String path, Map<String, String> body) async {
    final res = await _send('POST', path, body: body);
    if (res.status != 204) {
      throw SocialException(SocialFailure.server, status: res.status);
    }
  }

  Future<RestResponse> _send(
    String method,
    String path, {
    Object? body,
    bool allowNotFound = false,
  }) async {
    try {
      final res = await _client.send(method, path, body: body);
      if (res.ok || (allowNotFound && res.status == 404)) return res;
      throw _failure(res);
    } on RestNetworkException {
      throw const SocialException(SocialFailure.network);
    } on SessionLockedException {
      throw const SocialException(SocialFailure.sessionUnavailable);
    } on AuthException catch (error) {
      throw SocialException(switch (error.failure) {
        AuthFailure.network => SocialFailure.network,
        AuthFailure.rateLimited => SocialFailure.rateLimited,
        AuthFailure.server => SocialFailure.server,
        _ => SocialFailure.sessionUnavailable,
      }, status: error.status);
    } on FormatException {
      throw const SocialException(SocialFailure.server);
    }
  }

  static T _decode<T>(RestResponse res, T Function() parse) {
    try {
      if (res.status != 200) {
        throw SocialException(SocialFailure.server, status: res.status);
      }
      return parse();
    } on FormatException {
      throw SocialException(SocialFailure.server, status: res.status);
    } on ProfileFormatException {
      throw SocialException(SocialFailure.server, status: res.status);
    }
  }

  static SocialException _failure(RestResponse res) {
    final failure = switch ((res.status, res.errorCode)) {
      (403, 'SOCIAL_SUSPENDED') => SocialFailure.suspended,
      (400, 'NICKNAME_INVALID') => SocialFailure.nicknameInvalid,
      (409, 'NICKNAME_NOT_ALLOWED') => SocialFailure.nicknameNotAllowed,
      (409, 'NICKNAME_REQUIRED') => SocialFailure.nicknameRequired,
      (409, 'RULES_REQUIRED') => SocialFailure.rulesRequired,
      (429, 'NICKNAME_COOLDOWN') => SocialFailure.nicknameCooldown,
      (404, 'FRIEND_CODE_INVALID') => SocialFailure.friendCodeInvalid,
      (409, 'SELF') => SocialFailure.self,
      (409, 'ALREADY_FRIENDS') => SocialFailure.alreadyFriends,
      (409, 'BLOCKED_BY_YOU') => SocialFailure.blockedByYou,
      (409, 'FRIENDS_FULL') => SocialFailure.friendsFull,
      (404, 'NOT_FOUND') => SocialFailure.notFound,
      (400, _) => SocialFailure.invalidRequest,
      (429, _) => SocialFailure.rateLimited,
      (401, _) => SocialFailure.sessionUnavailable,
      _ => SocialFailure.server,
    };
    int? nextChangeAt;
    final json = res.json;
    if (failure == SocialFailure.nicknameCooldown &&
        json is Map<String, dynamic>) {
      final error = json['error'];
      final nested = error is Map<String, dynamic>
          ? error['nextChangeAt']
          : null;
      final topLevel = json['nextChangeAt'];
      nextChangeAt = nested is int
          ? nested
          : (topLevel is int ? topLevel : null);
    }
    return SocialException(
      failure,
      status: res.status,
      nextChangeAt: nextChangeAt,
    );
  }
}
