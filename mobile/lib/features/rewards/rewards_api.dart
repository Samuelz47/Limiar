/// REST de recompensas (`docs/03` §3.7, M4-T5): `GET /api/rewards/status` e
/// `POST /api/rewards/daily-login/claim`, pelo cliente autenticado da M4-T4.
///
/// O cliente só lê o que o servidor devolveu: valor, dia da sequência e saldo nunca são calculados
/// aqui (`AGENTS.md` §4, regra 1).
library;

import '../../core/auth/authed_rest_client.dart';
import '../../core/auth/rest_client.dart';

/// Estado do login diário no servidor.
class DailyLoginStatus {
  const DailyLoginStatus({
    required this.claimedToday,
    required this.streakDay,
    required this.nextAmount,
  });

  final bool claimedToday;

  /// Dia do resgate de hoje se [claimedToday]; senão, o dia que o próximo resgate vale (1…7).
  final int streakDay;

  /// O que o próximo resgate paga.
  final int nextAmount;
}

/// Vídeos recompensados do dia (o botão só ganha ação na M4-T7/T8).
class AdsStatus {
  const AdsStatus({
    required this.usedToday,
    required this.max,
    required this.amount,
    this.nextAvailableAt,
  });

  final int usedToday;
  final int max;
  final int amount;

  /// Epoch ms UTC do servidor, ou `null`.
  final int? nextAvailableAt;
}

class RewardsStatus {
  const RewardsStatus({
    required this.dailyLogin,
    required this.ads,
    required this.nextResetEpochMs,
    required this.balance,
  });

  final DailyLoginStatus dailyLogin;
  final AdsStatus ads;

  /// `nextResetUtc` em epoch ms UTC.
  final int nextResetEpochMs;
  final int balance;
}

class ClaimResult {
  const ClaimResult({
    required this.amount,
    required this.streakDay,
    required this.balance,
  });

  final int amount;
  final int streakDay;

  /// Saldo depois do resgate, **como o servidor devolveu**.
  final int balance;
}

/// Resposta fora do formato do contrato.
class RewardsFormatException implements Exception {
  const RewardsFormatException(this.what);
  final String what;
  @override
  String toString() => 'RewardsFormatException($what)';
}

/// Resultado de um resgate: ok, já resgatado hoje (`409 ALREADY_CLAIMED`) ou falha.
sealed class ClaimOutcome {
  const ClaimOutcome();
}

final class ClaimOk extends ClaimOutcome {
  const ClaimOk(this.result);
  final ClaimResult result;
}

final class ClaimAlready extends ClaimOutcome {
  const ClaimAlready();
}

final class ClaimFailed extends ClaimOutcome {
  const ClaimFailed(this.networkError);

  /// `true` se não houve resposta (sem rede); `false` se o servidor recusou.
  final bool networkError;
}

class RewardsApi {
  RewardsApi(this._client);

  final AuthedRestClient _client;

  /// `GET /api/rewards/status`. Erros de rede sobem como [RestNetworkException]; status ≠ 2xx e
  /// corpo fora do contrato sobem como [RewardsFormatException].
  Future<RewardsStatus> status() async {
    final res = await _client.send('GET', '/api/rewards/status');
    if (!res.ok) throw RewardsFormatException('status ${res.status}');
    return parseStatus(res.json);
  }

  /// `POST /api/rewards/daily-login/claim`.
  Future<ClaimOutcome> claim() async {
    final RestResponse res;
    try {
      res = await _client.send('POST', '/api/rewards/daily-login/claim');
    } on RestNetworkException {
      return const ClaimFailed(true);
    }
    if (res.status == 409 && res.errorCode == 'ALREADY_CLAIMED') {
      return const ClaimAlready();
    }
    if (!res.ok) return const ClaimFailed(false);
    try {
      final j = _map(res.json, 'claim');
      return ClaimOk(
        ClaimResult(
          amount: _int(j, 'amount'),
          streakDay: _int(j, 'streakDay'),
          balance: _int(j, 'balance'),
        ),
      );
    } on RewardsFormatException {
      return const ClaimFailed(false);
    }
  }

  static RewardsStatus parseStatus(Object? json) {
    final j = _map(json, 'status');
    final d = _map(j['dailyLogin'], 'dailyLogin');
    final a = _map(j['ads'], 'ads');
    final reset = j['nextResetUtc'];
    final parsed = reset is String ? DateTime.tryParse(reset) : null;
    if (parsed == null) throw const RewardsFormatException('nextResetUtc');
    final next = a['nextAvailableAt'];
    return RewardsStatus(
      dailyLogin: DailyLoginStatus(
        claimedToday: d['claimedToday'] is bool
            ? d['claimedToday'] as bool
            : throw const RewardsFormatException('claimedToday'),
        streakDay: _int(d, 'streakDay'),
        nextAmount: _int(d, 'nextAmount'),
      ),
      ads: AdsStatus(
        usedToday: _int(a, 'usedToday'),
        max: _int(a, 'max'),
        amount: _int(a, 'amount'),
        nextAvailableAt: next is int ? next : null,
      ),
      nextResetEpochMs: parsed.toUtc().millisecondsSinceEpoch,
      balance: _int(j, 'balance'),
    );
  }

  static Map<String, dynamic> _map(Object? v, String what) =>
      v is Map<String, dynamic> ? v : throw RewardsFormatException(what);

  static int _int(Map<String, dynamic> m, String key) {
    final v = m[key];
    return v is int ? v : throw RewardsFormatException(key);
  }
}
