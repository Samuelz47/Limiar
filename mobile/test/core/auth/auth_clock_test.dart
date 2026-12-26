/// P-90: o access JWT com o relógio do aparelho errado, ponta a ponta no cliente.
///
/// `AuthSession` + `HubClient` + `SignalRTransport` de verdade contra um servidor HTTP/WebSocket local
/// que recusa com `401` o JWT vencido **no relógio dele**, fecha a conexão no `exp` (D-053) e conta
/// cada refresh. O tempo é simulado: o teste anda com o relógio do servidor e com os dois do aparelho.
library;

import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/auth_tokens.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/net/hub_transport.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/auth_fakes.dart';

const Duration _ttl = Duration(minutes: 15);

/// Os três relógios: o do servidor (a verdade), o de parede do aparelho e o monotônico do aparelho.
class _Time {
  int server = DateTime.utc(2026, 12, 23, 12).millisecondsSinceEpoch;
  Duration skew = Duration.zero;
  int mono = 5000;

  int get wall => server + skew.inMilliseconds;

  void advance(Duration d) {
    server += d.inMilliseconds;
    mono += d.inMilliseconds;
  }

  /// Aparelho suspenso: o relógio monotônico para.
  void suspend(Duration d) => server += d.inMilliseconds;
}

/// `/api/auth/*`, uma rota REST autenticada e o hub, no relógio do servidor.
class _Server implements AuthApi, RestClient {
  _Server(this.time);

  final _Time time;
  final Map<String, int> _expiry = <String, int>{};
  final Set<String> _spent = <String>{};
  final List<WebSocket> _sockets = <WebSocket>[];
  late final HttpServer _http;
  int _n = 0;

  int refreshes = 0;
  int guests = 0;
  int hubAttempts = 0;
  int hub401 = 0;

  /// Responde isto ao handshake do hub, em vez de conferir o JWT (503 = drain).
  int? hubStatus;

  /// O servidor recusa qualquer JWT (chave trocada, p.ex.).
  bool rejectAll = false;

  Uri get hubUri => Uri.parse('http://127.0.0.1:${_http.port}/hubs/table?pv=1');

  Future<void> open() async {
    _http = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    _http.listen((r) => unawaited(_onHub(r)));
  }

  Future<void> close() async {
    dropAll();
    await _http.close(force: true);
  }

  AuthTokens issue() {
    final n = ++_n;
    final exp = time.server + _ttl.inMilliseconds;
    _expiry['access-$n'] = exp;
    return fakeTokens(n, expiresAt: exp);
  }

  bool _valid(String? access) =>
      !rejectAll && time.server < (_expiry[access] ?? 0);

  @override
  Future<AuthTokens> createGuest({
    required String deviceId,
    required String platform,
    required String appVersion,
  }) async {
    guests++;
    return issue();
  }

  @override
  Future<AuthTokens> refresh(String refreshToken) async {
    refreshes++;
    if (!_spent.add(refreshToken)) {
      throw const AuthException(AuthFailure.invalidRefresh, status: 401);
    }
    return issue();
  }

  @override
  Future<RestResponse> send(RestRequest request) async =>
      RestResponse(_valid(request.bearer) ? 200 : 401, null);

  Future<void> _onHub(HttpRequest request) async {
    hubAttempts++;
    final auth = request.headers.value(HttpHeaders.authorizationHeader);
    final status =
        hubStatus ?? (_valid(auth?.replaceFirst('Bearer ', '')) ? null : 401);
    if (status != null) {
      if (status == 401) hub401++;
      request.response.statusCode = status;
      await request.response.close();
      return;
    }
    final socket = await WebSocketTransformer.upgrade(request);
    _sockets.add(socket);
    var greeted = false;
    socket.listen((data) {
      for (final part in (data as String).split('\u001e')) {
        if (part.isEmpty) continue;
        if (!greeted) {
          greeted = true;
          socket.add('{}\u001e');
          continue;
        }
        final m = jsonDecode(part) as Map<String, dynamic>;
        if (m['type'] != 1) continue;
        socket.add(
          '${jsonEncode(<String, Object?>{
            'type': 3,
            'invocationId': m['invocationId'],
            'result': <String, Object?>{
              'ok': true,
              'commandId': '00000000-0000-0000-0000-000000000000',
              'payload': <String, Object?>{'serverTime': time.server},
              'error': null,
            },
          })}\u001e',
        );
      }
    });
  }

  /// O servidor fecha as conexões abertas (no `exp`, D-053).
  void dropAll() {
    for (final s in _sockets) {
      unawaited(s.close());
    }
    _sockets.clear();
  }
}

