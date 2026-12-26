/// MOB-09 e MOB-11 na montagem real do `main`: `buildServices` + `LimiarApp`, com o HTTP e o WebSocket
/// de verdade contra um servidor local que conta tudo o que chega.
library;

import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/bootstrap.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/app/limiar_app.dart';
import 'package:limiar/core/age/age_gate.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/store_platform.dart';
import 'package:limiar/core/lifecycle/lifecycle_host.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';

import '../support/account_fakes.dart';
import '../support/age_fakes.dart';
import '../support/auth_fakes.dart';
import '../support/table_harness.dart';

const List<String> _adChannels = <String>[
  'plugins.flutter.io/google_mobile_ads',
  'plugins.flutter.io/google_mobile_ads/ump',
];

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

/// Aceita o hub, cria conta guest e responde `{}` ao resto; anota cada pedido.
class _Server {
  _Server(this._http) {
    _http.listen((r) async {
      requests.add(r.uri.path);
      if (r.uri.path == '/hubs/table') {
        hubTokens.add(r.headers.value('authorization'));
        final socket = await WebSocketTransformer.upgrade(r);
        open++;
        socket.listen((m) {
          if ('$m'.contains('"protocol"')) socket.add('{}\u001e');
        }, onDone: () => open--);
        return;
      }
      r.response.headers.contentType = ContentType.json;
      r.response.write(
        jsonEncode(
          r.uri.path == '/api/auth/guest'
              ? fakeTokens(1, expiresAt: 5000000000000).toJson()
              : <String, Object?>{},
        ),
      );
      await r.response.close();
    });
  }

  final HttpServer _http;
  final List<String> requests = <String>[];
  final List<String?> hubTokens = <String?>[];

  /// Conexões do hub abertas agora.
  int open = 0;
}

