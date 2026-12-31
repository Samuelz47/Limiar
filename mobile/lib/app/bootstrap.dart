/// Monta o que o app precisa para falar com o servidor, conforme o flavor (M4-T4).
///
/// - `dev` com `ACCESS_TOKEN`: token de tester fixo, **sem** conta guest (só desenvolvimento, P-27).
/// - qualquer flavor com servidor e sem token fixo: conta guest criada em silêncio ([AuthSession]).
/// - sem servidor: nada (o app mostra só o nome do flavor).
library;

import 'dart:async';
import 'dart:io' show Platform;

import 'package:flutter/foundation.dart' show visibleForTesting;

import '../contracts/protocol.dart' show kProtocolVersion;
import '../core/ads/rewarded_factory.dart';
import '../core/ads/rewarded_service.dart';
import '../core/age/age_controller.dart';
import '../core/age/age_signal.dart';
import '../core/auth/account_api.dart';
import '../core/auth/account_controller.dart';
import '../core/auth/auth_api.dart';
import '../core/auth/authed_rest_client.dart';
import '../core/auth/auth_session.dart';
import '../core/auth/rest_client.dart';
import '../core/auth/store_platform.dart';
import '../core/auth/token_store.dart';
import '../core/net/hub_client.dart';
import '../core/net/hub_transport.dart';
import '../core/purchases/age_purchase_gate.dart';
import '../core/purchases/billing_gateway.dart';
import '../core/purchases/in_app_purchase_gateway.dart';
import '../core/purchases/pending_reminders.dart';
import '../core/purchases/purchase_api.dart';
import '../core/purchases/purchase_coordinator.dart';
import '../core/social/social_invites.dart';
import '../core/social/social_store.dart';
import '../core/time/server_clock.dart';
import 'flavor.dart';

/// Versão que o app informa no cadastro guest (`03` §3.7: 1–32 caracteres `[0-9A-Za-z.+-]`).
/// Acompanha o `version:` do `pubspec.yaml` (um teste confere); o release pode sobrescrever com
/// `--dart-define=APP_VERSION=`.
const String kAppVersion = String.fromEnvironment(
  'APP_VERSION',
  defaultValue: '0.1.1+3',
);

/// Site do jogo, dono do link de amizade (`03` §3.10.3). Um só para todos os ambientes.
const String kSiteHost = 'limiar.mastsoft.tech';

class AppServices {
  const AppServices({
    this.hub,
    this.auth,
    this.rest,
    this.rewarded,
    this.account,
    this.purchases,
    this.age,
    this.social,
  });

  final HubClient? hub;

  /// `null` com token fixo de `dev` ou sem servidor.
  final AuthSession? auth;

  /// REST autenticado (loja, perfil, recompensas, `/api/wallet`, `/api/rooms`). `null` sem conta
  /// guest: com token fixo de `dev` o app usa só o hub, e o lobby segue com a lista local de salas.
  final AuthedRestClient? rest;

  /// Vídeo recompensado (M4-T8); `null` quando não há conta guest.
  final RewardedService? rewarded;

  /// Vínculo, conflito e exclusão (M4-T34); `null` quando não há conta guest.
  final AccountController? account;

  /// Compra de fichas (M4-T40); `null` quando não há conta guest. A liberação de idade é a de
  /// [age].
  final PurchaseCoordinator? purchases;

  /// Idade na abertura (M4-T43): é ela que inicia o [hub]. `null` só sem servidor.
  final AgeController? age;

  /// Nick e amizades (S1-T8); `null` quando não há conta guest. Quem diz se o recurso existe é o
  /// servidor, no `/api/me`.
  final SocialServices? social;
}

