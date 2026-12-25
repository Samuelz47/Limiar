/// O que o app mostra sobre a conta (M4-T34, `docs/05` §4.8): vínculo com a loja, conflito, exclusão
/// pelo app e a agendada pelo site. Só guarda o que o servidor devolveu e manda a intenção; não decide
/// saldo, bônus, dono do perfil nem prazo (regra de ouro 1).
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import 'account_api.dart';
import 'auth_api.dart';
import 'auth_session.dart';
import 'store_platform.dart';

/// Estado da loja **deste** aparelho no painel Conta (`docs/05` §4.8.2).
enum LinkState {
  linked,
  guest,

  /// A loja diz que o jogador não entrou.
  declined,

  /// O jogador escolheu continuar nesta conta num conflito.
  keptOther,

  /// O perfil da loja está ligado a uma conta suspensa.
  bannedProfile,

  /// Sem loja neste build, aparelho ou servidor.
  unavailable,
}

/// Recado curto depois de um toque em `SALVAR`.
enum LinkNotice { none, storeFailed, otherProfile }

/// Recado na tela de conflito.
enum ConflictNotice { none, seated, expired, network }

/// Tela de excluir a conta.
enum DeleteStage { closed, confirm, sending, failed }

/// Nota local: o jogador escolheu "continuar nesta" para esta conta.
String keptNoteKey(String userId) => 'kept.$userId';

class AccountController extends ChangeNotifier {
  AccountController({
    required AuthSession session,
    required AccountApi api,
    required StorePlatform store,
    this.onAccountChanged,
  })  : _session = session,
        _api = api,
        _store = store,
        _generation = session.accountGeneration {
    _session.addListener(_onSession);
  }

  final AuthSession _session;
  final AccountApi _api;
  final StorePlatform _store;

  /// A sessão passou para outra conta (troca): o app reconecta o hub.
  final VoidCallback? onAccountChanged;

  int _generation;
  bool _disposed = false;

  bool? _google;
  bool? _apple;
  LinkState? _state;
  LinkNotice _notice = LinkNotice.none;
  bool _busy = false;
  bool _autoTried = false;
  bool _atTable = false;

  LinkConflict? _conflict;
  ConflictNotice _conflictNotice = ConflictNotice.none;

  int? _scheduledFor;
  bool _cancelFailed = false;

  DeleteStage _delete = DeleteStage.closed;

  StoreProvider get provider => _store.provider;

  /// `null` enquanto o `/api/me` não respondeu.
  bool? get linkedGoogle => _google;
  bool? get linkedApple => _apple;
  bool? get _linkedHere =>
      provider == StoreProvider.google ? _google : _apple;

  LinkState get state => _linkedHere ?? false
      ? LinkState.linked
      : (_state ?? LinkState.guest);

  LinkNotice get notice => _notice;

  /// Um pedido de vínculo ou de troca está andando.
  bool get busy => _busy;

  String? get accountCode => _session.userId;

  /// Conflito a mostrar, fora da mesa.
  LinkConflict? get conflict => _atTable ? null : _conflict;
  ConflictNotice get conflictNotice => _conflictNotice;

  /// Exclusão pedida pelo site (epoch ms), fora da mesa.
  int? get scheduledDeletion => _atTable ? null : _scheduledFor;
  bool get cancelFailed => _cancelFailed;

  DeleteStage get deleteStage => _delete;

  /// Há uma tela de conta por cima do app.
  bool get covers =>
      _delete != DeleteStage.closed ||
      conflict != null ||
      scheduledDeletion != null;

  /// O lobby diz quando o jogador está na mesa: as telas de conta esperam a volta.
  set atTable(bool value) {
    if (_atTable == value) return;
    _atTable = value;
    _notify();
  }

  /// Resposta do `GET /api/me`. Fora da mesa, tenta salvar a conta sozinho uma vez por abertura
  /// (`docs/05` §4.8.1).
  void applyMe({
    required bool google,
    required bool apple,
    required int? deletionScheduledFor,
    required bool seated,
  }) {
    _google = google;
    _apple = apple;
    if (_scheduledFor != deletionScheduledFor) _cancelFailed = false;
    _scheduledFor = deletionScheduledFor;
    _atTable = seated;
    unawaited(_session.confirmAccountAlive());
    final here = _linkedHere ?? false;
    if (here) {
      _conflict = null;
      _notice = LinkNotice.none;
    }
    _notify();
    if (!here && !seated && !_autoTried && deletionScheduledFor == null) {
      _autoTried = true;
      unawaited(_autoLink());
    }
  }

  Future<void> _autoLink() async {
    final userId = _session.userId;
    if (userId == null) return;
    final generation = _generation;
    try {
      final kept = await _session.readNote(keptNoteKey(userId));
      if (generation != _generation) return;
      if (kept != null) {
        _state = LinkState.keptOther;
        _notify();
        return;
      }
    } on Object {
      // sem a nota: no pior caso o app pergunta de novo
    }
    final entry = await _store.signedIn();
    if (generation != _generation || _busy) return;
    switch (entry) {
      case StoreEntry.signedIn:
        await _link(userAsked: false);
      case StoreEntry.declined:
        _state = LinkState.declined;
        _notify();
      case StoreEntry.unavailable:
        _state = LinkState.unavailable;
        _notify();
    }
  }

  /// `SALVAR` e `VER AS DUAS CONTAS`.
  Future<void> save() async {
    if (_busy) return;
    _busy = true;
    _notice = LinkNotice.none;
    _notify();
    final generation = _generation;
    try {
      var entry = await _store.signedIn();
      if (entry != StoreEntry.signedIn) entry = await _store.signIn();
      if (generation != _generation) return;
      switch (entry) {
        case StoreEntry.signedIn:
          _busy = false;
          await _link(userAsked: true);
        case StoreEntry.declined:
          _state = LinkState.declined;
        case StoreEntry.unavailable:
          _state = LinkState.unavailable;
      }
    } finally {
      _busy = false;
      _notify();
    }
  }

