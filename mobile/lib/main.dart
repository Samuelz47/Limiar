import 'package:flutter/widgets.dart';
import 'package:flutter/services.dart';

import 'app/flavor.dart';
import 'app/limiar_app.dart';
import 'contracts/protocol.dart' show kProtocolVersion;
import 'core/net/hub_client.dart';
import 'core/net/hub_transport.dart';
import 'core/time/server_clock.dart';

/// Cria e inicia o cliente do hub quando o flavor tem servidor e token de tester (D-038);
/// `null` caso contrário (o app mostra só o nome do flavor).
HubClient? _startHub(Flavor flavor) {
  final uri = flavor.hubUri(kProtocolVersion);
  final token = flavor.accessToken;
  if (uri == null || token == null) return null;
  final hub = HubClient(
    transport: SignalRTransport(hubUri: uri, accessToken: () async => token),
    clock: ServerClock(),
  );
  hub.start(); // o HubClient reconecta sozinho; o lobby mostra o erro se um comando falhar
  return hub;
}

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await SystemChrome.setPreferredOrientations(kAllowedOrientations);
  runApp(LimiarApp(flavor: Flavor.current, hub: _startHub(Flavor.current)));
}
