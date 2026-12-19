/// REST dos anúncios Rewarded (`docs/03` §3.7, D-063, M4-T8): `POST /api/ads/session`.
///
/// O servidor decide se há vídeo disponível (não sentado, dia com slot, intervalo); o app só pede e
/// guarda o `nonce` que vai como `customData` do SSV (`docs/02` §3.4). O crédito não passa por aqui:
/// quem credita é o callback do Google no servidor (`GET /api/ads/admob/ssv`).
library;

import '../auth/authed_rest_client.dart';
import '../auth/rest_client.dart';

/// Por que o servidor recusou abrir a sessão.
enum AdRefusal {
  /// `409 SEATED`: o jogador está numa mesa.
  seated,

  /// `409 DAILY_LIMIT`: os vídeos do dia UTC acabaram.
  dailyLimit,

  /// `429 COOLDOWN`: intervalo mínimo entre vídeos.
  cooldown,

  /// `429 RATE_LIMITED`: pedidos demais.
  rateLimited,
}

sealed class AdSessionResult {
  const AdSessionResult();
}

/// Sessão aberta: o `nonce` sai como `customData` do SSV.
final class AdSessionOpen extends AdSessionResult {
  const AdSessionOpen({
    required this.nonce,
    required this.slot,
    required this.expiresAt,
  });

  final String nonce;

  /// Prévia do slot (anúncios do dia + 1); quem decide o slot é o servidor no crédito.
  final int slot;

  /// Epoch ms UTC.
  final int expiresAt;

  @override
  String toString() =>
      'AdSessionOpen(slot: $slot)'; // o nonce nunca vai para log
}

final class AdSessionRefused extends AdSessionResult {
  const AdSessionRefused(this.reason, {this.nextAvailableAt});

  final AdRefusal reason;

  /// Epoch ms UTC do servidor em que o próximo vídeo libera, quando ele manda.
  final int? nextAvailableAt;
}

final class AdSessionFailed extends AdSessionResult {
  const AdSessionFailed({required this.networkError});

  /// `true` se não houve resposta (sem rede); `false` se o servidor respondeu algo fora do contrato.
  final bool networkError;
}

class AdsApi {
  AdsApi(this._client);

  final AuthedRestClient _client;

  /// `POST /api/ads/session`.
  Future<AdSessionResult> openSession() async {
    final RestResponse res;
    try {
      res = await _client.send('POST', '/api/ads/session');
    } on RestNetworkException {
      return const AdSessionFailed(networkError: true);
    }
    if (res.ok) return _parseOpen(res.json);
    final refusal = switch ((res.status, res.errorCode)) {
      (409, 'SEATED') => AdRefusal.seated,
      (409, 'DAILY_LIMIT') => AdRefusal.dailyLimit,
      (429, 'COOLDOWN') => AdRefusal.cooldown,
      (429, 'RATE_LIMITED') => AdRefusal.rateLimited,
      _ => null,
    };
    if (refusal == null) return const AdSessionFailed(networkError: false);
    final body = res.json;
    final next = body is Map<String, dynamic> ? body['nextAvailableAt'] : null;
    return AdSessionRefused(
      refusal,
      nextAvailableAt: next is int ? next : null,
    );
  }

  static AdSessionResult _parseOpen(Object? json) {
    if (json is! Map<String, dynamic>) {
      return const AdSessionFailed(networkError: false);
    }
    final nonce = json['nonce'];
    final slot = json['slot'];
    final expiresAt = json['expiresAt'];
    if (nonce is! String ||
        nonce.isEmpty ||
        slot is! int ||
        expiresAt is! int) {
      return const AdSessionFailed(networkError: false);
    }
    return AdSessionOpen(nonce: nonce, slot: slot, expiresAt: expiresAt);
  }
}
