import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';

import '../core/auth/auth_gate.dart';
import '../core/auth/auth_session.dart';
import '../core/lifecycle/lifecycle_host.dart';
import '../core/net/hub_client.dart';
import '../features/lobby/lobby_flow.dart';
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
  });

  final Flavor flavor;

  /// Cliente do hub já criado e iniciado. Sem ele (flavor sem servidor ou token), a tela inicial
  /// é só o nome do flavor.
  final HubClient? hub;

  /// Conta guest (M4-T4). Quando pede ação do jogador (sessão perdida, conta suspensa), o aviso
  /// cobre o app inteiro.
  final AuthSession? auth;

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
      home: hub != null
          ? _withAuth(LifecycleHost(hub: hub!, child: LobbyFlow(hub: hub!)))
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

  Widget _withAuth(Widget child) {
    final session = auth;
    if (session == null) return child;
    return AuthGate(
      session: session,
      // Conta nova depois do aviso: reconecta já, sem esperar o backoff do hub.
      onSessionRenewed: () => unawaited(hub!.reconnectNow()),
      child: child,
    );
  }
}
