import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../age/age_controller.dart';
import '../auth/authed_rest_client.dart';
import '../auth/auth_session.dart';
import '../auth/rest_client.dart';
import 'social_api.dart';
import 'social_invites.dart';
import 'social_models.dart';

/// A composição do app injeta os serviços quando ligar as telas sociais.
final socialServicesProvider = Provider<SocialServices?>((ref) => null);

final socialStoreProvider = NotifierProvider<SocialStore, SocialState>(
  SocialStore.new,
);

class SocialServices {
  const SocialServices({
    required this.session,
    required this.age,
    required this.rest,
    required this.links,
  });

  final AuthSession session;
  final AgeController age;
  final RestClient rest;
  final FriendInviteLinks links;
}

class PendingFriendInvite {
  PendingFriendInvite._(this.code);

  final String code;
}

class SocialState {
  const SocialState({
    this.ready = false,
    this.busy = false,
    this.friends,
    this.nickname,
    this.pendingInvite,
    this.actionError,
  });

  /// Idade liberada e sessão autenticada.
  final bool ready;

  /// Uma leitura ou ação por vez para não disputar o mesmo snapshot.
  final bool busy;

  /// Null antes de consultar. AsyncData(null) significa recurso indisponível.
  final AsyncValue<FriendsSnapshot?>? friends;
  final AsyncValue<SocialNickname>? nickname;
  final PendingFriendInvite? pendingInvite;

  /// Recusa da última ação. Uma falha ao reler a lista fica em [friends].
  final SocialException? actionError;

  bool get unavailable =>
      friends is AsyncData<FriendsSnapshot?> && friends!.requireValue == null;

  bool get canConfirmInvite =>
      ready && !busy && !unavailable && pendingInvite != null;

  SocialState copyWith({
    bool? ready,
    bool? busy,
    AsyncValue<FriendsSnapshot?>? friends,
    AsyncValue<SocialNickname>? nickname,
    PendingFriendInvite? pendingInvite,
    bool clearInvite = false,
    SocialException? actionError,
    bool clearError = false,
  }) => SocialState(
    ready: ready ?? this.ready,
    busy: busy ?? this.busy,
    friends: friends ?? this.friends,
    nickname: nickname ?? this.nickname,
    pendingInvite: clearInvite ? null : (pendingInvite ?? this.pendingInvite),
    actionError: clearError ? null : (actionError ?? this.actionError),
  );
}

class SocialStore extends Notifier<SocialState> {
  SocialServices? _services;
  ({int generation, String id})? _owner;
  Object? _operation;

  @override
  SocialState build() {
    final services = _services = ref.watch(socialServicesProvider);
    _owner = _currentOwner;
    if (services == null) return const SocialState();
    services.session.addListener(_syncAccess);
    services.age.addListener(_syncAccess);
    ref.onDispose(() {
      _operation = null;
      services.session.removeListener(_syncAccess);
      services.age.removeListener(_syncAccess);
    });
    return SocialState(ready: _ready);
  }

  ({int generation, String id})? get _currentOwner {
    final session = _services?.session;
    final id = session?.userId;
    if (session == null ||
        session.status != AuthStatus.signedIn ||
        id == null) {
      return null;
    }
    return (generation: session.accountGeneration, id: id);
  }

  bool get _ready => _services?.age.entered == true && _currentOwner != null;

  void _syncAccess() {
    final owner = _currentOwner;
    final changed = _owner != null && _owner != owner;
    _owner = owner;
    final ready = _ready;
    final blocked = _services?.age.stage == AgeStage.blocked;
    if (changed || blocked) {
      _operation = null;
      state = SocialState(ready: ready);
    } else if (state.ready != ready) {
      state = state.copyWith(ready: ready);
    }
  }

  /// Receber o texto só prepara uma confirmação, inclusive na abertura do app.
  bool receiveLink(String text) {
    final services = _services;
    if (services == null || services.age.stage == AgeStage.blocked) {
      return false;
    }
    final code = services.links.read(text);
    if (code == null) return false;
    state = state.copyWith(pendingInvite: PendingFriendInvite._(code));
    return true;
  }

  void dismissInvite(PendingFriendInvite invite) {
    if (identical(state.pendingInvite, invite)) {
      state = state.copyWith(clearInvite: true);
    }
  }

  Future<FriendRequestStatus?> confirmInvite(PendingFriendInvite invite) async {
    if (!state.canConfirmInvite || !identical(state.pendingInvite, invite)) {
      return null;
    }
    return _run((api, isCurrent) async {
      final result = await api.request(invite.code);
      if (isCurrent()) {
        state = state.copyWith(
          clearInvite: identical(state.pendingInvite, invite),
          friends: const AsyncLoading(),
        );
        if (isCurrent()) await _readFriends(api, isCurrent);
      }
      return result;
    }, mutation: true);
  }

