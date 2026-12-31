import 'dart:async';

import 'package:flutter/foundation.dart' show defaultTargetPlatform;
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';

import '../core/ads/rewarded_service.dart';
import '../core/age/age_controller.dart';
import '../core/age/age_gate.dart';
import '../core/auth/account_controller.dart';
import '../core/auth/auth_gate.dart';
import '../core/auth/authed_rest_client.dart';
import '../core/auth/auth_session.dart';
import '../core/lifecycle/lifecycle_host.dart';
import '../core/net/hub_client.dart';
import '../core/purchases/purchase_coordinator.dart';
import '../core/social/social_store.dart';
import '../features/lobby/lobby_flow.dart';
import '../features/table/fx/juice_settings.dart';
import '../features/tutorial/tutorial_store.dart';
import 'flavor.dart';

/// Orientacoes permitidas: somente retrato (docs/05 §4).
const List<DeviceOrientation> kAllowedOrientations = <DeviceOrientation>[
  DeviceOrientation.portraitUp,
];

class LimiarApp extends StatelessWidget {
  const LimiarApp({
    super.key,
    this.flavor = Flavor.dev,
    this.hub,
    this.auth,
    this.rest,
    this.rewarded,
    this.settings,
    this.account,
    this.purchases,
    this.age,
    this.tutorial,
    this.social,
  }) : assert(
         hub == null || age != null,
         'com servidor, o jogo só abre depois da checagem de idade',
       );

  final Flavor flavor;

  /// Cliente do hub já criado e iniciado. Sem ele (flavor sem servidor ou token), a tela inicial
  /// é só o nome do flavor.
  final HubClient? hub;

  /// Conta guest (M4-T4). Quando pede ação do jogador (sessão perdida, conta suspensa), o aviso
  /// cobre o app inteiro.
  final AuthSession? auth;

  /// REST autenticado e vídeo recompensado (M4): liga Loja, Perfil e Recompensas ao lobby.
  final AuthedRestClient? rest;
  final RewardedService? rewarded;

  /// Ajustes já carregados do aparelho; `null` deixa os ajustes só em memória.
  final JuiceSettingsStore? settings;

  /// Marca do "Como jogar" (M4-T52); `null` não o abre sozinho.
  final TutorialStore? tutorial;

  /// Vínculo, conflito e exclusão da conta (M4-T34).
  final AccountController? account;

  /// Compra de fichas (M4-T40).
  final PurchaseCoordinator? purchases;

  /// Idade na abertura (M4-T43, docs/05 §4.9): segura o app inteiro. Obrigatório com [hub].
  final AgeController? age;

  /// Nick e amizades (S1-T8).
  final SocialServices? social;

  @override
  Widget build(BuildContext context) {
    return WidgetsApp(
      title: 'Limiar',
      color: const Color(0xFF000000),
      debugShowCheckedModeBanner: false,
      pageRouteBuilder: <T>(RouteSettings settings, WidgetBuilder builder) {
        return PageRouteBuilder<T>(
          settings: settings,
          pageBuilder: (context, animation, secondaryAnimation) =>
              builder(context),
        );
      },
      // Por fora do Navigator: um sinal de menor atrasado desmonta também o que estiver aberto por cima.
      builder: age == null ? null : _withAge,
      home: hub != null
          ? _withAuth(LifecycleHost(hub: hub!, child: _lobby()))
          : ColoredBox(
              color: const Color(0xFF000000),
              child: Center(
                child: Text(
                  flavor == Flavor.prod ? 'Limiar' : 'Limiar (${flavor.name})',
                  textDirection: TextDirection.ltr,
                  style: const TextStyle(
                    color: Color(0xFFFFFFFF),
                    fontSize: 20,
                  ),
                ),
              ),
            ),
    );
  }

  /// Outra conta (troca pela loja, conta nova depois de um aviso) recria o lobby: saldo, loja,
  /// prêmios e itens equipados são da anterior.
  Widget _lobby() {
    Widget flow(Key? key) => LobbyFlow(
      key: key,
      hub: hub!,
      rest: rest,
      rewarded: rewarded,
      settings: settings,
      account: account,
      purchases: purchases,
      tutorial: tutorial,
      social: social,
    );
    final session = auth;
    if (session == null) return flow(null);
    return ListenableBuilder(
      listenable: session,
      builder: (context, _) => flow(ValueKey<int>(session.accountGeneration)),
    );
  }

  Widget _withAge(BuildContext context, Widget? child) => AgeGate(
    age: age!,
    isApple: defaultTargetPlatform == TargetPlatform.iOS,
    accountCode: auth?.storedAccountCode,
    accountChanges: auth,
    child: child!,
  );

  Widget _withAuth(Widget child) {
    final session = auth;
    if (session == null) return child;
    return AuthGate(
      account: account,
      session: session,
      // Conta nova depois do aviso: reconecta já, sem esperar o backoff do hub.
      onSessionRenewed: () => unawaited(hub!.reconnectNow()),
      child: child,
    );
  }
}
