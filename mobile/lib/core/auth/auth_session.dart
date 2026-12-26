/// Sessão guest do app (M4-T4, docs/03 §3.7, docs/04 A4): conta criada em silêncio no 1º acesso,
/// tokens no armazenamento seguro e refresh que nunca corre em paralelo.
///
/// **Perfil da loja (M4-T34, `docs/05` §4.8):** sem tokens e com o perfil disponível, a conta nasce por
/// `POST /api/auth/store/{loja}` (volta a conta salva, ou cria uma já salva); qualquer outra coisa cai na
/// convidada. Toda criação passa por [_createAccount], o ponto único onde entram passos da abertura.
/// Os pedidos que levam o refresh no corpo (`link`, `switch`, `delete`) passam por [withSession].
///
/// **Trava da idade (M4-T43, `docs/05` §4.9, `docs/04` A4):** enquanto [AuthSession.isOpen] for falso,
/// nenhum pedido de conta sai e nenhum token é entregue ([SessionLockedException]). Um pedido já enviado
/// termina e o par novo é gravado, porque descartá-lo perderia a conta.
///
/// O cliente não decide nada de conta: guarda o que o servidor devolveu, entrega o access JWT a quem
/// pedir e, quando o servidor diz que o refresh não vale mais, **avisa o jogador antes** de abrir uma
/// conta nova (docs/05 §4.5).
///
/// Cuidados com o refresh estrito do servidor (reuso → revoga **todos** os tokens do usuário; P-74):
/// 1. **Um único refresh em voo.** Quem pede o token enquanto há um refresh andando espera o mesmo
///    `Future` (hub reconectando + REST ao mesmo tempo é o caso real).
/// 2. **Grava o par novo antes de usá-lo.** O access só sai de [accessToken] depois de o armazenamento
///    confirmar a escrita; se o app morrer logo depois, o refresh que sobrou é o novo, não o revogado.
/// 3. **Nunca reenvia o refresh de uma resposta 2xx.** Depois de um sucesso, o par antigo sai da memória
///    e do armazenamento na mesma troca.
/// O que sobra: um refresh cuja **resposta se perdeu na rede** (o servidor rotacionou, o app não viu)
/// é reenviado depois e o servidor o trata como reuso. Isso só se resolve no servidor (janela de
/// tolerância, P-74).
///
/// **Quando renovar, com o relógio do aparelho errado (P-90).** O relógio só antecipa a renovação;
/// quem diz que o access venceu é o servidor, com `401`:
/// - Com amostra do [ServerClock], a validade é medida no relógio do servidor. Sem amostra (abertura
///   do app: o hub ainda não conectou), no do aparelho.
/// - **Adiantado:** um par que acabou de ser emitido e já parece quase vencido prova que o relógio está
///   errado. O relógio deixa de contar para esse par até chegar uma amostra nova do servidor. Custo: no
///   máximo um refresh a mais por abertura ou por ajuste do relógio.
/// - **Atrasado:** o servidor recusa o access com `401`, no hub ([AuthSession.rejectAccess]) ou no REST
///   (`staleAccess`), e o próximo pedido renova. Rede fora, `5xx` e drain não são `401` e não renovam.
/// - Um par recém-emitido que também leva `401` não é problema de relógio: um novo só depois de
///   [AuthSession.minRejectedAge].
library;

import 'dart:async';
import 'dart:math';

import 'package:flutter/foundation.dart';

import '../time/server_clock.dart';
import 'account_api.dart';
import 'auth_api.dart';
import 'auth_tokens.dart';
import 'store_platform.dart';
import 'token_store.dart';

/// Quem entrega o access JWT à conexão do hub e às chamadas REST.
typedef AccessTokenSource = Future<String> Function();

enum AuthStatus {
  /// Ainda não leu o armazenamento.
  starting,

  /// Há par de tokens (o access pode estar vencido; [AuthSession.accessToken] renova).
  signedIn,

  /// Sem tokens e sem aviso pendente: o próximo pedido de token cria a conta guest em silêncio
  /// (1º acesso, ou conta nova depois de o jogador ter visto o aviso).
  signedOut,