  Future<void> load() async {
    await refresh();
  }

  Future<void> refresh() async {
    await _run(_readFriends);
  }

  Future<void> loadNickname() async {
    await _run((api, isCurrent) async {
      try {
        final nickname = await api.nickname();
        if (isCurrent()) state = state.copyWith(nickname: AsyncData(nickname));
      } on SocialException catch (error, stack) {
        if (isCurrent()) {
          state = state.copyWith(nickname: AsyncError(error, stack));
        }
      }
    });
  }

  Future<bool> setNickname(String? nickname, {bool? rulesAccepted}) async {
    final result = await _run((api, isCurrent) async {
      final confirmed = await api.setNickname(
        nickname,
        rulesAccepted: rulesAccepted,
      );
      if (isCurrent()) state = state.copyWith(nickname: AsyncData(confirmed));
      return confirmed;
    }, mutation: true);
    return result != null;
  }

  Future<FriendRequestStatus?> request(String code) =>
      _change((api) => api.request(code));

  Future<bool> accept(String requestId) =>
      _changeRelation((api) => api.accept(requestId));

  Future<bool> decline(String requestId) =>
      _changeRelation((api) => api.decline(requestId));

  Future<bool> cancel(String requestId) =>
      _changeRelation((api) => api.cancel(requestId));

  Future<bool> remove(String friendId) =>
      _changeRelation((api) => api.remove(friendId));

  Future<bool> block(SocialBlockTarget target, {SocialReportReason? report}) =>
      _changeRelation((api) => api.block(target, report: report));

  Future<bool> unblock(String blockId) =>
      _changeRelation((api) => api.unblock(blockId));

  Future<bool> report(SocialTarget target, SocialReportReason reason) async =>
      await _run((api, _) async {
        await api.report(target, reason);
        return true;
      }, mutation: true) ??
      false;

  Future<String?> rotateCode() => _change((api) => api.rotateCode());

  Future<bool> _changeRelation(Future<void> Function(SocialApi) change) async =>
      await _change((api) async {
        await change(api);
        return true;
      }) ??
      false;

  Future<T?> _change<T>(Future<T> Function(SocialApi) change) =>
      _run((api, isCurrent) async {
        final result = await change(api);
        if (isCurrent()) state = state.copyWith(friends: const AsyncLoading());
        if (isCurrent()) await _readFriends(api, isCurrent);
        return result;
      }, mutation: true);

  Future<void> _readFriends(SocialApi api, bool Function() isCurrent) async {
    try {
      final friends = await api.friends();
      if (isCurrent()) state = state.copyWith(friends: AsyncData(friends));
    } on SocialException catch (error, stack) {
      if (isCurrent()) {
        state = state.copyWith(friends: AsyncError(error, stack));
      }
    }
  }

  Future<T?> _run<T>(
    Future<T> Function(SocialApi, bool Function()) action, {
    bool mutation = false,
  }) async {
    final services = _services;
    final owner = _currentOwner;
    if (services == null ||
        owner == null ||
        !_ready ||
        _operation != null ||
        (mutation && state.unavailable)) {
      return null;
    }
    final operation = _operation = Object();
    bool isCurrent() =>
        identical(_operation, operation) && _ready && _currentOwner == owner;

    final api = SocialApi(
      AuthedRestClient(
        rest: _ScopedRestClient(services.rest, isCurrent),
        session: services.session,
      ),
    );
    state = state.copyWith(busy: true, clearError: true);
    try {
      if (!isCurrent()) return null;
      final result = await action(api, isCurrent);
      return isCurrent() ? result : null;
    } on SocialException catch (error) {
      if (isCurrent()) state = state.copyWith(actionError: error);
      return null;
    } finally {
      if (identical(_operation, operation)) {
        _operation = null;
        state = state.copyWith(busy: false);
      }
    }
  }
}

/// A sessão pode mudar enquanto o token é obtido ou enquanto o REST espera
/// resposta. Verifica a conta antes de enviar e antes de permitir um retry.
class _ScopedRestClient implements RestClient {
  _ScopedRestClient(this._rest, this._isCurrent);

  final RestClient _rest;
  final bool Function() _isCurrent;

  @override
  Future<RestResponse> send(RestRequest request) async {
    _ensureCurrent();
    final response = await _rest.send(request);
    _ensureCurrent();
    return response;
  }

  void _ensureCurrent() {
    if (!_isCurrent()) {
      throw const SocialException(SocialFailure.sessionUnavailable);
    }
  }
}
