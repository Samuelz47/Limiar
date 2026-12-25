/// Vídeo recompensado (docs/02 §3.3–3.4, docs/04 A4/A5, M4-T8): abre a sessão no servidor, carrega e
/// mostra o anúncio com SSV (`userId`, `customData = nonce`) e devolve **o que aconteceu com o
/// anúncio**.
///
/// **O cliente nunca credita** (`AGENTS.md` §4, regra 1): "o usuário ganhou a recompensa" é só o
/// gatilho para consultar o servidor. Quem credita é o callback assinado do Google
/// (`GET /api/ads/admob/ssv`); o saldo só muda quando `GET /api/rewards/status` o devolve (MOB-06).
/// Este serviço não conhece saldo, valor nem slot.
library;

import 'ads_api.dart';
import 'consent.dart';

/// O resultado de carregar e mostrar um anúncio (a parte que fala com o SDK).
sealed class AdRunResult {
  const AdRunResult();
}

/// O usuário viu até o fim (`onUserEarnedReward`) e fechou o anúncio.
final class AdRunEarned extends AdRunResult {
  const AdRunEarned();
}

/// O anúncio foi fechado antes de a recompensa ser concedida.
final class AdRunClosedEarly extends AdRunResult {
  const AdRunClosedEarly();
}

/// Sem anúncio para mostrar (sem preenchimento, sem rede no SDK) ou falha ao exibir.
final class AdRunFailed extends AdRunResult {
  const AdRunFailed(this.code);

  /// Código do SDK, só para diagnóstico.
  final int? code;
}

/// Fronteira com o SDK do AdMob. A única implementação de produção é a do `admob_gateway.dart`
/// (o único arquivo do app que importa `google_mobile_ads`); os testes usam um falso.
abstract interface class RewardedAdGateway {
  /// Carrega o bloco [adUnitId], liga o SSV (`userId`, `customData`) e mostra o anúncio. Completa
  /// quando o anúncio **fecha** (ou falha), nunca antes.
  ///
  /// [personalized] não tem valor padrão de propósito: é `true` só com consentimento dado
  /// ([AdConsentState.personalized]); `false` vira `AdRequest(nonPersonalizedAds: true)` (`05` §4.6).
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
    required bool personalized,
  });
}

/// Por que o vídeo não pôde começar.
enum RewardedBlock {
  /// Sem conta/sessão (não há `userId` para o SSV).
  notSignedIn,

  /// Sem ID de bloco para este build (prod sem `--dart-define` de ID real).
  noAdUnit,

  /// O SDK não trouxe anúncio (sem preenchimento ou falha ao exibir).
  noAd,

  /// O jogador não respondeu ao aviso de privacidade (UMP) e o Google não liberou o pedido de
  /// anúncio (`canRequestAds` falso). Nenhum anúncio é pedido e nenhuma sessão é aberta (M4-T28).
  consentRequired,
}

sealed class RewardedOutcome {
  const RewardedOutcome();
}

/// O anúncio foi até o fim. **Não é crédito**: é o momento de consultar o servidor.
final class RewardedCompleted extends RewardedOutcome {
  const RewardedCompleted();
}

/// O usuário fechou antes da recompensa; nada a esperar do servidor.
final class RewardedAbandoned extends RewardedOutcome {
  const RewardedAbandoned();
}

/// O servidor recusou abrir a sessão.
final class RewardedRefused extends RewardedOutcome {
  const RewardedRefused(this.reason, {this.nextAvailableAt});

  final AdRefusal reason;

  /// Epoch ms UTC do servidor em que libera o próximo vídeo, se ele mandou.
  final int? nextAvailableAt;
}

final class RewardedUnavailable extends RewardedOutcome {
  const RewardedUnavailable(this.block);

  final RewardedBlock block;
}

/// Falha do pedido ao servidor: [networkError] = sem resposta.
final class RewardedFailed extends RewardedOutcome {
  const RewardedFailed({required this.networkError});

  final bool networkError;
}