  /// O servidor recusou o refresh (vencido, desconhecido ou reusado). A conta guest não tem outra
  /// credencial, então a conta antiga não volta. **Nada é criado** até o jogador confirmar o aviso
  /// ([AuthSession.acknowledgeSessionLost]).
  sessionLost,

  /// O servidor não deixa continuar: conta suspensa ou limite de contas novas na rede.
  blocked,

  /// A conta foi excluída (ou está sendo, [AuthSession.deletionReceipt]). Os tokens já saíram e nada é
  /// criado até [AuthSession.startOver].
  deleted,
}

/// Nota local de um pedido de exclusão que ficou sem resposta (`03` §3.8.6). O valor é o `userId` da
/// conta: a nota de uma conta não diz nada sobre outra (SEC-R243-03).
const String kPendingDeletionNote = 'delete_pending';

enum AuthBlock {
  /// `403 ACCOUNT_BANNED`: sem saída no app.
  banned,

  /// `429 GUEST_LIMIT`: tentar de novo mais tarde.
  guestLimit,
}

class AuthSession extends ChangeNotifier {
  AuthSession({
    required AuthApi api,
    required TokenStore store,
    required this.platform,
    required this.appVersion,
    ServerClock? clock,
    DateTime Function()? now,
    String Function()? newDeviceId,
    this.refreshMargin = const Duration(seconds: 60),
    this.minFreshLifetime = const Duration(minutes: 5),
    this.minRejectedAge = const Duration(minutes: 1),
    StorePlatform? storePlatform,
    AccountApi? accountApi,
    bool Function()? isOpen,
  }) : _api = api,
       _isOpen = isOpen ?? _alwaysOpen,
       _store = store,
       _storePlatform = storePlatform,
       _accountApi = accountApi,
       _clock = clock ?? ServerClock(),
       _now = now ?? DateTime.now,
       _newDeviceId = newDeviceId ?? generateDeviceId;

  static bool _alwaysOpen() => true;

  final AuthApi _api;

  /// Trava da idade; consultada a cada passo.
  final bool Function() _isOpen;
  final TokenStore _store;

  /// Perfil da loja e rotas da conta; sem eles, a conta nasce só convidada.
  final StorePlatform? _storePlatform;
  final AccountApi? _accountApi;

  /// O mesmo do `HubClient`, que o alimenta.
  final ServerClock _clock;

  /// Relógio de parede do aparelho: pode estar errado e pode mudar com o app aberto.
  final DateTime Function() _now;
  final String Function() _newDeviceId;

  /// `android` ou `ios` (`03` §3.7).
  final String platform;
  final String appVersion;

  /// Renova o access quando faltar menos que isso para vencer.
  final Duration refreshMargin;

  /// Um par recém-emitido (o servidor dá 15 min, `03` §3.7) que pareça durar menos que isso mostra que
  /// o relógio está errado.
  final Duration minFreshLifetime;

  /// Idade mínima de um par emitido nesta execução para um `401` render outro refresh.
  final Duration minRejectedAge;

  AuthStatus _status = AuthStatus.starting;
  AuthBlock? _block;
  AuthTokens? _tokens;
  bool _loaded = false;
  Future<void>? _inFlight;

  /// Access que o servidor recusou com `401`.
  String? _rejectedAccess;

  /// O relógio não vale para o par atual enquanto [ServerClock.samplesSeen] for este valor.
  int? _clockWrongAtSample;

  /// Quando o par atual foi emitido, nos dois relógios locais; `null` se veio do armazenamento.
  ({int wall, int local})? _adoptedAt;

  String? _knownUserId;
  int _generation = 0;
  DeletionReceipt? _deletion;

  AuthStatus get status => _status;
  AuthBlock? get block => _block;

  /// Id da conta atual, ou `null` sem sessão.
  String? get userId => _tokens?.userId;

  /// Muda quando a conta passa a ser outra (troca pela loja, conta nova depois de um aviso): o app
  /// descarta o que leu da anterior.
  int get accountGeneration => _generation;

  /// Só em [AuthStatus.deleted].
  DeletionReceipt? get deletionReceipt => _deletion;

