/// A compra ligada à idade na montagem real do `main` (M4-T40 sobre a M4-T43): `buildServices` +
/// `LimiarApp`, com HTTP e WebSocket de verdade contra um servidor local; só a loja e o sinal de
/// idade são falsos.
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
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_gate.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/auth/store_platform.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/purchases/age_purchase_gate.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/pending_reminders.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/shop/chips_texts.dart';

import '../support/account_fakes.dart';
import '../support/age_fakes.dart';
import '../support/auth_fakes.dart';
import '../support/purchase_fakes.dart';
import '../support/shop_fakes.dart' show authedFor;
import '../support/table_harness.dart';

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

/// Deixa o teste ver se alguém ainda ouve o controlador de idade.
class _Probe extends AgeController {
  _Probe() : super(source: const FixedAgeSignalSource(AgeSignal.none));

  bool get listened => hasListeners;
}

/// Aceita o hub, cria conta guest, passa a compra ao servidor falso e responde `{}` ao resto.
class _Server {
  _Server(this._http, this.purchases) {
    _http.listen((r) async {
      if (r.uri.path == '/hubs/table') {
        final socket = await WebSocketTransformer.upgrade(r);
        socket.listen((m) {
          if ('$m'.contains('"protocol"')) socket.add('{}\u001e');
        });
        return;
      }
      final body = await utf8.decodeStream(r);
      var status = 200;
      Object? answer = <String, Object?>{};
      if (r.uri.path == '/api/auth/guest') {
        guestCalls++;
        await holdGuest?.future;
        answer = fakeTokens(1, expiresAt: 5000000000000).toJson();
      } else if (r.uri.path == '/api/me/delete') {
        answer = <String, Object?>{'status': 'deleted'};
      } else if (r.uri.path.startsWith('/api/purchases')) {
        final reply = await purchases.send(
          RestRequest(
            r.method,
            r.uri.path,
            body: body.isEmpty
                ? null
                : Map<String, Object>.from(jsonDecode(body) as Map),
          ),
        );
        status = reply.status;
        answer = reply.json;
      }
      r.response.statusCode = status;
      r.response.headers.contentType = ContentType.json;
      r.response.write(jsonEncode(answer));
      await r.response.close();
    });
  }

  final HttpServer _http;
  final FakePurchaseServer purchases;

  /// Segura a resposta da criação de conta até completar.
  Completer<void>? holdGuest;
  int guestCalls = 0;
}

