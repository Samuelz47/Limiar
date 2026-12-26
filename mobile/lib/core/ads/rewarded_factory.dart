/// Monta o [RewardedService] de produção (M4-T8): API autenticada, gateway do AdMob, `userId` da
/// conta guest (`users.id`, o `user_id` que o Google devolve no SSV) e o ID do bloco por flavor.
///
/// A tela de Recompensas ainda não está ligada ao app (P-121); quem a ligar entrega o resultado
/// disto ao `RewardsController(rewarded: ...)`.
library;

import 'dart:io' show Platform;

import '../../app/flavor.dart';
import '../auth/auth_session.dart';
import '../auth/authed_rest_client.dart';
import 'ad_units.dart';
import 'admob_gateway.dart';
import 'ads_api.dart';
import 'consent.dart';
import 'consent_gateway.dart';
import 'rewarded_service.dart';

RewardedService createRewardedService({
  required AuthedRestClient client,
  required AuthSession session,
  Flavor? flavor,
  bool? isIos,
  RewardedAdGateway? gateway,
  AdConsentGateway? consent,
  bool Function()? isOpen,
}) {
  final f = flavor ?? Flavor.current;
  final ios = isIos ?? Platform.isIOS;
  return RewardedService(
    api: AdsApi(client),
    gateway:
        gateway ??
        AdMobRewardedGateway(
          maxAdContentRating: maxAdContentRatingFor(isIos: ios),
          testDeviceIds: admobTestDeviceIds(flavor: f, isIos: ios),
          isOpen: isOpen,
        ),
    consent: consent ?? UmpConsentGateway(flavor: f, isOpen: isOpen),
    // `userId` só existe depois que os tokens foram lidos do armazenamento: pedir o access os carrega
    // (e renova ou cria a conta, como qualquer chamada REST).
    userId: () async {
      try {
        await session.accessToken();
      } on Object {
        return null;
      }
      return session.userId;
    },
    adUnitId: () => rewardedAdUnitId(flavor: f, isIos: ios),
    isOpen: isOpen,
  );
}
