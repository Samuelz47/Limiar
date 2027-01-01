import '../auth/rest_client.dart';
import 'account_scope.dart';
import 'room_models.dart';
import 'social_models.dart' show SocialReportReason;

enum RoomFailure {
  alreadyInRoom,
  seated,
  notHost,
  roomFull,
  disabled,
  roomBusy,
  roomsFull,
  nicknameRequired,
  rulesRequired,
  sameDevice,

  /// Há na sala alguém que eu bloqueei: entrar pede confirmação.
  blockedPresent,

  /// A sala não é mais a que eu vi: outra versão, outra rodada ou partida em andamento.
  roomChanged,

  /// O começo ou a minha entrada foi recusada; o motivo está em [RoomException.refusal].
  entryRefused,

  /// Também é a resposta de link ou convite que acabou.
  notFound,
  suspended,
  rateLimited,
  invalidRequest,
  sessionUnavailable,
  network,
  server,
}

class RoomException implements Exception {
  const RoomException(this.failure, {this.status, this.refusal});

  final RoomFailure failure;
  final int? status;

  /// `error.code` do servidor, com os dados que vieram junto.
  final RoomRefusal? refusal;

  @override
  String toString() => 'RoomException($failure, status: $status)';
}

/// Rotas de `03` §3.11.2.
class RoomApi {
  RoomApi(this._caller);

  final ScopedCaller _caller;
  static const _room = '/api/rooms/private';
  static const _invites = '/api/invites';
  static const _friends = '/api/friends';

  Future<WaitingRoom> create({required bool fillWithBots}) =>
      _roomFrom('POST', _room, {'fillWithBots': fillWithBots}, status: 201);

  /// Null: não estou em sala nenhuma.
  /// `goneReason` diz por que saí, uma vez só (`LEFT_FOR_TABLE`).
  Future<({WaitingRoom? room, String? goneReason})> current() async {
    final res = await _send('GET', '$_room/current', allowNotFound: true);
    if (res.status == 404 && res.errorCode == 'NOT_FOUND') {
      return (room: null, goneReason: _reason(res.json));
    }
    return (room: _decode(res, 200, WaitingRoom.fromJson), goneReason: null);
  }

  static String? _reason(Object? json) => switch (json) {
    {'error': {'reason': final String reason}} => reason,
    _ => null,
  };

  /// Abre a rodada e já vale como a minha confirmação (`03` §3.12.2). [version] é a da sala que eu vi.
  Future<WaitingRoom> start(int version) =>
      _roomFrom('POST', '$_room/start', {'version': version});

  Future<WaitingRoom> confirmStart(String startId) =>
      _roomFrom('POST', '$_room/start/confirm', {'startId': startId});

  /// Encerra a rodada para todos.
  Future<void> cancelStart(String startId) =>
      _noContent('$_room/start/cancel', {'startId': startId});

  Future<WaitingRoom> options({required bool fillWithBots}) =>
      _roomFrom('POST', '$_room/options', {'fillWithBots': fillWithBots});

  Future<void> leave() => _noContent('$_room/leave');

  /// Cria ou troca: o código anterior deixa de valer.
  Future<RoomLink> createLink() async =>
      _decode(await _send('POST', '$_room/link'), 200, RoomLink.fromJson);

  Future<void> cancelLink() => _noContent('$_room/link/cancel');

  Future<RoomPreview> preview(String code) async => _decode(
    await _send('POST', '$_room/preview', body: {'code': code}),
    200,
    RoomPreview.fromJson,
  );

  Future<WaitingRoom> join(String code, {required bool confirmBlocked}) =>
      _roomFrom('POST', '$_room/join', {
        'code': code,
        'confirmBlocked': confirmBlocked,
      });

  Future<void> kick(String memberId) =>
      _noContent('$_room/kick', {'memberId': memberId});

  Future<void> invite(String friendId) async {
    final res = await _send(
      'POST',
      '$_room/invites',
      body: {'friendId': friendId},
    );
    final json = res.json;
    if (res.status != 202 ||
        json is! Map<String, dynamic> ||
        json['status'] != 'sent') {
      throw RoomException(RoomFailure.server, status: res.status);
    }
  }

  /// Null: o recurso está desligado no servidor.
  Future<List<RoomInvite>?> invites() async {
    final res = await _send('GET', _invites, allowNotFound: true);
    if (res.status == 404 && res.json == null) return null;
    return _decode(res, 200, RoomInvite.listFromJson);
  }