  /// Código da conta guardada no aparelho, para a tela de bloqueio (`docs/05` §4.9.2). Só lê o cofre:
  /// não fala com o servidor e funciona com a sessão travada.
  Future<String?> storedAccountCode() async {
    if (_status == AuthStatus.deleted)
      return null; // o cofre ainda pode estar sendo limpo
    try {
      return userId ?? (await _store.readTokens())?.userId;
    } on Object {
      return null;
    }
  }

  /// Cofre das notas locais da conta (M4-T34).
  Future<String?> readNote(String key) => _store.readNote(key);

  Future<void> writeNote(String key, String? value) async {
    try {
      await _store.writeNote(key, value);
    } on Object {
      // nota perdida: no pior caso o app pergunta de novo
    }
  }

  /// Access JWT válido. Cria a conta guest no 1º acesso e renova o access perto de vencer.
  ///
  /// [staleAccess] é o token que acabou de levar `401` num REST: se a sessão já tem outro, devolve
  /// esse (alguém renovou); se é o mesmo, renova na hora (salvo [minRejectedAge]).
  ///
  /// Lança [AuthException]: `network`/`server` (tentar de novo depois; os tokens ficam), e
  /// `invalidRefresh`/`accountBanned`/`guestLimit` quando [status] pede ação do jogador.
  Future<String> accessToken({String? staleAccess}) async {
    _throwIfLocked();
    await _ensureLoaded();
    _throwIfHeld();
    if (staleAccess != null) rejectAccess(staleAccess);
    final tokens = _tokens;
    if (tokens == null) {
      await _singleFlight(
        () => _exclusive(() async {
          _throwIfHeld();
          if (_tokens == null) await _createAccount();
        }),
      );
    } else if (_rejected(tokens) ||
        (staleAccess == null && _expiresSoon(tokens))) {
      // Dentro do cadeado, o par pode já ter sido trocado por um pedido da conta: nesse caso o refresh
      // capturado aqui morreu e reenviá-lo seria reuso.
      await _singleFlight(
        () => _exclusive(() async {
          _throwIfHeld();
          final current = _tokens;
          if (current?.refreshToken == tokens.refreshToken) {
            await _refresh(current!);
          }
        }),
      );
    }
    _throwIfHeld();
    return _tokens!.accessToken;
  }

  /// Faz um pedido da conta [owner] (`link`, `switch`, `delete`, cancelar a exclusão) sem que nada
  /// rotacione o par no meio. Se o servidor recusar o access (`401` sem código), renova uma vez e
  /// repete. [owner] é a conta do toque: se a sessão já é de outra quando o cadeado abre, nada é
  /// enviado ([AccountFailure.accountChanged], SEC-R243-02).
  Future<T> withSession<T>(
    String owner,
    Future<T> Function(String access, String refreshToken) call,
  ) async {
    await accessToken();
    return _exclusive(() async {
      _throwIfHeld();
      var tokens = _tokens;
      if (tokens == null) {
        throw const AuthException(AuthFailure.invalidRefresh);
      }
      if (tokens.userId != owner) {
        throw const AccountException(AccountFailure.accountChanged);
      }
      try {
        return await call(tokens.accessToken, tokens.refreshToken);
      } on AccountException catch (e) {
        if (e.failure != AccountFailure.accessRejected) rethrow;
        _throwIfLocked();
        await _refresh(tokens);
        _throwIfLocked();
        tokens = _tokens!;
        return call(tokens.accessToken, tokens.refreshToken);
      }
    });
  }

  /// `POST /api/auth/switch` deu um par novo: passa a ser a sessão.
  Future<void> switchTo(
    String owner,
    Future<AuthTokens> Function(String, String) call,
  ) async {
    await withSession<void>(owner, (access, refreshToken) async {
      await _adopt(await call(access, refreshToken));
    });
  }

