/// Rotas da conta (`docs/03` §3.8, M4-T34): entrar pela loja, salvar, trocar de conta, excluir e
/// cancelar a exclusão. O cliente só envia o pedido e lê a resposta (regra de ouro 1); quem decide
/// saldo, bônus, dono do perfil e exclusão é o servidor.
library;

import 'auth_tokens.dart';
import 'rest_client.dart';
import 'store_platform.dart';

/// Recusa do servidor (ou da rede). O texto mostrado ao jogador é do app, nunca a mensagem daqui.
enum AccountFailure {
  /// `401` do próprio access JWT (sem código, ou `UNAUTHORIZED`): renovar e repetir.
  accessRejected,

  /// `401 INVALID_REFRESH`.
  invalidRefresh,

  /// `401 INVALID_PROOF` ou `PROOF_USED`.
  invalidProof,

  /// `401 INVALID_TICKET`: a troca venceu.
  invalidTicket,

  /// `403 ACCOUNT_BANNED`.
  banned,

  /// `409 ACCOUNT_DELETING`.
  deleting,

  /// `409 ALREADY_LINKED`.
  alreadyLinked,

  /// `409 SEATED`.
  seated,

  /// `409 NOTHING_SCHEDULED`.
  nothingScheduled,

  /// `429 GUEST_LIMIT`.
  guestLimit,

  /// `429` (outro).
  rateLimited,

  /// `400`.
  invalidRequest,

  /// `501`: a loja não está configurada no servidor.
  notImplemented,

  /// `503`.
  unavailable,

  /// Sem resposta: o pedido pode ou não ter chegado.
  network,

  /// Qualquer outra resposta (ou 2xx fora do formato).
  server,

  /// Não é do servidor: a sessão já é de outra conta que a do toque, e nada foi enviado.
  accountChanged,
}

class AccountException implements Exception {
  const AccountException(this.failure, {this.status});

  final AccountFailure failure;
  final int? status;

  @override
  String toString() => 'AccountException($failure, status: $status)';
}

class StoreSession {
  const StoreSession(this.tokens, {required this.created});

  final AuthTokens tokens;

  /// `false`: a conta salva voltou.
  final bool created;
}

/// `409 LINK_CONFLICT` (`03` §3.8.3).
class LinkConflict {
  const LinkConflict({
    required this.savedName,
    required this.savedBalance,
    required this.savedCreatedAt,
    required this.currentName,
    required this.currentBalance,
    required this.currentLinked,
    required this.ticket,
  });

  final String savedName;
  final int savedBalance;

  /// Epoch ms UTC.
  final int savedCreatedAt;
  final String currentName;
  final int currentBalance;

  /// A conta deste aparelho já está salva em outro perfil desta loja.
  final bool currentLinked;
  final String ticket;

  static LinkConflict fromJson(Object? json) {
    if (json is Map<String, dynamic>) {
      final saved = json['saved'];
      final current = json['current'];
      final ticket = json['ticket'];
      if (saved is Map<String, dynamic> &&
          current is Map<String, dynamic> &&
          ticket is String &&
          ticket.isNotEmpty) {
        final savedName = saved['displayName'];
        final savedBalance = saved['balance'];
        final createdAt = saved['createdAt'];
        final currentName = current['displayName'];
        final currentBalance = current['balance'];
        final linked = current['linked'];
        if (savedName is String &&
            savedBalance is int &&
            createdAt is int &&
            currentName is String &&
            currentBalance is int &&
            linked is bool) {
          return LinkConflict(
            savedName: savedName,
            savedBalance: savedBalance,
            savedCreatedAt: createdAt,
            currentName: currentName,
            currentBalance: currentBalance,
            currentLinked: linked,
            ticket: ticket,
          );
        }
      }
    }
    throw const AccountException(AccountFailure.server, status: 409);
  }
}

/// Resposta de `POST /api/me/delete`.
class DeletionReceipt {
  const DeletionReceipt({required this.finished, this.backupUntil});

  /// `false`: `202 deleting`, termina quando as fichas saírem da mesa.
  final bool finished;

  /// Epoch ms UTC até quando as cópias de segurança podem guardar a conta.
  final int? backupUntil;
}

abstract interface class AccountApi {
  Future<StoreSession> storeSignIn({
    required StoreProvider provider,
    required String deviceId,
    required String platform,
    required String appVersion,
    required Map<String, Object> proof,
  });

  /// `null` quando a conta ficou salva; o conflito quando o perfil já é de outra conta.
  Future<LinkConflict?> link({
    required String access,
    required String refreshToken,
    required StoreProvider provider,
    required Map<String, Object> proof,
  });