/// Já há um vídeo em andamento.
final class RewardedBusy extends RewardedOutcome {
  const RewardedBusy();
}

class RewardedService {
  RewardedService({
    required AdsApi api,
    required RewardedAdGateway gateway,
    required AdConsentGateway consent,
    required Future<String?> Function() userId,
    required String? Function() adUnitId,
    bool Function()? isOpen,
  })  : _api = api,
        _gateway = gateway,
        _consent = consent,
        _userId = userId,
        _adUnitId = adUnitId,
        _isOpen = isOpen ?? _alwaysOpen;

  static bool _alwaysOpen() => true;

  final AdsApi _api;
  final RewardedAdGateway _gateway;
  final AdConsentGateway _consent;
  final Future<String?> Function() _userId;
  final String? Function() _adUnitId;

  /// Trava da idade (`docs/05` §4.9.1): conferida antes do consentimento, da sessão e do anúncio.
  final bool Function() _isOpen;

  bool _running = false;

  /// Um vídeo em andamento (sessão aberta, anúncio carregando ou na tela).
  bool get isRunning => _running;

  /// O Perfil mostra `Privacidade dos anúncios` só quando for `true` (`05` §4.6). Sem bloco de
  /// anúncio (a mesma guarda do [watch]), o UMP nem é chamado: não há o que consentir (P-249).
  Future<bool> privacyOptionsRequired() async {
    if (!_isOpen() || _adUnitId() == null) return false;
    return _consent.privacyOptionsRequired();
  }

  /// Abre o formulário de opções de privacidade do UMP.
  Future<void> showPrivacyOptions() async {
    if (_isOpen()) await _consent.showPrivacyOptions();
  }

  /// O fluxo de consentimento. Falha fechada: se o gateway lançar, não há anúncio.
  Future<AdConsentState> _gatherConsent() async {
    try {
      return await _consent.gather();
    } on Object {
      return AdConsentState.denied;
    }
  }

  /// Ordem (`docs/05` §4.6, `docs/02` §3.4): conta → ID do bloco → **consentimento (UMP)** → o
  /// servidor confere (sentado, limite do dia, intervalo) → só então o anúncio é carregado, para não
  /// gastar um anúncio que o servidor não vai creditar. O consentimento vem antes da sessão para não
  /// deixar um nonce aberto no servidor por um anúncio que não vai carregar; nada fala com o SDK de
  /// anúncios antes de `canRequestAds`.
  Future<RewardedOutcome> watch() async {
    const locked = RewardedUnavailable(RewardedBlock.notSignedIn);
    if (_running) return const RewardedBusy();
    _running = true;
    try {
      final userId = await _userId();
      if (userId == null || userId.isEmpty) {
        return const RewardedUnavailable(RewardedBlock.notSignedIn);
      }
      final adUnit = _adUnitId();
      if (adUnit == null) {
        return const RewardedUnavailable(RewardedBlock.noAdUnit);
      }
      if (!_isOpen()) return locked;
      final consent = await _gatherConsent();
      if (!consent.canRequestAds) {
        return const RewardedUnavailable(RewardedBlock.consentRequired);
      }
      if (!_isOpen()) return locked;
      final session = await _api.openSession();
      switch (session) {
        case AdSessionRefused(:final reason, :final nextAvailableAt):
          return RewardedRefused(reason, nextAvailableAt: nextAvailableAt);
        case AdSessionFailed(:final networkError):
          return RewardedFailed(networkError: networkError);
        case AdSessionOpen(:final nonce):
          if (!_isOpen()) return locked;
          final run = await _gateway.loadAndShow(
            adUnitId: adUnit,
            userId: userId,
            customData: nonce,
            personalized: consent.personalized,
          );
          return switch (run) {
            AdRunEarned() => const RewardedCompleted(),
            AdRunClosedEarly() => const RewardedAbandoned(),
            AdRunFailed() => const RewardedUnavailable(RewardedBlock.noAd),
          };
      }
    } finally {
      _running = false;
    }
  }
}
