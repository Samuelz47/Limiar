import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'account_scope.dart';
import 'room_api.dart';
import 'room_links.dart';
import 'room_models.dart';
import 'social_invites.dart';
import 'social_store.dart';
import 'social_models.dart' show SocialReportReason;

/// Compartilha a sessão de Amigos. A tela só consulta convites depois de abrir
/// Amigos com o social disponível e só exibe a sala se a rota estiver ligada.
final roomServicesProvider = Provider<RoomServices?>((ref) {
  final social = ref.watch(socialServicesProvider);
  if (social == null) return null;
  return RoomServices(
    account: AccountScope(
      session: social.session,
      age: social.age,
      rest: social.rest,
    ),
    links: RoomInviteLinks(social.links.siteHost),
  );
});

final roomStoreProvider = NotifierProvider<RoomStore, RoomState>(RoomStore.new);

class RoomServices {
  const RoomServices({required this.account, required this.links});

  final AccountScope account;
  final RoomInviteLinks links;
}

/// Entrada à espera da confirmação do jogador: por link (ou código digitado) ou por convite.
sealed class RoomEntry {
  const RoomEntry._();
}

final class RoomLinkEntry extends RoomEntry {
  const RoomLinkEntry._(this.code, {this.fromSystemLink = false}) : super._();

  final String code;

  /// `true` quando veio de App Link / Universal Link (sem toque dentro do app):
  /// só consulta `/preview` depois que o jogador tocar em "Ver sala" (SEC-S1-134).
  final bool fromSystemLink;
}

final class RoomInviteEntry extends RoomEntry {
  const RoomInviteEntry._(this.invite) : super._();

  final RoomInvite invite;
}

class RoomState {
  const RoomState({
    this.ready = false,
    this.busy = false,
    this.reading = false,
    this.room,
    this.goneReason,
    this.readError,
    this.retryPending = false,
    this.link,
    this.invites,
    this.pendingEntry,
    this.preview,
    this.needsBlockedConfirmation = false,
    this.seenMembers = const {},
    this.actionError,
  });

  /// Idade liberada e sessão autenticada.
  final bool ready;

  /// Uma ação de sala por vez. A leitura dos convites corre à parte.
  final bool busy;

  /// Uma leitura de current pode ser substituída por uma ação do jogador.
  final bool reading;
  bool get idle => !busy && !reading;

  /// Null antes de consultar. AsyncData(null): não estou em sala.
  final AsyncValue<WaitingRoom?>? room;

  /// Por que o servidor me tirou da sala, na leitura que disse que não estou em nenhuma.
  final String? goneReason;
  final RoomException? readError;
  final bool retryPending;

  bool get autoRefreshPaused =>
      retryPending || readError?.failure == RoomFailure.sessionUnavailable;

  bool get confirmedOutside =>
      room is AsyncData<WaitingRoom?> &&
      room?.value == null &&
      readError == null;

  bool get deferSystemLink =>
      pendingEntry is RoomLinkEntry &&
      (pendingEntry! as RoomLinkEntry).fromSystemLink &&
      !confirmedOutside;

  /// Último link informado ao anfitrião pelo servidor.
  final RoomLink? link;

  /// Null antes de consultar. AsyncData(null): recurso desligado no servidor.
  final AsyncValue<List<RoomInvite>?>? invites;

  final RoomEntry? pendingEntry;
  final RoomPreview? preview;

  /// O servidor respondeu `BLOCKED_PRESENT` para [pendingEntry].
  final bool needsBlockedConfirmation;

  /// Quem passou pelas minhas salas nesta execução, por `memberId`, para bloquear ou denunciar
  /// também depois que a pessoa sai. Não inclui meu próprio assento.
  final Map<String, RoomMember> seenMembers;

  final RoomException? actionError;

  bool get canConfirmEntry => ready && !busy && pendingEntry != null;

  RoomState copyWith({
    bool? ready,
    bool? busy,
    bool? reading,
    AsyncValue<WaitingRoom?>? room,
    String? Function()? goneReason,
    RoomException? Function()? readError,
    bool? retryPending,
    RoomLink? Function()? link,
    AsyncValue<List<RoomInvite>?>? invites,
    RoomEntry? Function()? pendingEntry,
    RoomPreview? preview,
    bool? needsBlockedConfirmation,
    Map<String, RoomMember>? seenMembers,
    RoomException? Function()? actionError,
  }) => RoomState(
    ready: ready ?? this.ready,
    busy: busy ?? this.busy,
    reading: reading ?? this.reading,
    room: room ?? this.room,
    goneReason: goneReason == null ? this.goneReason : goneReason(),
    retryPending: retryPending ?? this.retryPending,
    readError: readError == null ? this.readError : readError(),
    link: link == null ? this.link : link(),
    invites: invites ?? this.invites,
    pendingEntry: pendingEntry == null ? this.pendingEntry : pendingEntry(),
    // a prévia e o aviso de bloqueio são da entrada: trocar a entrada os descarta
    preview: pendingEntry == null ? (preview ?? this.preview) : null,
    needsBlockedConfirmation:
        needsBlockedConfirmation ??
        (pendingEntry == null && this.needsBlockedConfirmation),
    seenMembers: seenMembers ?? this.seenMembers,
    actionError: actionError == null ? this.actionError : actionError(),
  );
}