void main() {
  setUpAll(loadAppFonts);

  late FakeStore shop;
  late FakePurchaseServer purchases;
  late MemoryTokenStore tokens;
  late FakeAgeSource loja;
  late AppServices services;
  late _Server server;
  Completer<void>? holdGuest;

  setUp(() {
    // Apple: é nela que o app finaliza, então "nada finalizado" se vê
    shop = FakeStore(store: PurchaseStoreKind.apple);
    purchases = FakePurchaseServer(shop);
    tokens = MemoryTokenStore();
    holdGuest = null;
  });

  Future<void> mount(WidgetTester tester) async {
    useScreen(tester, logical: const Size(390, 844), dpr: 1);
    final messenger = tester.binding.defaultBinaryMessenger;
    for (final channel in <String>[
      'plugins.flutter.io/google_mobile_ads',
      'plugins.flutter.io/google_mobile_ads/ump',
    ]) {
      messenger.setMockMessageHandler(
        channel,
        (_) async => const StandardMethodCodec().encodeSuccessEnvelope(null),
      );
      addTearDown(() => messenger.setMockMessageHandler(channel, null));
    }
    final http = (await tester.runAsync(
      () => HttpServer.bind(InternetAddress.loopbackIPv4, 0),
    ))!;
    server = _Server(http, purchases)..holdGuest = holdGuest;
    HttpOverrides.global = _ToLoopback(http.port);
    addTearDown(() async {
      HttpOverrides.global = null;
      await http.close(force: true);
    });
    loja = FakeAgeSource();
    services = buildServices(
      Flavor.staging,
      store: tokens,
      platform: 'ios',
      storePlatform: FakeStorePlatform(
        provider: StoreProvider.apple,
        entry: StoreEntry.unavailable,
      ),
      ageSource: loja,
      billingGateway: () => shop,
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
        purchases: services.purchases,
        age: services.age,
      ),
    );
  }

  /// Deixa a rede de verdade andar até [done] (ou um pouco, sem [done]).
  Future<void> network(WidgetTester tester, [bool Function()? done]) async {
    for (var i = 0; i < (done == null ? 60 : 500); i++) {
      if (done?.call() ?? false) return;
      await tester.runAsync(
        () => Future<void>.delayed(const Duration(milliseconds: 5)),
      );
      await tester.pump(const Duration(milliseconds: 5));
    }
    if (done != null) fail('a rede não chegou onde o teste esperava');
  }

  bool shown(String key) => find.byKey(Key(key)).evaluate().isNotEmpty;

  Future<void> tapKey(WidgetTester tester, String key) async {
    await tester.ensureVisible(find.byKey(Key(key)));
    await tester.pump();
    await tester.tap(find.byKey(Key(key)));
    await tester.pump();
  }

  Future<void> openChips(WidgetTester tester) async {
    await network(tester, () => services.hub!.status == HubStatus.connected);
    await tester.tap(find.text('LOJA'));
    await tester.pump();
    await tapKey(tester, 'shop-tab-chips');
    await network(tester, () => shown('chips-buy-chips_5k'));
    await network(tester);
  }

  Future<void> finish(WidgetTester tester) async {
    await tester.pumpWidget(const SizedBox());
    var closed = false;
    unawaited(services.hub!.dispose().then((_) => closed = true));
    await network(tester, () => closed);
    services.purchases!.dispose();
    services.age!.dispose();
    await tester.pump(const Duration(minutes: 3));
  }

  void expectNothingBought() {
    expect(purchases.intentCalls, 0);
    expect(shop.launches, isEmpty);
    expect(shop.finished, isEmpty);
  }

  test('o main passa a compra ao app', () {
    expect(
      File('lib/main.dart').readAsStringSync(),
      contains('purchases: services.purchases'),
    );
  });

  test('o coordenador descartado solta o controlador de idade', () {
    final age = _Probe();
    addTearDown(age.dispose);
    final coordinator = PurchaseCoordinator(
      api: PurchaseApi(authedFor(purchases)),
      store: shop.store,
      billing: () => shop,
      accountId: () => null,
      ageGate: AgePurchaseGate(age),
    );
    expect(age.listened, isTrue);
    coordinator.dispose();
    expect(age.listened, isFalse);
  });

  testWidgets(
    'Apple: o pagamento pendente volta depois de reabrir e sai com a conta',
    (t) async {
      shop.onBuy = (sku, intent) async {
        shop.emit(StoreTransaction(sku: sku, state: TransactionState.pending));
        return BillingLaunch.opened;
      };
      await mount(t);
      loja.answer(AgeSignal.adult);
      await openChips(t);
      await tapKey(t, 'chips-buy-chips_5k');
      await network(t, () => tokens.notes.containsKey(kPendingPurchasesNote));
      await finish(t);

      await mount(t); // o app aberto de novo, no mesmo aparelho
      loja.answer(AgeSignal.adult);
      await openChips(t);
      expect(find.text(kPendingReminderNotice), findsOneWidget);

      services.account!.openDelete();
      await network(t, () => services.account!.undeliveredPurchase);
      expect(find.byKey(const Key('delete-pending-purchase')), findsOneWidget);
      unawaited(services.account!.confirmDelete());
      await network(t, () => !tokens.notes.containsKey(kPendingPurchasesNote));
      expect(services.auth!.status, AuthStatus.deleted);
      expect(purchases.confirms, 0);
      expect(shop.finished, isEmpty);
      await finish(t);
    },
  );

  testWidgets('adult compra: abertura, cobrança, entrega e saldo', (t) async {
    await mount(t);
    loja.answer(AgeSignal.adult);
    await openChips(t);
    expect(find.textContaining(kAgeNotice), findsNothing);
    await tapKey(t, 'chips-buy-chips_5k');
    await network(t, () => shop.finished.isNotEmpty);
    expect(purchases.intentCalls, 1);
    expect(shop.launches, hasLength(1));
    expect(purchases.creditsFor('user-1'), 1);
    await finish(t);
  });

  testWidgets(
    'none: o recado aparece e nada é aberto no servidor nem na loja',
    (t) async {
      await mount(t);
      loja.answer(AgeSignal.none);
      await openChips(t);
      expect(find.textContaining(kAgeNotice), findsOneWidget);
      await tapKey(t, 'chips-buy-chips_5k'); // apagado: o toque não faz nada
      await services.purchases!.buy('chips_5k'); // e a trava vale sem a tela
      await network(t);
      expect(services.purchases!.notice!.kind, PurchaseNoticeKind.ageRequired);
      expectNothingBought();
      await finish(t);
    },
  );

  testWidgets('CONFERIR DE NOVO que vira adult libera a compra', (t) async {
    await mount(t);
    loja.answer(AgeSignal.none);
    await openChips(t);
    await tapKey(t, 'chips-recheck-age');
    expect(loja.requests, hasLength(2));
    loja.answer(AgeSignal.adult);
    await network(t);
    expect(find.textContaining(kAgeNotice), findsNothing);
    await tapKey(t, 'chips-buy-chips_5k');
    await network(t, () => shop.finished.isNotEmpty);
    expect(purchases.creditsFor('user-1'), 1);
    await finish(t);
  });

  testWidgets('CONFERIR DE NOVO que vira minor bloqueia o app e não cobra', (
    t,
  ) async {
    await mount(t);
    loja.answer(AgeSignal.none);
    await openChips(t);
    await tapKey(t, 'chips-recheck-age');
    loja.answer(AgeSignal.minor);
    await network(t);
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
    expect(find.byType(LobbyFlow), findsNothing);
    await services.purchases!.buy('chips_5k');
    expectNothingBought();
    await finish(t);
  });

  testWidgets('adult atrasado libera a aba sem toque (a trava avisa a tela)', (
    t,
  ) async {
    await mount(t);
    await t.pump(const Duration(seconds: 10));
    await t.tap(find.byKey(kAgeSkipKey)); // entrou sem resposta
    await openChips(t);
    expect(find.textContaining(kAgeNotice), findsOneWidget);
    loja.answer(AgeSignal.adult);
    await t.pump();
    await t.pump();
    expect(find.textContaining(kAgeNotice), findsNothing);
    await finish(t);
  });

  testWidgets(
    'minor atrasado com o pagamento em voo: nada finalizado; entrega na '
    'próxima abertura liberada',
    (t) async {
      await mount(t);
      await t.pump(const Duration(seconds: 10));
      await t.tap(find.byKey(kAgeSkipKey));
      await t.pump(
        const Duration(minutes: 2),
      ); // o 1º pedido conta como sem resposta
      await openChips(t);
      await tapKey(t, 'chips-recheck-age');
      loja.answer(AgeSignal.adult);
      await network(t);

      // a tela de pagamento fica aberta na loja
      late String intent;
      shop.onBuy = (sku, id) async {
        intent = id;
        return BillingLaunch.opened;
      };
      await tapKey(t, 'chips-buy-chips_5k');
      await network(t, () => shop.launches.isNotEmpty);

      loja.answer(AgeSignal.minor, 0); // o pedido da abertura, atrasado
      await network(t);
      expect(find.byKey(kAgeBlockKey), findsOneWidget);
      expect(find.byType(LobbyFlow), findsNothing);

      // o jogador paga mesmo assim: o app não entrega sem sessão e não finaliza
      final paid = shop.charge('chips_5k', intentId: intent);
      shop.emit(shop.tx(paid));
      await network(t);
      expect(purchases.confirms, 0);
      expect(shop.finished, isEmpty);
      expect(paid.closed, isFalse);
      await finish(t);

      // próxima abertura liberada: a loja ainda a lista e o app entrega
      shop.onBuy = null;
      await mount(t);
      loja.answer(AgeSignal.adult);
      await network(t, () => shop.finished.isNotEmpty);
      expect(purchases.creditsFor('user-1'), 1);
      expect(shop.finished, <String>[paid.proof]);
      await finish(t);
    },
  );

  testWidgets('o bloqueio tira o lobby e a retomada para de vez', (t) async {
    shop.charge('chips_5k');
    // o servidor não conclui: o app fica com uma nova tentativa marcada
    purchases.faults.addAll(<ServerFault>[
      for (var i = 0; i < 10; i++) ServerFault.unavailable,
    ]);
    await mount(t);
    await t.pump(const Duration(seconds: 10));
    await t.tap(find.byKey(kAgeSkipKey));
    await network(t, () => purchases.confirms > 0);
    await network(t);
    loja.answer(AgeSignal.minor);
    await network(t);
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
    final asked = shop.unfinishedCalls;
    await t.pump(const Duration(minutes: 10));
    await network(t);
    expect(shop.unfinishedCalls, asked);
    await finish(t);
  });

  testWidgets('o código da conta criada em voo aparece na tela de bloqueio', (
    t,
  ) async {
    final hold = holdGuest = Completer<void>();
    await mount(t);
    await t.pump(const Duration(seconds: 10));
    await t.tap(find.byKey(kAgeSkipKey));
    await network(t, () => server.guestCalls > 0);
    loja.answer(AgeSignal.minor);
    await network(t);
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
    expect(find.text('user-1'), findsNothing);
    hold.complete();
    await network(t, () => find.text('user-1').evaluate().isNotEmpty);
    await finish(t);
  });
}
