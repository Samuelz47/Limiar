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

/// Nota local: o jogador já respondeu se salva esta conta no perfil do aparelho.
String askedNoteKey(String userId) => 'asked.$userId';

/// Prepara a saída com o access da conta atual e devolve como desfazer a preparação.
typedef PrepareAccountDeparture = Future<VoidCallback?> Function(
  String owner,
  String access,
);

class AccountController extends ChangeNotifier {
  AccountController({
    required AuthSession session,
    required this._api,
    required this._store,
    this.onAccountChanged,
    this.hasUndeliveredPurchase,
    this._purchaseOpening,
  }) : _session = session,
       _generation = session.accountGeneration {
    _session.addListener(_onSession);
    _purchaseOpening?.addListener(_notify);
  }

  final ValueListenable<bool>? _purchaseOpening;

  /// Há cobrança abrindo (M4-T40): trocar e excluir a conta esperam (SEC-R253-03).
  bool get purchaseOpening => _purchaseOpening?.value ?? false;

  final AuthSession _session;
  final AccountApi _api;
  final StorePlatform _store;

  /// A sessão passou para outra conta (troca): o app reconecta o hub.
  final VoidCallback? onAccountChanged;

  PrepareAccountDeparture? _prepareAccountDeparture;

  /// Liga a limpeza opcional da conta ao ciclo de vida de quem a fornece.
  VoidCallback attachDeparturePreparation(PrepareAccountDeparture prepare) {
    _prepareAccountDeparture = prepare;
    return () {
      if (identical(_prepareAccountDeparture, prepare)) {
        _prepareAccountDeparture = null;
      }
    };
  }

  Future<bool> _leaveAccount(
    String owner,
    Future<void> Function() leave,
  ) async {
    final prepare = _prepareAccountDeparture;
    if (prepare == null) {
      await leave();
      return true;
    }

    final generation = _session.accountGeneration;
    final access = await _session.accessToken();
    bool stayed() =>
        _session.status == AuthStatus.signedIn &&
        _session.userId == owner &&
        _session.accountGeneration == generation;

    VoidCallback? restore;
    try {
      if (stayed()) restore = await prepare(owner, access);
    } on Object {
      // A preparação é opcional. A operação autenticada decide se a conta pode sair.
    }
    try {
      if (purchaseOpening) return false;
      if (!stayed()) {
        throw const AccountException(AccountFailure.accountChanged);
      }
      await leave();
      return true;
    } finally {
      if (stayed()) {
        try {
          restore?.call();
        } on Object {
          // A volta ao app também pode renovar o registro.
        }
      }
    }
  }

  /// Há compra de fichas ainda não entregue (M4-T40): o aviso aparece antes de excluir.
  final Future<bool> Function()? hasUndeliveredPurchase;

  bool _undelivered = false;

  bool get undeliveredPurchase => _undelivered;

  int _generation;
  bool _disposed = false;

  bool? _google;
  bool? _apple;
  LinkState? _state;
  LinkNotice _notice = LinkNotice.none;
  bool _busy = false;
  bool _autoTried = false;
  bool _atTable = false;

  /// Conta a que a pergunta "salvar?" se refere; `null` = sem pergunta.
  String? _askOwner;

  LinkConflict? _conflict;
  String? _conflictOwner;
  ConflictNotice _conflictNotice = ConflictNotice.none;

  int? _scheduledFor;
  String? _scheduledOwner;
  bool _cancelFailed = false;

  DeleteStage _delete = DeleteStage.closed;
  String? _deleteOwner;

  StoreProvider get provider => _store.provider;

  /// `null` enquanto o `/api/me` não respondeu.
  bool? get linkedGoogle => _google;
  bool? get linkedApple => _apple;
  bool? get _linkedHere => provider == StoreProvider.google ? _google : _apple;

  LinkState get state =>
      _linkedHere ?? false ? LinkState.linked : (_state ?? LinkState.guest);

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

  /// Pergunta, fora da mesa, se salva esta conta no perfil do aparelho (`docs/05` §4.8.1).
  bool get savePrompt => !_atTable && _askOwner != null;

  /// Há uma tela de conta por cima do app.
  bool get covers =>
      _delete != DeleteStage.closed ||
      conflict != null ||
      scheduledDeletion != null ||
      savePrompt;