void main() {
  late _Time time;
  late _Server server;
  late ServerClock clock;
  late MemoryTokenStore store;
  late AuthSession session;
  late HubClient hub;
  late AuthedRestClient rest;

  void openApp() {
    clock = ServerClock(localNow: () => time.mono, wallNow: () => time.wall);
    session = AuthSession(
      api: server,
      store: store,
      platform: 'android',
      appVersion: '1',
      clock: clock,
      now: () => DateTime.fromMillisecondsSinceEpoch(time.wall),
    );
    hub = HubClient(
      transport: SignalRTransport(
        hubUri: server.hubUri,
        accessToken: session.accessToken,
        onUnauthorized: session.rejectAccess,
      ),
      clock: clock,
      backoff: const <Duration>[Duration.zero, Duration(milliseconds: 20)],
    );
    rest = AuthedRestClient(rest: server, session: session);
  }

  Future<void> until(bool Function() done, String what) async {
    final watch = Stopwatch()..start();
    while (!done()) {
      if (watch.elapsed > const Duration(seconds: 5)) fail('não houve: $what');
      await Future<void>.delayed(const Duration(milliseconds: 5));
    }
  }

  /// Conectado e com a rajada de `SyncClock` completa.
  Future<void> connected() => until(
    () =>
        hub.status == HubStatus.connected && clock.sampleCount == kClockSamples,
    'conexão do hub',
  );

  Future<void> dropAndReconnect() async {
    final seen = clock.samplesSeen;
    server.dropAll();
    await until(
      () =>
          hub.status == HubStatus.connected &&
          clock.samplesSeen >= seen + kClockSamples,
      'reconexão do hub',
    );
  }

  setUp(() async {
    time = _Time();
    server = _Server(time);
    await server.open();
    store = MemoryTokenStore(tokens: server.issue());
    openApp();
  });

  tearDown(() async {
    await hub.dispose();
    await server.close();
  });

  for (final (name, skew) in <(String, Duration)>[
    ('certo', Duration.zero),
    ('atrasado 40 min', const Duration(minutes: -40)),
    ('adiantado 40 min', const Duration(minutes: 40)),
    ('adiantado 13 min', const Duration(minutes: 13)),
  ]) {
    group('relógio $name', () {
      setUp(() => time.skew = skew);

      test(
        'abertura a frio com o par vencido: conecta com 1 refresh',
        () async {
          time.advance(const Duration(minutes: 30));
          await hub.start();
          await connected();
          expect(server.refreshes, 1);
          expect(server.hub401, skew.isNegative ? 1 : 0);
          expect(session.status, AuthStatus.signedIn);
        },
      );

      test('abertura a frio com o par válido: no máximo 1 refresh', () async {
        await hub.start();
        await connected();
        expect(server.refreshes, skew >= _ttl ? 1 : 0);
        expect(server.hub401, 0);
      });

      test('primeiro acesso: conta criada, nenhum refresh', () async {
        store.tokens = null;
        await hub.start();
        await connected();
        for (var i = 0; i < 10; i++) {
          expect((await rest.send('GET', '/api/wallet')).status, 200);
        }
        expect(server.guests, 1);
        expect(server.refreshes, 0);
      });

      test(
        'app aberto: 1 h de uso renova a cada ~14 min, sem 401 no hub',
        () async {
          await hub.start();
          await connected();
          final before = server.refreshes;
          for (var minute = 0; minute < 60; minute++) {
            time.advance(const Duration(minutes: 1));
            expect((await rest.send('GET', '/api/wallet')).status, 200);
          }
          expect(server.refreshes - before, inInclusiveRange(4, 5));
          expect(server.hub401, 0);
        },
      );

      test(
        'o hub fecha no exp: reconecta com 1 refresh e nenhum 401',
        () async {
          await hub.start();
          await connected();
          final before = server.refreshes;
          time.advance(_ttl);
          await dropAndReconnect();
          expect(server.refreshes - before, 1);
          expect(server.hub401, 0);
        },
      );

      test(
        'volta de 1 h suspenso: reconecta com 1 refresh e nenhum 401',
        () async {
          await hub.start();
          await connected();
          final before = server.refreshes;
          time.suspend(const Duration(hours: 1));
          await dropAndReconnect();
          expect(server.refreshes - before, 1);
          expect(server.hub401, 0);
        },
      );

      test(
        'sem hub, só REST: 14 min de chamadas, no máximo 1 refresh',
        () async {
          for (var i = 0; i < 14 * 4; i++) {
            expect((await rest.send('GET', '/api/wallet')).status, 200);
            time.advance(const Duration(seconds: 15));
          }
          expect(server.refreshes, lessThanOrEqualTo(1));
        },
      );
    });
  }

  group('relógio que muda com o app aberto', () {
    test('salta 40 min para a frente: no máximo 1 refresh', () async {
      await hub.start();
      await connected();
      time.skew = const Duration(minutes: 40);
      for (var i = 0; i < 20; i++) {
        expect((await rest.send('GET', '/api/wallet')).status, 200);
      }
      expect(server.refreshes, 1);
      // A reconexão no exp continua funcionando.
      time.advance(_ttl);
      await dropAndReconnect();
      expect(server.refreshes, 2);
      expect(session.status, AuthStatus.signedIn);
    });

    test(
      'volta 40 min: nada até o exp, e a reconexão renova uma vez',
      () async {
        await hub.start();
        await connected();
        time.skew = const Duration(minutes: -40);
        expect((await rest.send('GET', '/api/wallet')).status, 200);
        expect(server.refreshes, 0);
        time.advance(_ttl);
        await dropAndReconnect();
        expect(server.refreshes, 1);
        expect(server.hub401, 0);
      },
    );

    test('muda entre uma sessão e outra: o par gravado ainda serve', () async {
      time.skew = const Duration(minutes: 40);
      await hub.start();
      await connected();
      await hub.dispose();
      final before = server.refreshes;

      time
        ..skew = const Duration(minutes: -40)
        ..advance(const Duration(hours: 2));
      openApp();
      await hub.start();
      await connected();
      expect(server.refreshes - before, 1);
      expect(server.guests, 0);
    });
  });

  group('conexão recusada', () {
    test('503 (drain) em todo o backoff: nenhum refresh', () async {
      server.hubStatus = 503;
      await hub.start();
      await until(() => server.hubAttempts >= 8, '8 tentativas');
      expect(server.refreshes, 0);
      server.hubStatus = null;
      await connected();
      expect(server.refreshes, 0);
    });

    test('503 com o relógio adiantado: 1 refresh em todo o backoff', () async {
      time.skew = const Duration(minutes: 40);
      server.hubStatus = 503;
      await hub.start();
      await until(() => server.hubAttempts >= 8, '8 tentativas');
      expect(server.refreshes, 1);
      // Termina conectado: o `stop()` do signalr_netcore não volta se pegar um `start()` que falha, e o
      // `dispose` do tearDown ficaria preso (SEC-R210-01).
      server.hubStatus = null;
      await connected();
      expect(server.refreshes, 1);
    });

    test(
      '401 para qualquer JWT: 1 refresh, e outro só depois de 1 min',
      () async {
        server.rejectAll = true;
        await hub.start();
        await until(() => server.hub401 >= 8, '8 recusas');
        for (var i = 0; i < 5; i++) {
          expect((await rest.send('GET', '/api/wallet')).status, 401);
        }
        expect(server.refreshes, 1);

        time.advance(const Duration(minutes: 1));
        final seen = server.hub401;
        await until(() => server.hub401 >= seen + 8, 'mais 8 recusas');
        expect(server.refreshes, 2);

        // O servidor volta a aceitar: a conta é a mesma.
        server.rejectAll = false;
        await connected();
        expect(server.guests, 0);
        expect(session.status, AuthStatus.signedIn);
      },
    );

    test('recusa de um token que a sessão já trocou não renova', () async {
      final old = await session.accessToken();
      await session.accessToken(staleAccess: old);
      expect(server.refreshes, 1);
      session.rejectAccess(old);
      expect(await session.accessToken(), 'access-2');
      expect(server.refreshes, 1);
    });
  });
}
