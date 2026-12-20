/// Implementação do [RewardedAdGateway] sobre `google_mobile_ads` (M4-T8). Junto de
/// `consent_gateway.dart` (UMP, M4-T28), é um dos **dois** únicos arquivos do app que importam o
/// SDK, e só usa [RewardedAd]: nenhum banner, intersticial, rewarded interstitial,
/// app open ou nativo (escopo fechado da v1.0, `AGENTS.md` §4 regra 10; `tools/check_ads_formats.sh`
/// e `test/core/ads/ad_formats_test.dart` guardam isso).
library;

import 'dart:async';

import 'package:google_mobile_ads/google_mobile_ads.dart';

import 'rewarded_service.dart';

class AdMobRewardedGateway implements RewardedAdGateway {
  Future<void>? _init;

  /// Inicializa o SDK uma vez, na primeira necessidade (não na partida do app: quem nunca abre a
  /// tela de Recompensas não paga o custo nem fala com o Google).
  Future<void> _ensureInitialized() => _init ??= MobileAds.instance
          .initialize()
          .then<void>((_) {})
          .catchError((Object _) {
        _init = null; // tenta de novo no próximo vídeo
      });

  @override
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
    required bool personalized,
  }) async {
    // O consentimento (UMP) já liberou `canRequestAds` antes de chegar aqui (`RewardedService`).
    await _ensureInitialized();
    final loaded = Completer<({RewardedAd? ad, int? code})>();
    unawaited(
      RewardedAd.load(
        adUnitId: adUnitId,
        // Sem consentimento dado, o pedido é não personalizado (`05` §4.6, M4-T28).
        request: AdRequest(nonPersonalizedAds: !personalized),
        rewardedAdLoadCallback: RewardedAdLoadCallback(
          onAdLoaded: (ad) => loaded.complete((ad: ad, code: null)),
          onAdFailedToLoad: (error) {
            if (!loaded.isCompleted) {
              loaded.complete((ad: null, code: error.code));
            }
          },
        ),
      ).catchError((Object _) {
        if (!loaded.isCompleted) loaded.complete((ad: null, code: null));
      }),
    );
    final result = await loaded.future;
    final ad = result.ad;
    if (ad == null) return AdRunFailed(result.code);

    final done = Completer<AdRunResult>();
    var earned = false;
    ad.fullScreenContentCallback = FullScreenContentCallback<RewardedAd>(
      onAdDismissedFullScreenContent: (ad) {
        unawaited(ad.dispose());
        if (!done.isCompleted) {
          done.complete(
            earned ? const AdRunEarned() : const AdRunClosedEarly(),
          );
        }
      },
      onAdFailedToShowFullScreenContent: (ad, error) {
        unawaited(ad.dispose());
        if (!done.isCompleted) done.complete(AdRunFailed(error.code));
      },
    );
    try {
      // SSV: `user_id` = a conta (uuid interno) e `custom_data` = o nonce da sessão do servidor.
      await ad.setServerSideOptions(
        ServerSideVerificationOptions(userId: userId, customData: customData),
      );
      await ad.show(
        onUserEarnedReward: (AdWithoutView shown, RewardItem reward) {
          earned = true;
        },
      );
    } on Object {
      unawaited(ad.dispose());
      if (!done.isCompleted) done.complete(const AdRunFailed(null));
    }
    return done.future;
  }
}