void main() {
  setUpAll(loadAppFonts);

  late FakeAgeSource loja;
  late MemoryTokenStore store;
  late FakeStorePlatform shop;
  late _Server server;
  late AppServices services;
  late List<String> ads;

  Future<void> mount(WidgetTester tester, {String? fixedAccessToken}) async {
    useScreen(tester, logical: const Size(390, 844), dpr: 1);
    ads = <String>[];
    final messenger = tester.binding.defaultBinaryMessenger;
    for (final channel in _adChannels) {
      messenger.setMockMessageHandler(channel, (message) async {
        ads.add(channel);
        return const StandardMethodCodec().encodeSuccessEnvelope(null);
      });
      addTearDown(() => messenger.setMockMessageHandler(channel, null));
    }
    final http = (await tester.runAsync(
      () => HttpServer.bind(InternetAddress.loopbackIPv4, 0),
    ))!;
    server = _Server(http);
    HttpOverrides.global = _ToLoopback(http.port);
    addTearDown(() async {
      HttpOverrides.global = null;
      await http.close(force: true);
    });
    loja = FakeAgeSource();
    store = MemoryTokenStore();
    shop = FakeStorePlatform(entry: StoreEntry.unavailable);
    services = buildServices(
      Flavor.staging,
      fixedAccessToken: fixedAccessToken,
      store: store,
      platform: 'android',
      storePlatform: shop,
      ageSource: loja,
      hubUri: Uri.parse('http://127.0.0.1:${http.port}/hubs/table?pv=1'),
    );
    await tester.pumpWidget(
      LimiarApp(
        flavor: Flavor.staging,
        hub: services.hub,
        auth: services.auth,
        rest: services.rest,
        rewarded: services.rewarded,
        account: services.account,
        age: services.age,
      ),
    );
  }

  /// Deixa a rede de verdade andar até [done] (ou ~1 s, sem [done]).
  Future<void> network(WidgetTester tester, [bool Function()? done]) async {
    for (var i = 0; i < (done == null ? 50 : 500); i++) {
      if (done?.call() ?? false) return;
      await tester.runAsync(
        () => Future<void>.delayed(const Duration(milliseconds: 5)),
      );
      await tester.pump(const Duration(milliseconds: 5));
    }
    if (done != null) fail('a rede não chegou onde o teste esperava');
  }

  void expectNothingLeft() {
    expect(server.requests, isEmpty);
    expect(services.hub!.status, HubStatus.idle);
    expect(store.log, isEmpty);
    expect(shop.calls, isEmpty);
    expect(ads, isEmpty);
    expect(find.byType(LifecycleHost), findsNothing);
    expect(find.byType(LobbyFlow), findsNothing);
  }

  Future<void> finish(WidgetTester tester) async {
    await tester.pumpWidget(const SizedBox());
    // o transporte nasceu na zona do teste: fecha com a rede e os quadros andando juntos
    var closed = false;
    unawaited(services.hub!.dispose().then((_) => closed = true));
    await network(tester, () => closed);
    services.age!.dispose();
    await tester.pump(const Duration(minutes: 1));
  }

  test(
    'o main não inicia o hub por conta própria e passa a checagem ao app',
    () {
      final source = File('lib/main.dart').readAsStringSync();
      expect(source, isNot(contains('.start()')));
      expect(source, contains('age: services.age'));
    },
  );

  testWidgets('MOB-09: antes da resposta, nada sai; com none, tudo começa', (
    tester,
  ) async {
    await mount(tester);
    await network(tester);
    await tester.pump(const Duration(seconds: 30));
    // voltar do segundo plano não destrava nem repete o pedido
    tester.binding
      ..handleAppLifecycleStateChanged(AppLifecycleState.inactive)
      ..handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await network(tester);
    expect(loja.requests, hasLength(1));
    expectNothingLeft();
    await expectLater(services.auth!.accessToken(), throwsA(anything));

    loja.answer(AgeSignal.none);
    await network(tester, () => services.hub!.status == HubStatus.connected);
    expect(find.byType(LobbyFlow), findsOneWidget);
    expect(server.requests, contains('/hubs/table'));
    expect(services.age!.purchaseCleared, isFalse);
    await finish(tester);
  });

  testWidgets('MOB-09: com minor, nada sai nunca; o voltar fecha o app', (
    tester,
  ) async {
    await mount(tester);
    loja.answer(AgeSignal.minor);
    await tester.pump();
    await tester.pump();
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
    await network(tester);
    await tester.pump(const Duration(minutes: 5));
    expect(server.requests, isEmpty);
    expect(services.hub!.status, HubStatus.idle);
    expect(shop.calls, isEmpty);
    expect(ads, isEmpty);
    expect(find.byType(LobbyFlow), findsNothing);
    expect(await tester.binding.handlePopRoute(), isFalse);
    await finish(tester);
  });

  testWidgets('MOB-09: o token fixo de dev também espera a checagem', (
    tester,
  ) async {
    await mount(tester, fixedAccessToken: 'jwt-de-tester');
    await network(tester);
    expectNothingLeft();
    // mesmo com o hub ligado à força, a segunda trava segura o token
    unawaited(services.hub!.start());
    await network(tester);
    expect(server.hubTokens, isEmpty);
    loja.answer(AgeSignal.adult);
    await network(tester, () => services.hub!.status == HubStatus.connected);
    expect(server.hubTokens, <String>['Bearer jwt-de-tester']);
    await finish(tester);
  });

  testWidgets(
    'MOB-11: minor atrasado para o hub e trava a sessão; adult volta',
    (tester) async {
      await mount(tester);
      await tester.pump(const Duration(seconds: 10));
      await tester.tap(find.byKey(kAgeSkipKey));
      await network(tester, () => services.hub!.status == HubStatus.connected);
      expect(server.open, 1);

      loja.answer(AgeSignal.minor);
      await network(tester, () => server.open == 0);
      expect(services.hub!.status, HubStatus.idle);
      expect(find.byKey(kAgeBlockKey), findsOneWidget);
      expect(find.byType(LifecycleHost), findsNothing);
      expect(find.text(store.tokens!.userId), findsOneWidget);
      final before = server.requests.length;
      await expectLater(services.auth!.accessToken(), throwsA(anything));
      await tester.pump(const Duration(minutes: 5));
      await network(tester);
      expect(server.requests, hasLength(before));

      await tester.ensureVisible(find.byKey(kAgeRecheckKey));
      await tester.tap(find.byKey(kAgeRecheckKey));
      loja.answer(AgeSignal.adult);
      await network(tester, () => services.hub!.status == HubStatus.connected);
      expect(find.byType(LobbyFlow), findsOneWidget);
      expect(services.age!.purchaseCleared, isTrue);
      await finish(tester);
    },
  );
}