class RoomStore extends Notifier<RoomState> {
  RoomServices? _services;
  AccountOwner? _owner;
  Object? _operation;
  Timer? _retry;
  int? _retryMs;

  void _resetRetry() {
    _retry?.cancel();
    _retryMs = null;
  }

  // O prazo sobrevive à troca de tela. Só a tela visível inicia a leitura.
  bool _backOff(RoomFailure failure) {
    _retry?.cancel();
    final room = state.room?.value;
    final int delay;
    if (failure == RoomFailure.rateLimited) {
      delay = 60000;
    } else if (room == null ||
        failure == RoomFailure.sessionUnavailable ||
        failure == RoomFailure.disabled) {
      return false;
    } else {
      delay = (2 * (_retryMs ?? room.refreshAfterMs)).clamp(2000, 60000);
    }
    _retryMs = delay;
    _retry = Timer(Duration(milliseconds: delay), () {
      state = state.copyWith(retryPending: false);
    });
    return true;
  }

  Future<void>? _invitesRead;
  bool _invitesAgain = false;

  /// Muda com a conta: descarta a leitura de convites em andamento.
  Object _epoch = Object();

  @override
  RoomState build() {
    _resetRetry();
    final services = _services = ref.watch(roomServicesProvider);
    _operation = null;
    _invitesRead = null;
    _shownNotice = ('', 0);
    _epoch = Object();
    _owner = services?.account.owner;
    if (services == null) return const RoomState();
    services.account.addListener(_syncAccess);
    ref.onDispose(() {
      _resetRetry();
      _operation = null;
      _epoch = Object();
      services.account.removeListener(_syncAccess);
    });
    return RoomState(ready: services.account.ready);
  }

  void _syncAccess() {
    final account = _services!.account;
    final owner = account.owner;
    final changed = _owner != null && _owner != owner;
    _owner = owner;
    if (changed || account.blocked) {
      _resetRetry();
      _operation = null;
      _invitesRead = null;
      _shownNotice = ('', 0);
      _epoch = Object();
      state = RoomState(ready: account.ready);
    } else if (state.ready != account.ready) {
      state = state.copyWith(ready: account.ready);
    }
  }

  // --- entrada: preparar nunca fala com o servidor ---

  /// Link recebido. Só prepara a confirmação, inclusive na abertura do app.
  bool receiveLink(String text, {bool fromSystemLink = false}) =>
      _prepareCode(_services?.links.read(text), fromSystemLink: fromSystemLink);

  /// Código digitado ou colado.
  bool receiveCode(String input) => _prepareCode(normalizeFriendCode(input));

  bool _prepareCode(String? code, {bool fromSystemLink = false}) =>
      code != null &&
      _prepare(RoomLinkEntry._(code, fromSystemLink: fromSystemLink));

  bool prepareInvite(RoomInvite invite) => _prepare(RoomInviteEntry._(invite));

  bool _prepare(RoomEntry entry) {
    final services = _services;
    if (services == null || services.account.blocked) return false;
    state = state.copyWith(pendingEntry: () => entry, actionError: () => null);
    return true;
  }

  void dismissEntry(RoomEntry entry) {
    if (identical(state.pendingEntry, entry)) {
      state = state.copyWith(pendingEntry: () => null);
    }
  }

  /// Consulta a sala do link, sem entrar.
  Future<RoomPreview?> loadPreview(RoomLinkEntry entry) =>
      _run((api, isCurrent) async {
        final preview = await api.preview(entry.code);
        if (isCurrent() && identical(state.pendingEntry, entry)) {
          state = state.copyWith(preview: preview);
        }
        return preview;
      });

