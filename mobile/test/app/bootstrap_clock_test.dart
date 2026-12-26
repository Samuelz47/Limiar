/// P-90: a ligação de `buildServices` entre hub, relógio do servidor e sessão, com os clientes HTTP e
/// WebSocket de verdade contra um servidor local. Nada sai da máquina: o `hubUri` é o local e o REST de
/// staging é desviado por [_ToLoopback] (que não serve para o hub: o `WebSocket` do `dart:io` usa um
/// `HttpClient` próprio, fora do `HttpOverrides`).
library;

import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/bootstrap.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/age/age_signal.dart';

import '../support/auth_fakes.dart';
import '../support/hub_fakes.dart';

class _ToLoopback extends HttpOverrides {
  _ToLoopback(this.port);

  final int port;

  @override
  HttpClient createHttpClient(SecurityContext? context) =>
      super.createHttpClient(context)
        ..findProxy = ((_) => 'DIRECT')
        ..connectionFactory = (_, __, ___) =>
            Socket.startConnect(InternetAddress.loopbackIPv4, port);
}

void main() {
  test(
    '401 no hub renova o access, e o relógio do hub decide a validade',
    () async {
      final now = DateTime.now().millisecondsSinceEpoch;
      final soon = now + const Duration(minutes: 30).inMilliseconds;
      final hubTokens = <String?>[];
      final refreshes = <Object?>[];
      final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
      addTearDown(() => server.close(force: true));
      server.listen((r) async {
        if (r.uri.path == '/api/auth/refresh') {
          final body = jsonDecode(await utf8.decodeStream(r)) as Map;
          refreshes.add(body['refreshToken']);
          r.response.write(
            jsonEncode(
              fakeTokens(refreshes.length + 1, expiresAt: soon).toJson(),
            ),
          );
          await r.response.close();
          return;
        }
        hubTokens.add(r.headers.value('authorization'));
        if (hubTokens.length == 1) {
          r.response.statusCode = 401;
          await r.response.close();
          return;
        }
        final socket = await WebSocketTransformer.upgrade(r);
        var greeted = false;
        socket.listen((_) {
          if (greeted) return;
          greeted = true;
          // O servidor está 1 h à frente do aparelho: o par de 30 min já venceu para ele.
          final event = eventFrame(
            1,
            serverTime: now + const Duration(hours: 1).inMilliseconds,
          );
          socket
            ..add('{}\u001e')
            ..add(
              '${jsonEncode(<String, Object?>{
                'type': 1,
                'target': 'Event',
                'arguments': <Object?>[event],
              })}\u001e',
            );
        });
      });

      HttpOverrides.global = _ToLoopback(server.port);
      addTearDown(() => HttpOverrides.global = null);
      final services = buildServices(
        Flavor.staging,
        store: MemoryTokenStore(tokens: fakeTokens(1, expiresAt: soon)),
        platform: 'android',
        ageSource: const FixedAgeSignalSource(AgeSignal.none),
        hubUri: Uri.parse('http://127.0.0.1:${server.port}/hubs/table?pv=1'),
      );
      final hub = services.hub!;
      addTearDown(hub.dispose);

      services.age!.start(); // libera e inicia o hub
      for (var i = 0; i < 400 && !hub.clock.isSynced; i++) {
        await Future<void>.delayed(const Duration(milliseconds: 5));
      }
      expect(hubTokens, <String>['Bearer access-1', 'Bearer access-2']);
      expect(refreshes, <String>['refresh-1']);

      expect(hub.clock.isSynced, isTrue);
      expect(await services.auth!.accessToken(), 'access-3');
      expect(refreshes, <String>['refresh-1', 'refresh-2']);
    },
  );
}