  /// O lobby diz quando o jogador está na mesa: as telas de conta esperam a volta.
  set atTable(bool value) {
    if (_atTable == value) return;
    _atTable = value;
    _notify();
  }

  /// Resposta do `GET /api/me`. Fora da mesa, uma vez por abertura, confere o perfil do aparelho e,
  /// se a conta ainda não está salva, pergunta ao jogador (`docs/05` §4.8.1). **Nunca vincula sem
  /// toque** (SEC-R243-01): o vínculo não se desfaz e abre a conta para quem usa o perfil.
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
    _scheduledOwner = _session.userId;
    _atTable = seated;
    unawaited(_session.confirmAccountAlive());
    final here = _linkedHere ?? false;
    if (here) {
      _conflict = null;
      _askOwner = null;
      _notice = LinkNotice.none;
    }
    _notify();
    if (!here && !seated && !_autoTried && deletionScheduledFor == null) {
      _autoTried = true;
      unawaited(_checkProfile());
    }
  }

  Future<void> _checkProfile() async {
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
        String? asked;
        try {
          asked = await _session.readNote(askedNoteKey(userId));
        } on Object {
          // sem a nota: pergunta de novo
        }
        if (generation != _generation || _busy || asked != null) return;
        if (_linkedHere ?? false) return;
        _askOwner = userId;
        _notify();
      case StoreEntry.declined:
        _state = LinkState.declined;
        _notify();
      case StoreEntry.unavailable:
        _state = LinkState.unavailable;
        _notify();
    }
  }

  // ---- "salvar esta conta?" ------------------------------------------------------------------

  /// `SALVAR` na pergunta. Se não der, a pergunta fica aberta com o recado.
  Future<void> acceptSave() async {
    final owner = _askOwner;
    if (owner == null || _busy) return;
    _notice = LinkNotice.none;
    // Só o sucesso responde a pergunta (SEC-R243-06): qualquer outra saída a deixa aberta.
    if (await _link(owner)) await _answered(owner);
  }

  /// `AGORA NÃO`: não pergunta de novo para esta conta; o Perfil continua com o botão.
  Future<void> declineSave() async {
    final owner = _askOwner;
    if (owner == null || _busy) return;
    await _answered(owner);
  }

  Future<void> _answered(String owner) async {
    if (_askOwner == owner) _askOwner = null;
    _notify();
    await _session.writeNote(askedNoteKey(owner), '1');
  }

  /// `SALVAR` e `VER AS DUAS CONTAS`.
  Future<void> save() async {
    final owner = _session.userId; // a conta do toque
    if (owner == null || _busy) return;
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
          await _link(owner);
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

  /// Só por toque do jogador: [owner] é a conta que ele viu ao tocar. `true` quando o servidor
  /// respondeu com o vínculo ou com o conflito.
  Future<bool> _link(String owner) async {
    if (_busy) return false;
    _busy = true;
    _notify();
    final generation = _generation;
    try {
      final proof = await _store.proof();
      if (generation != _generation) return false;
      if (proof == null) {
        _notice = LinkNotice.storeFailed;
        return false;
      }
      final conflict = await _session.withSession(
        owner,
        (access, refreshToken) => _api.link(
          access: access,
          refreshToken: refreshToken,
          provider: provider,
          proof: proof,
        ),
      );
      if (generation != _generation) return false;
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
        _conflictOwner = owner;
        _conflictNotice = ConflictNotice.none;
      }
      return true;
    } on AccountException catch (e) {
      if (generation != _generation) return false;
      switch (e.failure) {
        case AccountFailure.banned:
          // fala do perfil da loja, não da conta em uso (`docs/05` §4.5)
          _state = LinkState.bannedProfile;
        case AccountFailure.notImplemented:
          _state = LinkState.unavailable;
        case AccountFailure.alreadyLinked:
          _notice = LinkNotice.otherProfile;
        case AccountFailure.accountChanged:
          _askOwner = null; // outra conta: nada foi enviado
        case _:
          _notice = LinkNotice.storeFailed;
      }
    } on AuthException {
      // Sessão perdida ou suspensa tem aviso próprio; rede ou `5xx` na renovação não tem nenhum.
      if (_session.status == AuthStatus.signedIn) {
        _notice = LinkNotice.storeFailed;
      }
    } on Object {
      _notice = LinkNotice.storeFailed;
    } finally {
      if (generation == _generation) {
        _busy = false;
        _notify();
      }
    }
    return false;
  }

  // ---- conflito ------------------------------------------------------------------------------

  Future<void> useSavedAccount() async {
    final conflict = _conflict;
    final owner = _conflictOwner;
    if (conflict == null || owner == null || _busy || purchaseOpening) return;
    _busy = true;
    _conflictNotice = ConflictNotice.none;
    _notify();
    var retryLink = false;
    try {
      final switched = await _leaveAccount(
        owner,
        () => _session.switchTo(
          owner,
          (access, refreshToken) => _api.switchAccount(
            access: access,
            refreshToken: refreshToken,
            ticket: conflict.ticket,
          ),
        ),
      );
      if (switched) {
        _conflict = null;
        onAccountChanged?.call();
      }
    } on AccountException catch (e) {
      switch (e.failure) {
        case AccountFailure.seated:
          _conflictNotice = ConflictNotice.seated;
        case AccountFailure.invalidTicket:
          retryLink = true;
        case AccountFailure.banned:
          _conflict = null;
          _state = LinkState.bannedProfile;
        case AccountFailure.accountChanged:
          _conflict = null;
        case _:
          _conflictNotice = ConflictNotice.network;
      }
    } on AuthException {
      if (_session.status == AuthStatus.signedIn) {
        _conflictNotice =
            ConflictNotice.network; // a renovação falhou: nada foi enviado
      } else {
        _conflict = null;
      }
    } finally {
      _busy = false;
      _notify();
    }
    if (retryLink) {
      // o ticket venceu: refaz o `link` e mostra o conflito de novo
      await _link(owner);
      if (_conflict != null) {
        _conflictNotice = ConflictNotice.expired;
        _notify();
      }
    }
  }

  Future<void> keepCurrentAccount() async {
    final owner = _conflictOwner;
    if (_conflict == null || owner == null || _busy) return;
    _conflict = null;
    _state = LinkState.keptOther;
    _notify();
    await _session.writeNote(keptNoteKey(owner), '1');
  }

  // ---- excluir -------------------------------------------------------------------------------

  void openDelete() {
    if (_delete != DeleteStage.closed) return;
    _deleteOwner = _session.userId;
    _delete = DeleteStage.confirm;
    _undelivered = false;
    _notify();
    unawaited(_checkUndelivered(_deleteOwner));
  }

  Future<void> _checkUndelivered(String? owner) async {
    final check = hasUndeliveredPurchase;
    if (check == null) return;
    var found = false;
    try {
      found = await check();
    } on Object {
      // sem como saber: sem aviso extra
    }
    if (!found || _delete == DeleteStage.closed || _deleteOwner != owner) {
      return;
    }
    _undelivered = true;
    _notify();
  }

  void closeDelete() {
    if (_delete == DeleteStage.closed || _delete == DeleteStage.sending) return;
    _delete = DeleteStage.closed;
    _notify();
  }

  Future<void> confirmDelete() async {
    final owner = _deleteOwner;
    if (owner == null || purchaseOpening) return;
    if (_delete != DeleteStage.confirm && _delete != DeleteStage.failed) return;
    final previous = _delete;
    _delete = DeleteStage.sending;
    _notify();
    try {
      final deleted = await _leaveAccount(
        owner,
        () => _session.deleteAccount(owner),
      );
      if (deleted) {
        _delete = DeleteStage.closed;
        _scheduledFor = null;
        _conflict = null;
        _askOwner = null;
      } else {
        _delete = previous;
      }
    } on AccountException catch (e) {
      _delete =
          e.failure == AccountFailure.accountChanged ||
              _session.status != AuthStatus.signedIn
          ? DeleteStage.closed
          : DeleteStage.failed;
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
    final owner = _scheduledOwner;
    if (_busy || _scheduledFor == null || owner == null) return;
    _busy = true;
    _cancelFailed = false;
    _notify();
    try {
      await _session.withSession(
        owner,
        (access, _) => _api.cancelDeletion(access),
      );
      _scheduledFor = null;
    } on AccountException catch (e) {
      if (e.failure == AccountFailure.nothingScheduled ||
          e.failure == AccountFailure.accountChanged) {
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
    final gone =
        _session.status == AuthStatus.deleted ||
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
    _askOwner = null;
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
    _purchaseOpening?.removeListener(_notify);
    super.dispose();
  }
}