  /// Entra na sala de espera. [confirmBlocked] só passa depois de o servidor ter avisado, nesta mesma
  /// entrada, que há alguém bloqueado.
  Future<bool> confirmEntry(
    RoomEntry entry, {
    bool confirmBlocked = false,
  }) async {
    if (!state.canConfirmEntry ||
        !identical(state.pendingEntry, entry) ||
        (confirmBlocked && !state.needsBlockedConfirmation)) {
      return false;
    }
    final entered = await _run((api, isCurrent) async {
      try {
        final room = await switch (entry) {
          RoomLinkEntry(:final code) => api.join(
            code,
            confirmBlocked: confirmBlocked,
          ),
          RoomInviteEntry(:final invite) => api.acceptInvite(
            invite.inviteId,
            confirmBlocked: confirmBlocked,
          ),
        };
        if (isCurrent()) {
          _publish(room);
          if (identical(state.pendingEntry, entry)) {
            state = state.copyWith(pendingEntry: () => null);
          }
        }
        return true;
      } on RoomException catch (error) {
        if (isCurrent() && identical(state.pendingEntry, entry)) {
          state = state.copyWith(
            needsBlockedConfirmation:
                error.failure == RoomFailure.blockedPresent,
          );
        }
        rethrow;
      }
    });
    if (entry is RoomInviteEntry) await refreshInvites();
    return entered ?? false;
  }

  // --- sala ---

  Future<bool> create({bool fillWithBots = false}) =>
      _roomAction((api) => api.create(fillWithBots: fillWithBots));

  Future<bool> setFillWithBots(bool fillWithBots) =>
      _roomAction((api) => api.options(fillWithBots: fillWithBots));

  /// Na abertura a frio, confere a sala atual antes de navegar por um link externo.
  /// Nunca consulta o código do link nessa leitura.
  bool waitForCurrentRoom({bool retryOnError = false}) {
    if (!state.deferSystemLink) return false;
    if ((state.room == null || retryOnError && state.room is AsyncError) &&
        state.idle &&
        state.ready &&
        !state.autoRefreshPaused) {
      unawaited(refresh());
    }
    return true;
  }

  // --- partida (`03` §3.12) ---

  /// Começa a rodada com a sala na [version] que o anfitrião viu.
  Future<bool> startMatch(int version) =>
      _roomAction((api) => api.start(version));

  Future<bool> confirmStart(String startId) =>
      _roomAction((api) => api.confirmStart(startId));

  Future<bool> cancelStart(String startId) => _done((api, isCurrent) async {
    await api.cancelStart(startId);
    await _readRoom(api, isCurrent);
  });

  /// O aviso do servidor ainda não mostrado. Cada `version` de uma sala sai daqui uma vez.
  RoomNotice? takeNotice() {
    final room = state.room?.value;
    final notice = room?.notice;
    if (room == null || notice == null) return null;
    final (shownRoom, shownVersion) = _shownNotice;
    if (shownRoom == room.roomId && notice.version <= shownVersion) return null;
    _shownNotice = (room.roomId, notice.version);
    return notice;
  }

  (String, int) _shownNotice = ('', 0);

  /// Sentei na mesa da sala: o que estava na tela e a resposta ainda no caminho envelheceram. A volta
  /// lê de novo.
  void forgetRoom() {
    _operation = null;
    state = RoomState(
      ready: state.ready,
      invites: state.invites,
      pendingEntry: state.pendingEntry,
      retryPending: state.retryPending,
      seenMembers: state.seenMembers,
    );
  }

  Future<void> refresh() async => _run(_readRoom, reading: true);

  Future<bool> leave() => _done((api, isCurrent) async {
    await api.leave();
    if (isCurrent()) _publish(null);
  });

  Future<RoomLink?> createLink() => _run((api, isCurrent) async {
    final link = await api.createLink();
    if (isCurrent()) state = state.copyWith(link: () => link);
    return link;
  });

  Future<bool> cancelLink() => _done((api, isCurrent) async {
    await api.cancelLink();
    if (isCurrent()) state = state.copyWith(link: () => null);
  });

  Future<bool> kick(String memberId) => _done((api, isCurrent) async {
    await api.kick(memberId);
    await _readRoom(api, isCurrent);
  });

  /// `true` diz só que o pedido foi aceito: o servidor não conta se chegou nem se foi recusado.
  Future<bool> inviteFriend(String friendId) =>
      _done((api, _) => api.invite(friendId));

  // --- pessoas ---

  /// O silêncio aparece em `muted` da lista de amigos, na próxima leitura dela.
  Future<bool> setMuted(String friendId, {required bool muted}) =>
      _done((api, _) => api.mute(friendId, muted: muted));

  Future<bool> blockMember(String memberId, {SocialReportReason? report}) =>
      _done((api, _) => api.block(memberId, report: report));

  Future<bool> reportMember(String memberId, SocialReportReason reason) =>
      _done((api, _) => api.report(memberId, reason));