  /// Exclui a conta (`POST /api/me/delete`). Lança [AccountException] ou [AuthException] quando não há
  /// resposta que valha; devolve o recibo (e passa a [AuthStatus.deleted]) quando a conta saiu.
  Future<DeletionReceipt> deleteAccount(String owner) async {
    final api = _accountApi!;
    final hadPending = await _pendingOwner() == owner;
    // Primeiro um access válido: uma sessão já encerrada não pode parecer conta excluída.
    await accessToken();
    if (userId != owner) {
      throw const AccountException(AccountFailure.accountChanged);
    }
    await writeNote(kPendingDeletionNote, owner);
    _deletionInFlight = true;
    try {
      return await withSession(owner, (access, refreshToken) async {
        final receipt = await api.deleteAccount(
          access: access,
          refreshToken: refreshToken,
        );
        // Ainda no cadeado: nada renova o par de uma conta que já saiu.
        await _markDeleted(receipt);
        return receipt;
      });
    } on AccountException catch (e) {
      switch (e.failure) {
        case AccountFailure.invalidRefresh when hadPending:
          // A resposta do pedido anterior se perdeu e a conta já não existe (`03` §3.8.6).
          const receipt = DeletionReceipt(finished: true);
          await _markDeleted(receipt);
          return receipt;
        case AccountFailure.invalidRefresh:
        case AccountFailure.invalidRequest:
        case AccountFailure.rateLimited:
          await writeNote(kPendingDeletionNote, null);
        case AccountFailure.accountChanged when !hadPending:
          await writeNote(kPendingDeletionNote, null); // nada foi enviado
        case _:
          break; // sem resposta certa: a nota fica
      }
      rethrow;
    } on AuthException {
      final done = _deletion;
      if (_status == AuthStatus.deleted && done != null) return done;
      rethrow;
    } finally {
      _deletionInFlight = false;
    }
  }

  /// Um pedido de exclusão está no ar: nada apaga a nota dele agora.
  bool _deletionInFlight = false;

  /// O servidor respondeu um pedido autenticado: a conta existe, o pedido de exclusão não passou.
  Future<void> confirmAccountAlive() async {
    if (_deletionInFlight) return;
    final current = userId;
    if (current != null && await _pendingOwner() == current) {
      await writeNote(kPendingDeletionNote, null);
    }
  }

  /// Conta do pedido de exclusão sem resposta, se houver.
  Future<String?> _pendingOwner() async {
    try {
      return await _store.readNote(kPendingDeletionNote);
    } on Object {
      return null;
    }
  }

  Future<void> _markDeleted(DeletionReceipt receipt) async {
    _deletion = receipt;
    _tokens = null;
    _setStatus(AuthStatus.deleted);
    try {
      await _store.clearTokens();
    } on Object {
      // o par morto é recusado pelo servidor na próxima abertura
    }
    await writeNote(kPendingDeletionNote, null);
  }

  /// O jogador viu o aviso de conta excluída e quer começar de novo.
  Future<void> startOver() async {
    if (_status != AuthStatus.deleted) return;
    _deletion = null;
    _setStatus(AuthStatus.signedOut);
    try {
      await accessToken();
    } on AuthException {
      // O estado já diz o que houve; o hub tenta de novo pelo backoff dele.
    }
  }

  /// O servidor recusou [access] com `401` (hub ou REST): o próximo [accessToken] renova. Só marca, não
  /// chama o servidor. Sem efeito se a sessão já trocou de par.
  void rejectAccess(String access) {
    if (_tokens?.accessToken == access) _rejectedAccess = access;
  }

  /// O jogador viu o aviso de sessão perdida ([AuthStatus.sessionLost]): abre a conta nova.
  /// Sem efeito em outro estado. Se a rede falhar, o estado vira [AuthStatus.signedOut] e o
  /// próximo pedido de token tenta de novo, sem repetir o aviso.
  Future<void> acknowledgeSessionLost() async {
    if (_status != AuthStatus.sessionLost) return;
    _setStatus(AuthStatus.signedOut);
    try {
      await accessToken();
    } on AuthException {
      // O estado já diz o que houve (signedOut, blocked); o hub tenta de novo pelo backoff dele.
    }
  }