  Future<WaitingRoom> acceptInvite(
    String inviteId, {
    required bool confirmBlocked,
  }) => _roomFrom('POST', '$_invites/accept', {
    'inviteId': inviteId,
    'confirmBlocked': confirmBlocked,
  });

  Future<void> declineInvite(String inviteId) =>
      _noContent('$_invites/decline', {'inviteId': inviteId});

  Future<void> mute(String friendId, {required bool muted}) =>
      _noContent('$_friends/mute', {'friendId': friendId, 'muted': muted});

  Future<void> block(String memberId, {SocialReportReason? report}) =>
      _noContent('$_friends/blocks', {
        'memberId': memberId,
        if (report != null) 'report': report.wireName,
      });

  Future<void> report(String memberId, SocialReportReason reason) => _noContent(
    '$_friends/reports',
    {'memberId': memberId, 'reason': reason.wireName},
  );

  Future<WaitingRoom> _roomFrom(
    String method,
    String path,
    Object body, {
    int status = 200,
  }) async => _decode(
    await _send(method, path, body: body),
    status,
    WaitingRoom.fromJson,
  );

  Future<void> _noContent(String path, [Object? body]) async {
    final res = await _send('POST', path, body: body);
    if (res.status != 204) {
      throw RoomException(RoomFailure.server, status: res.status);
    }
  }

  Future<RestResponse> _send(
    String method,
    String path, {
    Object? body,
    bool allowNotFound = false,
  }) async {
    final RestResponse res;
    try {
      res = await _caller.send(method, path, body: body);
    } on CallException catch (error) {
      throw RoomException(switch (error.failure) {
        CallFailure.network => RoomFailure.network,
        CallFailure.sessionUnavailable => RoomFailure.sessionUnavailable,
        CallFailure.rateLimited => RoomFailure.rateLimited,
        CallFailure.server => RoomFailure.server,
      });
    }
    if (res.status == 404 && res.json == null && path != _invites) {
      throw const RoomException(RoomFailure.disabled, status: 404);
    }
    if (res.ok || (allowNotFound && res.status == 404)) return res;
    throw RoomException(switch ((res.status, res.errorCode)) {
      (403, 'SOCIAL_SUSPENDED') => RoomFailure.suspended,
      (409, 'ALREADY_IN_ROOM') => RoomFailure.alreadyInRoom,
      (409, 'SEATED') => RoomFailure.seated,
      (409, 'NOT_HOST') => RoomFailure.notHost,
      (409, 'ROOM_FULL') => RoomFailure.roomFull,
      (409, 'NICKNAME_REQUIRED') => RoomFailure.nicknameRequired,
      (409, 'RULES_REQUIRED') => RoomFailure.rulesRequired,
      (409, 'SAME_DEVICE') => RoomFailure.sameDevice,
      (409, 'BLOCKED_PRESENT') => RoomFailure.blockedPresent,
      (
        409,
        'ROOM_CHANGED' ||
            'START_OVER' ||
            'NOT_ENOUGH_PEOPLE' ||
            'MATCH_IN_PROGRESS',
      ) =>
        RoomFailure.roomChanged,
      (402, 'INSUFFICIENT_BALANCE') ||
      (403, 'ENTRY_NOT_ALLOWED' || 'STORE_ACCOUNT_REQUIRED') ||
      (409, 'START_FAILED' || 'CHIP_DEBT' || 'PRIVATE_LOSS_LIMIT') ||
      (503, 'NOT_AVAILABLE') => RoomFailure.entryRefused,
      (404, 'NOT_FOUND') => RoomFailure.notFound,
      (503, 'ROOM_BUSY') => RoomFailure.roomBusy,
      (503, 'ROOMS_FULL') => RoomFailure.roomsFull,
      (400, _) => RoomFailure.invalidRequest,
      (429, _) => RoomFailure.rateLimited,
      (401, _) => RoomFailure.sessionUnavailable,
      _ => RoomFailure.server,
    }, status: res.status, refusal: _refusal(res));
  }

  static RoomRefusal? _refusal(RestResponse res) {
    final code = res.errorCode;
    if (code == null) return null;
    final body = res.json! as Map<String, dynamic>;
    return RoomRefusal(
      code,
      limit: body['limit'] is int ? body['limit'] as int : null,
      retryAt: body['retryAt'] is int ? body['retryAt'] as int : null,
    );
  }

  static T _decode<T>(RestResponse res, int status, T Function(Object?) parse) {
    try {
      if (res.status == status) return parse(res.json);
    } on FormatException {
      // cai na mesma recusa
    }
    throw RoomException(RoomFailure.server, status: res.status);
  }
}