  // --- convites ---

  Future<bool> declineInvite(String inviteId) async {
    final declined = await _done((api, _) => api.declineInvite(inviteId));
    await refreshInvites();
    return declined;
  }

  /// Lê os convites. Não espera a ação da sala; um pedido durante a leitura rende mais uma.
  Future<void> refreshInvites() {
    if (_services?.account.ready != true) return Future<void>.value();
    final running = _invitesRead;
    if (running != null) {
      _invitesAgain = true;
      return running;
    }
    final epoch = _epoch;
    late final Future<void> read;
    read = _readInvites(epoch).whenComplete(() {
      if (identical(_invitesRead, read)) _invitesRead = null;
    });
    return _invitesRead = read;
  }

  Future<void> _readInvites(Object epoch) async {
    final account = _services!.account;
    final owner = account.owner;
    bool isCurrent() =>
        identical(_epoch, epoch) && account.ready && account.owner == owner;
    final api = RoomApi(account.caller(isCurrent));
    do {
      _invitesAgain = false;
      try {
        final invites = await api.invites();
        if (isCurrent()) state = state.copyWith(invites: AsyncData(invites));
      } on RoomException catch (error, stack) {
        if (isCurrent()) {
          state = state.copyWith(invites: AsyncError(error, stack));
        }
      }
    } while (isCurrent() && _invitesAgain);
  }

  // --- apoio ---

  void _publish(WaitingRoom? room, {String? goneReason}) {
    final before = state.room?.value;
    if (room != null &&
        before != null &&
        room.roomId == before.roomId &&
        room.version < before.version) {
      return;
    }
    _resetRetry();
    state = state.copyWith(
      retryPending: false,
      room: AsyncData(room),
      goneReason: () => goneReason,
      readError: () => null,
      link: () => room?.link,
      seenMembers: room == null
          ? null
          : Map.unmodifiable({
              ...state.seenMembers,
              for (final member in room.members)
                if (member.memberId != room.yourMemberId)
                  member.memberId: member,
            }),
    );
  }

  Future<void> _readRoom(RoomApi api, bool Function() isCurrent) async {
    try {
      final read = await api.current();
      if (isCurrent()) _publish(read.room, goneReason: read.goneReason);
    } on RoomException catch (error, stack) {
      if (isCurrent()) {
        state = state.copyWith(
          room: state.room?.value == null ? AsyncError(error, stack) : null,
          readError: () => error,
          retryPending: _backOff(error.failure),
          invites: error.failure == RoomFailure.disabled
              ? const AsyncData(null)
              : null,
        );
      }
    }
  }

  Future<bool> _roomAction(Future<WaitingRoom> Function(RoomApi) action) =>
      _done((api, isCurrent) async {
        final room = await action(api);
        if (isCurrent()) _publish(room);
      });

  Future<bool> _done(
    Future<void> Function(RoomApi, bool Function()) action,
  ) async =>
      await _run((api, isCurrent) async {
        await action(api, isCurrent);
        return true;
      }) ??
      false;

  Future<T?> _run<T>(
    Future<T> Function(RoomApi, bool Function()) action, {
    bool reading = false,
  }) async {
    final account = _services?.account;
    if (account == null ||
        !account.ready ||
        state.busy ||
        (reading && state.reading)) {
      return null;
    }
    // Uma ação assume o lugar da leitura anterior. O token antigo invalida
    // tanto a resposta quanto o finally dela, mesmo com a mesma versão.
    final owner = account.owner;
    final operation = _operation = Object();
    bool isCurrent() =>
        identical(_operation, operation) &&
        account.ready &&
        account.owner == owner;
    final api = RoomApi(account.caller(isCurrent));
    state = state.copyWith(
      busy: !reading,
      reading: reading,
      actionError: () => null,
    );
    try {
      final result = await action(api, isCurrent);
      return isCurrent() ? result : null;
    } on RoomException catch (error) {
      if (isCurrent()) {
        state = state.copyWith(
          actionError: () => error,
          invites: error.failure == RoomFailure.disabled
              ? const AsyncData(null)
              : null,
        );
        // a sala mudou por baixo: outro anfitrião, tirado dela ou encerrada
        if (error.failure == RoomFailure.notHost ||
            error.failure == RoomFailure.roomChanged ||
            error.failure == RoomFailure.alreadyInRoom ||
            (error.failure == RoomFailure.seated &&
                state.room?.value != null)) {
          await _readRoom(api, isCurrent);
        }
      }
      return null;
    } finally {
      if (identical(_operation, operation)) {
        _operation = null;
        state = state.copyWith(busy: false, reading: false);
      }
    }
  }
}