  /// Sai de [AuthBlock.guestLimit] para tentar de novo. Banido não tem retorno.
  Future<void> retryBlocked() async {
    if (_status != AuthStatus.blocked || _block != AuthBlock.guestLimit) return;
    _block = null;
    _setStatus(_tokens == null ? AuthStatus.signedOut : AuthStatus.signedIn);
    try {
      await accessToken();
    } on AuthException {
      // idem
    }
  }

  // ---------------------------------------------------------------------------------------------

  Future<void> _ensureLoaded() async {
    if (_loaded) return;
    // Falha do armazenamento (Keychain bloqueado, p.ex.) sobe e **não** marca como lido: a próxima
    // chamada lê de novo, em vez de abrir uma conta nova por cima de uma que existe.
    final stored = await _store.readTokens();
    if (_loaded) return; // outra chamada concorrente terminou primeiro
    _tokens = stored;
    _knownUserId = stored?.userId;
    _loaded = true;
    _status = stored == null ? AuthStatus.signedOut : AuthStatus.signedIn;
    notifyListeners();
  }

  void _throwIfLocked() {
    if (!_isOpen()) throw const SessionLockedException();
  }

  void _throwIfHeld() {
    _throwIfLocked();
    switch (_status) {
      case AuthStatus.sessionLost:
      case AuthStatus.deleted:
        throw const AuthException(AuthFailure.invalidRefresh);
      case AuthStatus.blocked:
        throw AuthException(
          _block == AuthBlock.banned
              ? AuthFailure.accountBanned
              : AuthFailure.guestLimit,
        );
      case AuthStatus.starting:
      case AuthStatus.signedIn:
      case AuthStatus.signedOut:
        return;
    }
  }

  /// Quanto falta para o access vencer, pelo melhor relógio que há agora.
  int _remainingMs(AuthTokens tokens) =>
      tokens.accessExpiresAt -
      (_clock.isSynced ? _clock.serverNowAcrossSuspendMs() : _wallMs());

  int _wallMs() => _now().millisecondsSinceEpoch;

  bool _expiresSoon(AuthTokens tokens) =>
      _clockWrongAtSample != _clock.samplesSeen &&
      _remainingMs(tokens) <= refreshMargin.inMilliseconds;

  bool _rejected(AuthTokens tokens) {
    if (_rejectedAccess != tokens.accessToken) return false;
    final adopted = _adoptedAt;
    if (adopted == null) return true;
    // O maior dos dois: o monotônico para com o aparelho suspenso e o de parede pode ser atrasado.
    final age = max(
      _wallMs() - adopted.wall,
      _clock.localNowMs - adopted.local,
    );
    return age >= minRejectedAge.inMilliseconds;
  }

  /// Todo mundo que precisa de um `guest`/`refresh` ao mesmo tempo espera o mesmo trabalho.
  Future<void> _singleFlight(Future<void> Function() job) {
    return _inFlight ??= job().whenComplete(() => _inFlight = null);
  }

  /// Cadeado dos pedidos que leem ou rotacionam o par; `null` = livre.
  Future<void>? _tail;

  Future<T> _exclusive<T>(Future<T> Function() job) {
    final previous = _tail;
    final run = previous == null ? job() : previous.then((_) => job());
    late final Future<void> done;
    done = run.then<void>((_) {}, onError: (Object _) {}).whenComplete(() {
      if (identical(_tail, done)) _tail = null;
    });
    _tail = done;
    return run;
  }

  /// Conta nova ou salva. **Ponto único** onde a abertura cria conta (`docs/05` §4.8.1).
  Future<void> _createAccount() async {
    var deviceId = await _store.readDeviceId();
    if (deviceId == null || deviceId.isEmpty) {
      deviceId = _newDeviceId();
      await _store.writeDeviceId(deviceId);
    }
    _throwIfLocked();
    if (await _enterByStore(deviceId)) return;
    _throwIfLocked();
    final AuthTokens created;
    try {
      created = await _api.createGuest(
        deviceId: deviceId,
        platform: platform,
        appVersion: appVersion,
      );
    } on AuthException catch (e) {
      _blockOn(e);
      rethrow;
    }
    await _adopt(created);
  }