  Future<void> _link({required bool userAsked}) async {
    if (_busy) return;
    _busy = true;
    _notify();
    final generation = _generation;
    try {
      final proof = await _store.proof();
      if (generation != _generation) return;
      if (proof == null) {
        if (userAsked) _notice = LinkNotice.storeFailed;
        return;
      }
      final conflict = await _session.withSession(
        (access, refreshToken) => _api.link(
          access: access,
          refreshToken: refreshToken,
          provider: provider,
          proof: proof,
        ),
      );
      if (generation != _generation) return;
      if (conflict == null) {
        if (provider == StoreProvider.google) {
          _google = true;
        } else {
          _apple = true;
        }
        _state = null;
        _conflict = null;
      } else {
        _conflict = conflict;
        _conflictNotice = ConflictNotice.none;
      }
    } on AccountException catch (e) {
      if (generation != _generation) return;
      switch (e.failure) {
        case AccountFailure.banned:
          // fala do perfil da loja, não da conta em uso (`docs/05` §4.5)
          _state = LinkState.bannedProfile;
        case AccountFailure.notImplemented:
          _state = LinkState.unavailable;
        case AccountFailure.alreadyLinked:
          if (userAsked) _notice = LinkNotice.otherProfile;
        case _:
          if (userAsked) _notice = LinkNotice.storeFailed;
      }
    } on AuthException {
      // a sessão já mostra o que houve
    } on Object {
      if (userAsked) _notice = LinkNotice.storeFailed;
    } finally {
      if (generation == _generation) {
        _busy = false;
        _notify();
      }
    }
  }

  // ---- conflito ------------------------------------------------------------------------------

  Future<void> useSavedAccount() async {
    final conflict = _conflict;
    if (conflict == null || _busy) return;
    _busy = true;
    _conflictNotice = ConflictNotice.none;
    _notify();
    var retryLink = false;
    try {
      await _session.switchTo(
        (access, refreshToken) => _api.switchAccount(
          access: access,
          refreshToken: refreshToken,
          ticket: conflict.ticket,
        ),
      );
      _conflict = null;
      onAccountChanged?.call();
    } on AccountException catch (e) {
      switch (e.failure) {
        case AccountFailure.seated:
          _conflictNotice = ConflictNotice.seated;
        case AccountFailure.invalidTicket:
          retryLink = true;
        case AccountFailure.banned:
          _conflict = null;
          _state = LinkState.bannedProfile;
        case _:
          _conflictNotice = ConflictNotice.network;
      }
    } on AuthException {
      _conflict = null;
    } finally {
      _busy = false;
      _notify();
    }
    if (retryLink) {
      // o ticket venceu: refaz o `link` e mostra o conflito de novo
      await _link(userAsked: true);
      if (_conflict != null) {
        _conflictNotice = ConflictNotice.expired;
        _notify();
      }
    }
  }

  Future<void> keepCurrentAccount() async {
    if (_conflict == null || _busy) return;
    final userId = _session.userId;
    _conflict = null;
    _state = LinkState.keptOther;
    _notify();
    if (userId != null) await _session.writeNote(keptNoteKey(userId), '1');
  }

  // ---- excluir -------------------------------------------------------------------------------

  void openDelete() {
    if (_delete != DeleteStage.closed) return;
    _delete = DeleteStage.confirm;
    _notify();
  }

  void closeDelete() {
    if (_delete == DeleteStage.closed || _delete == DeleteStage.sending) return;
    _delete = DeleteStage.closed;
    _notify();
  }

  Future<void> confirmDelete() async {
    if (_delete != DeleteStage.confirm && _delete != DeleteStage.failed) return;
    _delete = DeleteStage.sending;
    _notify();
    try {
      await _session.deleteAccount();
      _delete = DeleteStage.closed;
      _scheduledFor = null;
      _conflict = null;
    } on Object {
      // sem resposta que valha: o jogador tenta de novo (a nota local cobre a resposta perdida)
      _delete = _session.status == AuthStatus.signedIn
          ? DeleteStage.failed
          : DeleteStage.closed;
    }
    _notify();
  }

  // ---- agendada pelo site --------------------------------------------------------------------

  Future<void> cancelScheduledDeletion() async {
    if (_busy || _scheduledFor == null) return;
    _busy = true;
    _cancelFailed = false;
    _notify();
    try {
      await _session.withSession((access, _) => _api.cancelDeletion(access));
      _scheduledFor = null;
    } on AccountException catch (e) {
      if (e.failure == AccountFailure.nothingScheduled) {
        _scheduledFor = null;
      } else {
        _cancelFailed = true;
      }
    } on AuthException {
      _cancelFailed = true;
    } finally {
      _busy = false;
      _notify();
    }
  }

  // ---------------------------------------------------------------------------------------------

  /// Outra conta: nada do que foi lido vale mais.
  void _onSession() {
    final generation = _session.accountGeneration;
    final gone = _session.status == AuthStatus.deleted ||
        _session.status == AuthStatus.sessionLost;
    if (generation == _generation && !gone) {
      _notify();
      return;
    }
    _generation = generation;
    _google = null;
    _apple = null;
    _state = null;
    _notice = LinkNotice.none;
    _autoTried = false;
    _conflict = null;
    _conflictNotice = ConflictNotice.none;
    _scheduledFor = null;
    _cancelFailed = false;
    if (_delete != DeleteStage.sending) _delete = DeleteStage.closed;
    _busy = false;
    _notify();
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    _session.removeListener(_onSession);
    super.dispose();
  }
}