  Future<AuthTokens> switchAccount({
    required String access,
    required String refreshToken,
    required String ticket,
  });

  Future<DeletionReceipt> deleteAccount({
    required String access,
    required String refreshToken,
  });

  Future<void> cancelDeletion(String access);
}

class HttpAccountApi implements AccountApi {
  HttpAccountApi(this._rest);

  final RestClient _rest;

  @override
  Future<StoreSession> storeSignIn({
    required StoreProvider provider,
    required String deviceId,
    required String platform,
    required String appVersion,
    required Map<String, Object> proof,
  }) async {
    final res = await _send(
      RestRequest(
        'POST',
        '/api/auth/store/${provider.path}',
        body: <String, Object>{
          'deviceId': deviceId,
          'platform': platform,
          'appVersion': appVersion,
          'proof': proof,
        },
      ),
    );
    if (!res.ok) throw _failure(res);
    final json = res.json;
    final created = json is Map<String, dynamic> ? json['created'] : null;
    return StoreSession(_tokens(res), created: created == true);
  }

  @override
  Future<LinkConflict?> link({
    required String access,
    required String refreshToken,
    required StoreProvider provider,
    required Map<String, Object> proof,
  }) async {
    final res = await _send(
      RestRequest(
        'POST',
        '/api/auth/link/${provider.path}',
        bearer: access,
        body: <String, Object>{
          'refreshToken': refreshToken,
          'proof': proof,
        },
      ),
    );
    if (res.ok) return null;
    if (res.status == 409 && res.errorCode == 'LINK_CONFLICT') {
      return LinkConflict.fromJson(res.json);
    }
    throw _failure(res);
  }

  @override
  Future<AuthTokens> switchAccount({
    required String access,
    required String refreshToken,
    required String ticket,
  }) async {
    final res = await _send(
      RestRequest(
        'POST',
        '/api/auth/switch',
        bearer: access,
        body: <String, String>{'ticket': ticket, 'refreshToken': refreshToken},
      ),
    );
    if (!res.ok) throw _failure(res);
    return _tokens(res);
  }

  @override
  Future<DeletionReceipt> deleteAccount({
    required String access,
    required String refreshToken,
  }) async {
    final res = await _send(
      RestRequest(
        'POST',
        '/api/me/delete',
        bearer: access,
        body: <String, String>{
          'refreshToken': refreshToken,
          'confirm': 'EXCLUIR',
        },
      ),
    );
    if (!res.ok) throw _failure(res);
    final json = res.json;
    if (json is Map<String, dynamic>) {
      final until = json['backupUntil'];
      final status = json['status'];
      if (status == 'deleted' || status == 'deleting') {
        return DeletionReceipt(
          finished: status == 'deleted',
          backupUntil: until is int ? until : null,
        );
      }
    }
    throw AccountException(AccountFailure.server, status: res.status);
  }

  @override
  Future<void> cancelDeletion(String access) async {
    final res = await _send(
      RestRequest('POST', '/api/me/delete/cancel', bearer: access),
    );
    if (!res.ok) throw _failure(res);
  }

  Future<RestResponse> _send(RestRequest request) async {
    try {
      return await _rest.send(request);
    } on RestNetworkException {
      throw const AccountException(AccountFailure.network);
    }
  }

  AuthTokens _tokens(RestResponse res) {
    try {
      return AuthTokens.fromJson(res.json);
    } on FormatException {
      throw AccountException(AccountFailure.server, status: res.status);
    }
  }

  static AccountException _failure(RestResponse res) {
    final code = res.errorCode;
    final failure = switch ((res.status, code)) {
      (401, 'INVALID_REFRESH') => AccountFailure.invalidRefresh,
      (401, 'INVALID_PROOF') || (401, 'PROOF_USED') =>
        AccountFailure.invalidProof,
      (401, 'INVALID_TICKET') => AccountFailure.invalidTicket,
      (401, _) => AccountFailure.accessRejected,
      (403, 'ACCOUNT_BANNED') => AccountFailure.banned,
      (409, 'ACCOUNT_DELETING') => AccountFailure.deleting,
      (409, 'ALREADY_LINKED') => AccountFailure.alreadyLinked,
      (409, 'SEATED') => AccountFailure.seated,
      (409, 'NOTHING_SCHEDULED') => AccountFailure.nothingScheduled,
      (429, 'GUEST_LIMIT') => AccountFailure.guestLimit,
      (429, _) => AccountFailure.rateLimited,
      (400, _) => AccountFailure.invalidRequest,
      (501, _) => AccountFailure.notImplemented,
      (503, _) => AccountFailure.unavailable,
      _ => AccountFailure.server,
    };
    return AccountException(failure, status: res.status);
  }
}