AppServices buildServices(
  Flavor flavor, {
  String? fixedAccessToken,
  TokenStore? store,
  String? platform,
  StorePlatform? storePlatform,
  AgeSignalSource? ageSource,
  @visibleForTesting BillingGateway Function()? billingGateway,
  @visibleForTesting Uri? hubUri,
}) {
  final uri = hubUri ?? flavor.hubUri(kProtocolVersion);
  if (uri == null) return const AppServices();

  // O hub alimenta este relógio e a sessão o usa para saber quando o access vence (P-90).
  final clock = ServerClock();
  final fixed = fixedAccessToken ?? flavor.accessToken;
  final AuthSession? auth;
  final AccessTokenSource tokens;
  AuthedRestClient? rest;
  RewardedService? rewarded;
  AccountController? account;
  PurchaseCoordinator? purchases;
  SocialServices? social;
  HubClient? hubClient;
  // Idade antes de tudo (`docs/05` §4.9): o hub só começa com a liberação, e o sinal de menor que chega
  // atrasado o para (`stop`, para poder voltar). O HubClient reconecta sozinho e pede o token a cada
  // tentativa: é aí que a conta nasce no 1º acesso.
  final fake = flavor.ageSignalFake;
  final age = AgeController(
    source:
        ageSource ??
        (fake != null
            ? FixedAgeSignalSource(AgeSignal.parse(fake))
            : const ChannelAgeSignalSource()),
    onEnter: () => unawaited(hubClient?.start()),
    onBlock: () => unawaited(hubClient?.stop()),
  );
  bool isOpen() => age.entered;
  if (fixed != null) {
    auth = null;
    tokens = () async =>
        isOpen() ? fixed : throw const SessionLockedException();
  } else {
    final http = IoRestClient(baseUrl: Uri.parse(flavor.serverUrl));
    final os = platform ?? (Platform.isIOS ? 'ios' : 'android');
    final shop =
        storePlatform ??
        ChannelStorePlatform(
          os == 'ios' ? StoreProvider.apple : StoreProvider.google,
        );
    final accountApi = HttpAccountApi(http);
    final session = AuthSession(
      api: HttpAuthApi(http),
      store: store ?? SecureTokenStore(),
      platform: os,
      appVersion: kAppVersion,
      clock: clock,
      storePlatform: shop,
      accountApi: accountApi,
      isOpen: isOpen,
    );
    auth = session;
    tokens = session.accessToken;
    rest = AuthedRestClient(rest: http, session: session);
    social = SocialServices(
      session: session,
      age: age,
      rest: http,
      links: FriendInviteLinks(kSiteHost),
    );
    final billingStore = os == 'ios'
        ? PurchaseStoreKind.apple
        : PurchaseStoreKind.google;
    final chips = purchases = PurchaseCoordinator(
      api: PurchaseApi(rest),
      store: billingStore,
      billing:
          billingGateway ?? () => InAppPurchaseGateway.forDevice(billingStore),
      // só com sessão pronta: a retomada nunca cria conta
      accountId: () =>
          session.status == AuthStatus.signedIn ? session.userId : null,
      session: session,
      // lembrete do pagamento pendente da Apple (`05` §4.10.6): no cofre, apagado com a conta
      readReminders: () => session.readNote(kPendingPurchasesNote),
      writeReminders: (value) =>
          session.writeNote(kPendingPurchasesNote, value),
      accountDeleted: () => session.status == AuthStatus.deleted,
      // sem sinal de 18 ou mais nesta abertura, nada é aberto (`docs/02` §8.3)
      ageGate: AgePurchaseGate(age),
    );
    account = AccountController(
      session: session,
      api: accountApi,
      store: shop,
      onAccountChanged: () => unawaited(hubClient?.reconnectNow()),
      hasUndeliveredPurchase: chips.hasUndelivered,
      purchaseOpening: chips.opening,
    );
    rewarded = createRewardedService(
      client: rest,
      session: session,
      isOpen: isOpen,
    );
  }

  final hub = hubClient = HubClient(
    transport: SignalRTransport(
      hubUri: uri,
      accessToken: tokens,
      onUnauthorized: auth?.rejectAccess,
    ),
    clock: clock,
  );
  return AppServices(
    hub: hub,
    auth: auth,
    rest: rest,
    rewarded: rewarded,
    account: account,
    purchases: purchases,
    age: age,
    social: social,
  );
}