  /// `true` se a conta veio pelo perfil da loja. `false` = segue como convidado. Lança quando o
  /// servidor mandou parar (suspensa, limite) ou a rede falhou (a próxima tentativa volta pela loja).
  Future<bool> _enterByStore(String deviceId) async {
    final store = _storePlatform;
    final api = _accountApi;
    if (store == null || api == null) return false;
    if (await store.signedIn() != StoreEntry.signedIn) return false;
    final proof = await store.proof();
    if (proof == null) return false;
    _throwIfLocked();
    final StoreSession session;
    try {
      session = await api.storeSignIn(
        provider: store.provider,
        deviceId: deviceId,
        platform: platform,
        appVersion: appVersion,
        proof: proof,
      );
    } on AccountException catch (e) {
      final failure = switch (e.failure) {
        AccountFailure.banned => AuthFailure.accountBanned,
        AccountFailure.guestLimit => AuthFailure.guestLimit,
        AccountFailure.rateLimited => AuthFailure.rateLimited,
        AccountFailure.network => AuthFailure.network,
        _ =>
          null, // prova recusada, loja fora, exclusão em andamento: convidado
      };
      if (failure == null) return false;
      final refused = AuthException(failure, status: e.status);
      _blockOn(refused);
      throw refused;
    }
    await _adopt(session.tokens);
    return true;
  }

  Future<void> _refresh(AuthTokens current) async {
    final AuthTokens next;
    try {
      next = await _api.refresh(current.refreshToken);
    } on AuthException catch (e) {
      if (e.failure == AuthFailure.invalidRefresh &&
          await _pendingOwner() == current.userId) {
        // Pedido de exclusão sem resposta e o refresh morreu: a conta foi excluída (`03` §3.8.6).
        await _markDeleted(const DeletionReceipt(finished: true));
      } else if (e.failure == AuthFailure.invalidRefresh) {
        // O servidor não aceita mais esse refresh (e, se foi reuso, revogou os outros). Esquece o par
        // para nunca reenviá-lo, e segura a conta nova até o aviso.
        _tokens = null;
        _setStatus(AuthStatus.sessionLost);
        try {
          await _store.clearTokens();
        } on Object {
          // Sobrou o par morto no disco: na próxima abertura o servidor recusa de novo e o aviso volta.
        }
      } else {
        _blockOn(e);
      }
      rethrow;
    }
    await _adopt(next);
    await confirmAccountAlive();
  }

  /// Grava o par novo e só depois o põe em uso (regra 2 do cabeçalho).
  Future<void> _adopt(AuthTokens next) async {
    await _persist(next);
    final changed = _knownUserId != null && _knownUserId != next.userId;
    _knownUserId = next.userId;
    if (changed) _generation++;
    _tokens = next;
    _rejectedAccess = null;
    _adoptedAt = (wall: _wallMs(), local: _clock.localNowMs);
    _clockWrongAtSample = _remainingMs(next) < minFreshLifetime.inMilliseconds
        ? _clock.samplesSeen
        : null;
    _block = null;
    final announced = _status != AuthStatus.signedIn;
    _setStatus(AuthStatus.signedIn);
    if (changed && !announced) notifyListeners();
  }

  /// Três tentativas. Se o armazenamento seguir falhando, a sessão continua só na memória: pior que
  /// isso seria descartar um par que o servidor já tornou o único válido.
  Future<void> _persist(AuthTokens tokens) async {
    for (var attempt = 0; attempt < 3; attempt++) {
      try {
        await _store.writeTokens(tokens);
        return;
      } on Object {
        // tenta de novo
      }
    }
  }

  void _blockOn(AuthException e) {
    switch (e.failure) {
      case AuthFailure.accountBanned:
        _block = AuthBlock.banned;
        _setStatus(AuthStatus.blocked);
      case AuthFailure.guestLimit:
        _block = AuthBlock.guestLimit;
        _setStatus(AuthStatus.blocked);
      case AuthFailure.invalidRefresh:
      case AuthFailure.rateLimited:
      case AuthFailure.invalidRequest:
      case AuthFailure.network:
      case AuthFailure.server:
        break;
    }
  }

  void _setStatus(AuthStatus next) {
    if (_status == next) return;
    _status = next;
    notifyListeners();
  }
}
