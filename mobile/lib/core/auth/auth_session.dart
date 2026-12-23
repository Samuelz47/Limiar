/// Sessão guest do app (M4-T4, docs/03 §3.7, docs/04 A4): conta criada em silêncio no 1º acesso,
/// tokens no armazenamento seguro e refresh que nunca corre em paralelo.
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
import 'auth_api.dart';
import 'auth_tokens.dart';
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
}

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
  })  : _api = api,
        _store = store,
        _clock = clock ?? ServerClock(),
        _now = now ?? DateTime.now,
        _newDeviceId = newDeviceId ?? generateDeviceId;

  final AuthApi _api;
  final TokenStore _store;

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

  AuthStatus get status => _status;
  AuthBlock? get block => _block;

  /// Id da conta atual, ou `null` sem sessão.
  String? get userId => _tokens?.userId;

  /// Access JWT válido. Cria a conta guest no 1º acesso e renova o access perto de vencer.
  ///
  /// [staleAccess] é o token que acabou de levar `401` num REST: se a sessão já tem outro, devolve
  /// esse (alguém renovou); se é o mesmo, renova na hora (salvo [minRejectedAge]).
  ///
  /// Lança [AuthException]: `network`/`server` (tentar de novo depois; os tokens ficam), e
  /// `invalidRefresh`/`accountBanned`/`guestLimit` quando [status] pede ação do jogador.
  Future<String> accessToken({String? staleAccess}) async {
    await _ensureLoaded();
    _throwIfHeld();
    if (staleAccess != null) rejectAccess(staleAccess);
    final tokens = _tokens;
    if (tokens == null) {
      await _singleFlight(_createGuest);
    } else if (_rejected(tokens) ||
        (staleAccess == null && _expiresSoon(tokens))) {
      await _singleFlight(() => _refresh(tokens));
    }
    _throwIfHeld();
    return _tokens!.accessToken;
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
    _loaded = true;
    _status = stored == null ? AuthStatus.signedOut : AuthStatus.signedIn;
    notifyListeners();
  }

  void _throwIfHeld() {
    switch (_status) {
      case AuthStatus.sessionLost:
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

  Future<void> _createGuest() async {
    var deviceId = await _store.readDeviceId();
    if (deviceId == null || deviceId.isEmpty) {
      deviceId = _newDeviceId();
      await _store.writeDeviceId(deviceId);
    }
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

  Future<void> _refresh(AuthTokens current) async {
    final AuthTokens next;
    try {
      next = await _api.refresh(current.refreshToken);
    } on AuthException catch (e) {
      if (e.failure == AuthFailure.invalidRefresh) {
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
  }

  /// Grava o par novo e só depois o põe em uso (regra 2 do cabeçalho).
  Future<void> _adopt(AuthTokens next) async {
    await _persist(next);
    _tokens = next;
    _rejectedAccess = null;
    _adoptedAt = (wall: _wallMs(), local: _clock.localNowMs);
    _clockWrongAtSample = _remainingMs(next) < minFreshLifetime.inMilliseconds
        ? _clock.samplesSeen
        : null;
    _block = null;
    _setStatus(AuthStatus.signedIn);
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
