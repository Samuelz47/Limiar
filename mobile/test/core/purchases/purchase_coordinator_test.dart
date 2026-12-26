/// Entrega da compra (M4-T40, `docs/05` §4.10): finalizar só quando o servidor manda, queda em
/// cada passo, resposta perdida, repetição, ordem trocada, conta trocada, IAP-06 e IAP-07 do app.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/purchase_age_gate.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';

import '../../support/purchase_fakes.dart';
import '../../support/shop_fakes.dart' show authedFor;

class Session extends ChangeNotifier {
  void changed() => notifyListeners();
}

/// Um "app aberto": coordenador novo sobre a mesma loja e o mesmo servidor.
class App {
  App(
    this.shop,
    this.server, {
    FakeAgeGate? gate,
    PurchaseAgeGate? ageGate,
    String? account = 'user-1',
    List<Duration> retries = const <Duration>[],
    bool attach = true,
    Duration storeTimeout = kStoreCallLimit,
    Duration launchHold = kLaunchHold,
  }) : gate = gate ?? FakeAgeGate(),
       accountId = account {
    coordinator = PurchaseCoordinator(
      api: PurchaseApi(authedFor(server)),
      store: shop.store,
      billing: () => shop,
      accountId: () => accountId,
      session: session,
      ageGate: ageGate ?? this.gate,
      retries: retries,
      storeTimeout: storeTimeout,
      launchHold: launchHold,
    );
    coordinator.deliveries.listen(delivered.add);
    addTearDown(coordinator.dispose);
    if (attach) detach = coordinator.attach();
  }

  final FakeStore shop;
  final FakePurchaseServer server;
  final FakeAgeGate gate;
  final Session session = Session();
  String? accountId;
  late final PurchaseCoordinator coordinator;
  VoidCallback? detach;
  final List<PurchaseDelivery> delivered = <PurchaseDelivery>[];

  void switchAccount(String id) {
    accountId = id;
    server.account = id;
    session.changed();
  }
}

Future<void> settle() async {
  for (var i = 0; i < 40; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}

PurchaseNoticeKind? kind(App a) => a.coordinator.notice?.kind;

void main() {
  late FakeStore shop;
  late FakePurchaseServer server;

  setUp(() {
    shop = FakeStore();
    server = FakePurchaseServer(shop);
  });

  group('comprar (Google)', () {
    test('abertura nova, identificador preso à compra, um crédito', () async {
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(server.intentCalls, 1);
      expect(shop.launches, <(String, String)>[('chips_5k', intentIdOf(1))]);
      expect(server.confirms, 1);
      expect(server.balances['user-1'], 5100);
      expect(app.delivered.single.balance, 5100);
      expect(app.delivered.single.isNew, isTrue);
      expect(kind(app), PurchaseNoticeKind.credited);
      expect(app.coordinator.launchingSku, isNull);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      // no Google o app não consome nem finaliza: o `finish` é só o do servidor
      expect(shop.purchases.single.closed, isTrue);
    });

    test('cada compra tem a sua abertura', () async {
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(shop.launches.map((l) => l.$2), <String>[
        intentIdOf(1),
        intentIdOf(2),
      ]);
      expect(server.balances['user-1'], 10100);
    });

    test('toque duplo abre uma cobrança só', () async {
      server.holdIntent = Completer<void>();
      final app = App(shop, server);
      final first = app.coordinator.buy('chips_5k');
      await app.coordinator.buy('chips_5k');
      await app.coordinator.buy('chips_15k');
      server.holdIntent!.complete();
      await first;
      await settle();
      expect(server.intentCalls, 1);
      expect(shop.launches, hasLength(1));
    });
  });

  group('comprar (Apple)', () {
    setUp(() {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
    });

    test('só finaliza depois de o servidor mandar', () async {
      server.holdConfirm = Completer<void>();
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(shop.finished, isEmpty);
      server.holdConfirm!.complete();
      await settle();
      expect(shop.finished, hasLength(1));
      expect(shop.purchases.single.closed, isTrue);
      expect(server.balances['user-1'], 5100);
    });
  });

  group('IAP-06 e IAP-07 do lado do app', () {
    test('sem a liberação de idade nada é aberto', () async {
      final app = App(shop, server, gate: FakeAgeGate(cleared: false));
      await app.coordinator.buy('chips_5k');
      expect(server.intentCalls, 0);
      expect(shop.launches, isEmpty);
      expect(kind(app), PurchaseNoticeKind.ageRequired);
    });

    test('a porta padrão é fechada', () async {
      final app = App(shop, server, ageGate: const ClosedPurchaseAgeGate());
      await app.coordinator.buy('chips_5k');
      expect(server.intentCalls, 0);
    });

    test(
      'liberação perdida enquanto o servidor responde: a loja não abre',
      () async {
        server.holdIntent = Completer<void>();
        final app = App(shop, server);
        final buying = app.coordinator.buy('chips_5k');
        await settle();
        app.gate.cleared = false;
        server.holdIntent!.complete();
        await buying;
        expect(shop.launches, isEmpty);
        expect(kind(app), PurchaseNoticeKind.ageRequired);
        expect(app.coordinator.launchingSku, isNull);
      },
    );

    test('sentado não compra', () async {
      final app = App(shop, server);
      app.coordinator.atTable = () => true;
      await app.coordinator.buy('chips_5k');
      expect(server.intentCalls, 0);
      expect(kind(app), PurchaseNoticeKind.seated);
    });

    test('sentou enquanto o servidor respondia: a loja não abre', () async {
      server.holdIntent = Completer<void>();
      var seated = false;
      final app = App(shop, server);
      app.coordinator.atTable = () => seated;
      final buying = app.coordinator.buy('chips_5k');
      await settle();
      seated = true;
      server.holdIntent!.complete();
      await buying;
      expect(shop.launches, isEmpty);
      expect(kind(app), PurchaseNoticeKind.seated);
    });

    test(
      'conta trocada enquanto o servidor respondia: a loja não abre',
      () async {
        server.holdIntent = Completer<void>();
        final app = App(shop, server);
        final buying = app.coordinator.buy('chips_5k');
        await settle();
        app.switchAccount('user-2');
        server.holdIntent!.complete();
        await buying;
        await settle();
        expect(shop.launches, isEmpty);
        expect(app.coordinator.launchingSku, isNull);
      },
    );

    test('compra já paga é entregue mesmo sem sinal de idade', () async {
      final p = shop.charge('chips_5k');
      final app = App(shop, server, gate: FakeAgeGate(cleared: false));
      await settle();
      expect(server.credited.keys, <String>[p.proof]);
      expect(app.delivered, hasLength(1));
    });
  });

  group('a loja não conclui', () {
    test('cancelada: nada é enviado', () async {
      shop.onBuy = (sku, intent) async {
        shop.emit(
          const StoreTransaction(sku: '', state: TransactionState.canceled),
        );
        return BillingLaunch.opened;
      };
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(kind(app), PurchaseNoticeKind.canceled);
      expect(app.coordinator.launchingSku, isNull);
      expect(server.confirms, 0);
    });

    test('erro e cobrança que não abre: falhou', () async {
      for (final open in <bool>[true, false]) {
        shop.onBuy = (sku, intent) async {
          if (!open) return BillingLaunch.failed;
          shop.emit(
            const StoreTransaction(sku: '', state: TransactionState.error),
          );
          return BillingLaunch.opened;
        };
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        expect(kind(app), PurchaseNoticeKind.failed, reason: 'open=$open');
        expect(app.coordinator.launchingSku, isNull);
      }
    });

    test('a loja lança no meio da abertura: falhou, sem travar', () async {
      shop.onBuy = (sku, intent) => throw StateError('x');
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(kind(app), PurchaseNoticeKind.failed);
      expect(app.coordinator.launchingSku, isNull);
    });

    test(
      'sem desfecho da loja, os botões voltam depois de voltar ao app',
      () async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        expect(app.coordinator.launchingSku, 'chips_5k');
        app.coordinator.onResume();
        await Future<void>.delayed(
          kBillingSheetGrace + const Duration(milliseconds: 100),
        );
        expect(app.coordinator.launchingSku, isNull);
      },
    );
  });

  group('recusas ao abrir', () {
    for (final (status, code, extra) in <(int, String, Map<String, Object?>)>[
      (409, 'PURCHASES_DISABLED', <String, Object?>{}),
      (403, 'AGE_NOT_CONFIRMED', <String, Object?>{}),
      (409, 'SEATED', <String, Object?>{}),
      (409, 'CHIP_DEBT', <String, Object?>{'chipDebt': 1200}),
      (403, 'PURCHASES_SUSPENDED', <String, Object?>{}),
      (429, 'PURCHASE_LIMIT', <String, Object?>{'nextAvailableAt': 1800000}),
    ]) {
      test('$code: mostra o texto do servidor e não abre a loja', () async {
        server.refuseIntent = (status, code, extra);
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        final n = app.coordinator.notice!;
        expect(n.kind, PurchaseNoticeKind.refused);
        expect(n.code, code);
        expect(n.message, 'recado $code');
        expect(n.chipDebt, extra['chipDebt']);
        expect(n.nextAvailableAt, extra['nextAvailableAt']);
        expect(shop.launches, isEmpty);
      });
    }

    test('sem rede ao abrir', () async {
      server.intentOffline = true;
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      expect(kind(app), PurchaseNoticeKind.network);
      expect(shop.launches, isEmpty);
    });
  });

  group('queda em cada passo', () {
    test('depois da abertura, antes de cobrar: nada a entregar', () async {
      shop.onBuy = (sku, intent) async => BillingLaunch.opened;
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      app.detach!();
      final again = App(shop, server);
      await settle();
      expect(server.confirms, 0);
      expect(again.delivered, isEmpty);
    });

    test('cobrada e o app fechado antes do recibo: credita uma vez', () async {
      shop.onBuy = (sku, intent) async {
        shop.charge(sku, intentId: intent); // o app morre antes do evento
        return BillingLaunch.opened;
      };
      final first = App(shop, server, attach: false);
      await first.coordinator.buy('chips_5k');
      expect(server.confirms, 0);

      final again = App(shop, server);
      await settle();
      await again.coordinator.recover(manual: true);
      await settle();
      expect(server.creditsFor('user-1'), 1);
      expect(server.balances['user-1'], 5100);
    });

    test(
      'creditada e a resposta perdida: a retomada vê já creditada',
      () async {
        server.faults.add(ServerFault.lostResponse);
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        // no Google o servidor consumiu: a loja não a lista mais; a resposta perdida não duplica
        expect(server.balances['user-1'], 5100);
        final again = App(shop, server);
        await settle();
        expect(server.balances['user-1'], 5100);
        expect(again.delivered, isEmpty);
      },
    );

    test(
      'Apple: resposta perdida depois do crédito, finaliza na retomada',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop)..faults.add(ServerFault.lostResponse);
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        expect(shop.finished, isEmpty);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.confirming);

        final again = App(shop, server);
        await settle();
        expect(server.creditsFor('user-1'), 1);
        expect(server.balances['user-1'], 5100);
        expect(again.delivered.single.isNew, isFalse);
        expect(shop.finished, hasLength(1));
        expect(kind(again), PurchaseNoticeKind.alreadyCredited);
      },
    );

    test('Apple: fechado depois da resposta e antes de finalizar', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple)..failFinish = 1;
      server = FakePurchaseServer(shop);
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(shop.finished, isEmpty);

      final again = App(shop, server);
      await settle();
      expect(server.creditsFor('user-1'), 1);
      expect(server.balances['user-1'], 5100);
      expect(again.delivered.single.isNew, isFalse);
      expect(shop.finished, hasLength(1));
    });

    test('falha ao finalizar tenta de novo sem perguntar outra vez', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple)..failFinish = 1;
      server = FakePurchaseServer(shop);
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      final asked = server.confirms;
      await app.coordinator.recover(manual: true);
      await settle();
      expect(server.confirms, asked);
      expect(shop.finished, hasLength(1));
    });
  });

  group('sem resposta definitiva', () {
    for (final fault in <ServerFault>[
      ServerFault.offline,
      ServerFault.unavailable,
      ServerFault.invalidReceipt,
      ServerFault.rateLimited,
    ]) {
      test(
        '${fault.name}: não finaliza, fica em conferência e tenta de novo',
        () async {
          shop = FakeStore(store: PurchaseStoreKind.apple);
          server = FakePurchaseServer(shop)
            ..faults.addAll(<ServerFault>[fault]);
          final app = App(
            shop,
            server,
            retries: const <Duration>[Duration(milliseconds: 20)],
          );
          await app.coordinator.buy('chips_5k');
          await settle();
          expect(shop.finished, isEmpty);
          expect(app.coordinator.stateOf('chips_5k'), SkuState.confirming);
          expect(app.coordinator.hasKnownUndelivered, isTrue);
          // o mesmo pacote não pode ser comprado de novo
          await app.coordinator.buy('chips_5k');
          expect(shop.launches, hasLength(1));

          await Future<void>.delayed(const Duration(milliseconds: 40));
          await settle();
          expect(server.creditsFor('user-1'), 1);
          expect(shop.finished, hasLength(1));
          expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
        },
      );
    }

    test(
      'as esperas acabam: depois só os gatilhos de abrir e voltar',
      () async {
        server.faults.addAll(<ServerFault>[
          for (var i = 0; i < 5; i++) ServerFault.offline,
        ]);
        shop.charge('chips_5k');
        final app = App(
          shop,
          server,
          retries: const <Duration>[
            Duration(milliseconds: 5),
            Duration(milliseconds: 5),
          ],
        );
        await Future<void>.delayed(const Duration(milliseconds: 80));
        await settle();
        expect(server.confirms, 3);
        app.coordinator.onResume();
        await Future<void>.delayed(const Duration(milliseconds: 40));
        await settle();
        expect(server.confirms, greaterThan(3));
      },
    );
  });

  group('repetição e ordem', () {
    test('o mesmo evento várias vezes e a retomada junto: um pedido', () async {
      server.holdConfirm = Completer<void>();
      final app = App(shop, server);
      final p = shop.charge('chips_5k', intentId: 'x');
      shop.emit(shop.tx(p));
      shop.emit(shop.tx(p));
      unawaited(app.coordinator.recover(manual: true));
      shop.emit(shop.tx(p));
      await settle();
      server.holdConfirm!.complete();
      await settle();
      expect(server.confirms, 1);
      expect(server.balances['user-1'], 5100);
    });

    test(
      'evento pendente atrasado depois de creditada não volta a pendente',
      () async {
        final app = App(shop, server);
        final p = shop.charge('chips_5k');
        shop.emit(shop.tx(p));
        await settle();
        shop.emit(shop.tx(p, state: TransactionState.pending));
        await settle();
        expect(server.balances['user-1'], 5100);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
        expect(app.coordinator.hasPending, isFalse);
      },
    );

    test(
      'pendente do Google: registrada no servidor, creditada depois',
      () async {
        shop.onBuy = (sku, intent) async {
          final p = shop.charge(sku, intentId: intent, pending: true);
          scheduleMicrotask(() => shop.emit(shop.tx(p)));
          return BillingLaunch.opened;
        };
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        expect(server.confirms, 1);
        expect(kind(app), PurchaseNoticeKind.pending);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
        expect(shop.finished, isEmpty);
        expect(server.balances['user-1'], 100);

        shop.purchases.single.pending = false;
        shop.emit(shop.tx(shop.purchases.single));
        await settle();
        expect(server.balances['user-1'], 5100);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      },
    );

    test('pendente anulada pela loja: some na retomada', () async {
      final p = shop.charge('chips_5k', pending: true);
      final app = App(shop, server);
      await settle();
      expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
      shop.vanish(p.proof);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
    });

    test('lista incompleta da loja não apaga a pendência', () async {
      final p = shop.charge('chips_5k', pending: true);
      final app = App(shop, server);
      await settle();
      shop
        ..vanish(p.proof)
        ..incompleteUnfinished = true;
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
    });

    test(
      'Apple: aprovação pendente sem recibo, creditada quando chega',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        shop.onBuy = (sku, intent) async {
          shop.emit(
            StoreTransaction(sku: sku, state: TransactionState.pending),
          );
          return BillingLaunch.opened;
        };
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        expect(server.confirms, 0);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
        await app.coordinator.recover(manual: true);
        await settle();
        // sem recibo, a retomada não sabe dela: continua pendente
        expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);

        final p = shop.charge('chips_5k', intentId: intentIdOf(1));
        shop.emit(shop.tx(p));
        await settle();
        expect(server.balances['user-1'], 5100);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      },
    );
  });

  group('recusada e reembolsada', () {
    test(
      'recusada nunca é finalizada e só volta na próxima abertura (P-620)',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        final p = shop.charge('chips_5k');
        server.rejected.add(p.proof);
        final app = App(shop, server);
        await settle();
        expect(kind(app), PurchaseNoticeKind.rejected);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.rejected);
        expect(shop.finished, isEmpty);
        await app.coordinator.recover(manual: true);
        await settle();
        expect(server.confirms, 1);
        await app.coordinator.buy('chips_5k');
        expect(shop.launches, isEmpty);
        expect(app.coordinator.hasKnownUndelivered, isFalse);
        expect(await app.coordinator.hasUndelivered(), isFalse);

        final again = App(shop, server);
        await settle();
        expect(server.confirms, 2);
        expect(again.coordinator.stateOf('chips_5k'), SkuState.rejected);
      },
    );

    test('Google devolveu o dinheiro: o pacote volta', () async {
      final p = shop.charge('chips_5k');
      server.rejected.add(p.proof);
      final app = App(shop, server);
      await settle();
      shop.vanish(p.proof);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
    });

    test('reembolsada finaliza sem creditar', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
      final p = shop.charge('chips_5k');
      server.refunded.add(p.proof);
      final app = App(shop, server);
      await settle();
      expect(kind(app), PurchaseNoticeKind.refunded);
      expect(shop.finished, <String>[p.proof]);
      expect(server.balances['user-1'], 100);
      expect(app.delivered, isEmpty);
    });
  });

  group('SEC-R253-01: recusa que o servidor manda finalizar (Apple)', () {
    late FakePurchase p;

    setUp(() {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop)..appleFinishesRefusals = true;
      p = shop.charge('chips_5k');
      server.rejected.add(p.proof);
    });

    test('só finaliza depois do ENTENDI, e o pacote volta', () async {
      final app = App(shop, server);
      await settle();
      expect(shop.finished, isEmpty);
      expect(app.coordinator.canAcknowledgeRejected, isTrue);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.rejected);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(shop.finished, isEmpty);
      expect(server.confirms, 1);

      await app.coordinator.acknowledgeRejected();
      await settle();
      expect(shop.finished, <String>[p.proof]);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      expect(app.coordinator.canAcknowledgeRejected, isFalse);
      expect(app.coordinator.notice, isNull);
      await app.coordinator.buy('chips_5k');
      expect(shop.launches, hasLength(1));
    });

    test(
      'fechado antes do ENTENDI: o recado volta na próxima abertura',
      () async {
        App(shop, server);
        await settle();
        final again = App(shop, server);
        await settle();
        expect(server.confirms, 2);
        expect(kind(again), PurchaseNoticeKind.rejected);
        expect(again.coordinator.canAcknowledgeRejected, isTrue);
        expect(shop.finished, isEmpty);
      },
    );

    test(
      'a retomada que lista enquanto o ENTENDI finaliza não repete o recado',
      () async {
        final app = App(shop, server);
        await settle();
        final hold = shop.holdFinish = Completer<void>();
        final ack = app.coordinator.acknowledgeRejected();
        final listing = app.coordinator.recover(manual: true);
        await settle();
        hold.complete();
        shop.holdFinish = null;
        await ack;
        await listing;
        await settle();
        expect(server.confirms, 1);
        expect(app.coordinator.canAcknowledgeRejected, isFalse);
        expect(app.coordinator.notice, isNull);
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      },
    );

    test('a loja não deixa finalizar: tenta de novo sem perguntar', () async {
      shop.failFinish = 1;
      final app = App(shop, server);
      await settle();
      await app.coordinator.acknowledgeRejected();
      await settle();
      expect(shop.finished, isEmpty);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.rejected);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(server.confirms, 1);
      expect(shop.finished, <String>[p.proof]);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
    });

    test('com o servidor atual (finish false) nada muda', () async {
      server.appleFinishesRefusals = false;
      final app = App(shop, server);
      await settle();
      expect(app.coordinator.canAcknowledgeRejected, isFalse);
      await app.coordinator.acknowledgeRejected();
      expect(shop.finished, isEmpty);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.rejected);
    });

    test('de outra conta: finaliza na hora e libera o pacote', () async {
      server
        ..rejected.clear()
        ..intents['z'] = 'user-2';
      shop.vanish(p.proof);
      final other = shop.charge('chips_5k', intentId: 'z');
      final app = App(shop, server);
      await settle();
      expect(kind(app), PurchaseNoticeKind.otherAccount);
      expect(shop.finished, <String>[other.proof]);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      expect(server.creditsFor('user-1'), 0);
    });
  });

  test(
    'Google nunca finaliza numa recusa, diga o que disser o finish',
    () async {
      final p = shop.charge('chips_5k');
      server.nextConfirm = <String, Object?>{
        'status': 'rejected',
        'finish': true,
      };
      final app = App(shop, server);
      await settle();
      expect(app.coordinator.canAcknowledgeRejected, isFalse);
      expect(shop.finished, isEmpty);
      expect(app.coordinator.stateOf(p.sku), SkuState.rejected);
    },
  );

  group('SEC-R253-03: a cobrança abrindo segura, mas não prende', () {
    test(
      'loja que nunca responde: passado o prazo, libera sem dar falha',
      () async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(
          shop,
          server,
          launchHold: const Duration(milliseconds: 30),
        );
        await app.coordinator.buy('chips_5k');
        expect(app.coordinator.opening.value, isTrue);
        await Future<void>.delayed(const Duration(milliseconds: 60));
        expect(app.coordinator.opening.value, isFalse);
        expect(app.coordinator.launchingSku, isNull);
        expect(app.coordinator.notice, isNull);

        // o desfecho atrasado ainda vale
        shop.emit(
          const StoreTransaction(sku: '', state: TransactionState.canceled),
        );
        expect(kind(app), PurchaseNoticeKind.canceled);
      },
    );

    test('a cobrança que paga depois do prazo é entregue', () async {
      late String intent;
      shop.onBuy = (sku, id) async {
        intent = id;
        return BillingLaunch.opened;
      };
      final app = App(
        shop,
        server,
        launchHold: const Duration(milliseconds: 30),
      );
      await app.coordinator.buy('chips_5k');
      await Future<void>.delayed(const Duration(milliseconds: 60));
      shop.emit(shop.tx(shop.charge('chips_5k', intentId: intent)));
      await settle();
      expect(server.balances['user-1'], 5100);
      expect(kind(app), PurchaseNoticeKind.credited);
    });

    test('a chamada da cobrança que nunca volta também é solta', () async {
      final hang = Completer<BillingLaunch>();
      shop.onBuy = (sku, intent) => hang.future;
      final app = App(
        shop,
        server,
        launchHold: const Duration(milliseconds: 30),
      );
      unawaited(app.coordinator.buy('chips_5k'));
      await settle();
      expect(app.coordinator.opening.value, isTrue);
      await Future<void>.delayed(const Duration(milliseconds: 60));
      expect(app.coordinator.opening.value, isFalse);
      // falha que chega depois ainda é contada
      hang.complete(BillingLaunch.failed);
      await settle();
      expect(kind(app), PurchaseNoticeKind.failed);
    });

    test('a falha velha não derruba a cobrança nova', () async {
      final first = Completer<BillingLaunch>();
      shop.onBuy = (sku, intent) => first.future;
      final app = App(
        shop,
        server,
        launchHold: const Duration(milliseconds: 30),
      );
      unawaited(app.coordinator.buy('chips_5k'));
      await settle();
      await Future<void>.delayed(const Duration(milliseconds: 60));
      shop.onBuy = (sku, intent) async => BillingLaunch.opened;
      await app.coordinator.buy('chips_5k');
      first.complete(BillingLaunch.failed);
      await settle();
      expect(app.coordinator.launchingSku, 'chips_5k');
      expect(app.coordinator.notice, isNull);
    });
  });

  group('SEC-R253-04: loja que não responde', () {
    const limit = Duration(milliseconds: 20);
    Future<void> wait() async {
      await Future<void>.delayed(const Duration(milliseconds: 50));
      await settle();
    }

    test(
      'a lista travada não trava a retomada; a resposta atrasada é ignorada',
      () async {
        shop.charge('chips_5k');
        final hang = shop.holdUnfinished = Completer<void>();
        final app = App(shop, server, storeTimeout: limit);
        await wait();
        expect(server.confirms, 0);
        shop.holdUnfinished = null;
        await app.coordinator.recover(manual: true);
        await settle();
        expect(server.balances['user-1'], 5100);
        hang.complete();
        await wait();
        expect(server.confirms, 1);
        expect(app.delivered, hasLength(1));
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      },
    );

    test('finalizar travado não trava a fila e é tentado de novo', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
      shop.charge('chips_5k');
      shop.charge('chips_15k');
      shop.holdFinish = Completer<void>();
      final app = App(shop, server, storeTimeout: limit);
      await wait();
      await wait();
      expect(server.creditsFor('user-1'), 2);
      expect(shop.finished, isEmpty);
      shop.holdFinish = null;
      await app.coordinator.recover(manual: true);
      await wait();
      expect(shop.finished, hasLength(2));
      expect(server.creditsFor('user-1'), 2);
    });

    test('o aviso de exclusão não fica esperando a loja', () async {
      shop.holdUnfinished = Completer<void>();
      final app = App(shop, server, attach: false, storeTimeout: limit);
      expect(await app.coordinator.hasUndelivered(), isFalse);
    });

    test('a cobrança aberta não tem prazo de falha', () async {
      final hang = Completer<BillingLaunch>();
      shop.onBuy = (sku, intent) => hang.future;
      final app = App(shop, server, storeTimeout: limit);
      unawaited(app.coordinator.buy('chips_5k'));
      await wait();
      expect(app.coordinator.launchingSku, 'chips_5k');
      expect(app.coordinator.notice, isNull);
    });
  });

  group('SEC-R253-05, 06 e 07', () {
    test(
      'Apple: "Pedir para comprar" negado é esquecido ao reabrir a aba',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        shop.onBuy = (sku, intent) async {
          shop.emit(
            StoreTransaction(sku: sku, state: TransactionState.pending),
          );
          return BillingLaunch.opened;
        };
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
        app.coordinator.forgetUnproven();
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
        expect(app.coordinator.hasPending, isFalse);
        expect(app.coordinator.notice, isNull);
      },
    );

    test('pendente com recibo (Google) não é esquecida', () async {
      shop.charge('chips_5k', pending: true);
      final app = App(shop, server);
      await settle();
      app.coordinator.forgetUnproven();
      expect(app.coordinator.stateOf('chips_5k'), SkuState.pending);
    });

    test('INVALID_RECEIPT repetido passa a indicar o suporte', () async {
      server.faults.addAll(<ServerFault>[
        for (var i = 0; i < 3; i++) ServerFault.invalidReceipt,
      ]);
      shop.charge('chips_5k');
      final app = App(shop, server);
      await settle();
      expect(app.coordinator.needsSupport, isFalse);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.needsSupport, isFalse);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.needsSupport, isTrue);
      await app.coordinator.recover(manual: true);
      await settle();
      expect(app.coordinator.needsSupport, isFalse);
      expect(server.balances['user-1'], 5100);
    });

    test('intentId malformado: a loja não é chamada', () async {
      server.nextIntentId = 'nao-e-uuid';
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      expect(shop.launches, isEmpty);
      expect(kind(app), PurchaseNoticeKind.refused);
      expect(app.coordinator.launchingSku, isNull);
    });

    test('a retomada do mesmo recibo não troca o aviso de creditada', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      await settle();
      expect(kind(app), PurchaseNoticeKind.credited);
      // a loja entrega de novo a mesma transação
      shop.purchases.single.closed = false;
      await app.coordinator.recover(manual: true);
      await settle();
      expect(server.confirms, 2);
      expect(kind(app), PurchaseNoticeKind.credited);
      expect(app.coordinator.notice!.chips, 5000);
      expect(app.delivered.last.isNew, isFalse);
    });

    test(
      'de outra conta que recebeu (Google) diz onde as fichas entram',
      () async {
        server.intents['a'] = 'user-2';
        final p = shop.charge('chips_5k', intentId: 'a');
        server.credited[p.proof] = 'user-2';
        final app = App(shop, server);
        await settle();
        expect(kind(app), PurchaseNoticeKind.otherAccountDelivered);
      },
    );
  });

  group('SEC-R253-08, 09 e 10', () {
    const hold = Duration(milliseconds: 30);
    Future<void> expire() =>
        Future<void>.delayed(const Duration(milliseconds: 60));
    const lateCancel = StoreTransaction(
      sku: '',
      state: TransactionState.canceled,
    );

    testWidgets(
      '08: o prazo de 3 s da conta anterior não solta a cobrança nova',
      (tester) async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server);
        await tester.pump();
        unawaited(app.coordinator.buy('chips_5k'));
        await tester.pump();
        app.coordinator.onResume(); // o app voltou: corre o prazo
        app.switchAccount('user-2');
        await tester.pump();
        unawaited(app.coordinator.buy('chips_5k'));
        await tester.pump();
        expect(app.coordinator.launchingSku, 'chips_5k');
        await tester.pump(kBillingSheetGrace + const Duration(seconds: 1));
        expect(app.coordinator.launchingSku, 'chips_5k');
        expect(app.coordinator.opening.value, isTrue);
        await tester.pump(kLaunchHold);
      },
    );

    for (final state in <TransactionState>[
      TransactionState.canceled,
      TransactionState.error,
    ]) {
      test('09: ${state.name} sem produto depois de uma cobrança vencida solta '
          'sem afirmar nada', () async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server, launchHold: hold);
        await app.coordinator.buy('chips_5k');
        await expire();
        await app.coordinator.buy('chips_15k');
        shop.emit(StoreTransaction(sku: '', state: state));
        expect(app.coordinator.launchingSku, isNull);
        expect(app.coordinator.opening.value, isFalse);
        expect(app.coordinator.notice, isNull);
        // o segundo desfecho já não tem dúvida: as duas foram respondidas
        shop.emit(lateCancel);
        expect(kind(app), PurchaseNoticeKind.canceled);
      });
    }

    test('09: respondida a vencida, o cancelamento seguinte é dito', () async {
      shop.onBuy = (sku, intent) async => BillingLaunch.opened;
      final app = App(shop, server, launchHold: hold);
      await app.coordinator.buy('chips_5k');
      await expire();
      shop.emit(lateCancel);
      expect(kind(app), PurchaseNoticeKind.canceled);
      await app.coordinator.buy('chips_15k');
      shop.emit(lateCancel);
      expect(app.coordinator.launchingSku, isNull);
      expect(kind(app), PurchaseNoticeKind.canceled);
    });

    test(
      '14: a cobrança da conta anterior não vale para a da conta nova',
      () async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        app.switchAccount('user-2');
        await settle();
        await app.coordinator.buy('chips_15k');
        shop.emit(lateCancel);
        expect(app.coordinator.launchingSku, isNull);
        expect(app.coordinator.notice, isNull);
        shop.emit(lateCancel);
        expect(kind(app), PurchaseNoticeKind.canceled);
      },
    );

    test('14: o desfecho da conta anterior não é dito à conta nova', () async {
      shop.onBuy = (sku, intent) async => BillingLaunch.opened;
      final app = App(shop, server);
      await app.coordinator.buy('chips_5k');
      app.switchAccount('user-2');
      await settle();
      shop.emit(lateCancel);
      expect(app.coordinator.notice, isNull);
    });

    test(
      '14: uma cobrança que termina não apaga a vencida sem resposta',
      () async {
        late String intent;
        shop.onBuy = (sku, id) async {
          intent = id;
          return BillingLaunch.opened;
        };
        final app = App(shop, server, launchHold: hold);
        await app.coordinator.buy('chips_5k');
        await expire();
        await app.coordinator.buy('chips_15k');
        shop.emit(shop.tx(shop.charge('chips_15k', intentId: intent)));
        await settle();
        expect(kind(app), PurchaseNoticeKind.credited);
        await app.coordinator.buy('chips_35k');
        shop.emit(lateCancel);
        expect(app.coordinator.launchingSku, isNull);
        expect(app.coordinator.notice, isNull);
      },
    );

    test(
      '14: Apple, o mesmo pacote: o cancelamento pode ser da vencida',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server, launchHold: hold);
        await app.coordinator.buy('chips_5k');
        await expire();
        await app.coordinator.buy('chips_5k');
        shop.emit(
          const StoreTransaction(
            sku: 'chips_5k',
            state: TransactionState.canceled,
          ),
        );
        expect(app.coordinator.launchingSku, isNull);
        expect(app.coordinator.notice, isNull);
      },
    );

    test(
      '14: duas vencidas: o primeiro cancelamento não diz de qual é',
      () async {
        shop.onBuy = (sku, intent) async => BillingLaunch.opened;
        final app = App(shop, server, launchHold: hold);
        await app.coordinator.buy('chips_5k');
        await expire();
        await app.coordinator.buy('chips_15k');
        await expire();
        shop.emit(lateCancel);
        expect(app.coordinator.notice, isNull);
        shop.emit(lateCancel);
        expect(kind(app), PurchaseNoticeKind.canceled);
      },
    );

    test(
      '10: "Pedir para comprar" esquecido na tela ainda avisa na exclusão',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        late String intent;
        shop.onBuy = (sku, id) async {
          intent = id;
          shop.emit(
            StoreTransaction(sku: sku, state: TransactionState.pending),
          );
          return BillingLaunch.opened;
        };
        final app = App(shop, server);
        await app.coordinator.buy('chips_5k');
        await settle();
        app.coordinator.forgetUnproven();
        expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
        expect(await app.coordinator.hasUndelivered(), isTrue);
        // o aviso é só da conta que pediu
        app.switchAccount('user-2');
        await settle();
        expect(await app.coordinator.hasUndelivered(), isFalse);
        app.switchAccount('user-1');
        await settle();
        expect(await app.coordinator.hasUndelivered(), isTrue);
        // aprovada e entregue: não há mais o que avisar
        shop.emit(shop.tx(shop.charge('chips_5k', intentId: intent)));
        await settle();
        expect(server.creditsFor('user-1'), 1);
        expect(await app.coordinator.hasUndelivered(), isFalse);
      },
    );
  });

  group('conta', () {
    test('compra de outra conta: sem saldo, sem entrega', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
      server.intents['a'] = 'user-1';
      shop.charge('chips_5k', intentId: 'a');
      server.account = 'user-2';
      final app = App(shop, server, account: 'user-2');
      await settle();
      expect(kind(app), PurchaseNoticeKind.otherAccount);
      expect(app.delivered, isEmpty);
      expect(server.balances['user-2'], 200);
      expect(shop.finished, isEmpty);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.foreign);
    });

    test('a conta dona recebe depois de voltar', () async {
      shop = FakeStore(store: PurchaseStoreKind.apple);
      server = FakePurchaseServer(shop);
      server.intents['a'] = 'user-1';
      shop.charge('chips_5k', intentId: 'a');
      server.account = 'user-2';
      final app = App(shop, server, account: 'user-2');
      await settle();
      app.switchAccount('user-1');
      await settle();
      expect(server.creditsFor('user-1'), 1);
      expect(app.delivered.single.accountId, 'user-1');
      expect(shop.finished, hasLength(1));
    });

    test(
      'conta trocada com o recibo a caminho: saldo não vale para a nova',
      () async {
        shop = FakeStore(store: PurchaseStoreKind.apple);
        server = FakePurchaseServer(shop);
        server.holdConfirm = Completer<void>();
        final app = App(shop, server);
        final p = shop.charge('chips_5k', intentId: 'x');
        shop.emit(shop.tx(p));
        await settle();
        // o pedido saiu pela conta 1 (o JWT é o dela); a sessão troca antes da resposta
        app.accountId = 'user-2';
        app.session.changed();
        server.holdConfirm!.complete();
        await settle();
        expect(app.delivered, isEmpty);
        expect(app.coordinator.notice, isNull);
      },
    );

    test('sem conta pronta nada é consultado nem enviado', () async {
      shop.charge('chips_5k');
      final app = App(shop, server, account: null);
      await settle();
      expect(server.requests, isEmpty);
      app.switchAccount('user-1');
      await settle();
      expect(server.creditsFor('user-1'), 1);
    });
  });

  group('ciclo de vida', () {
    test('sem o lobby na tela não há retomada nem espera', () async {
      shop.charge('chips_5k');
      final app = App(shop, server, attach: false);
      app.coordinator.onResume();
      await settle();
      expect(server.confirms, 0);
    });

    test('a última saída do lobby cancela a espera', () async {
      server.faults.add(ServerFault.offline);
      shop.charge('chips_5k');
      final app = App(
        shop,
        server,
        retries: const <Duration>[Duration(milliseconds: 20)],
      );
      await settle();
      app.detach!();
      await Future<void>.delayed(const Duration(milliseconds: 50));
      await settle();
      expect(server.confirms, 1);
    });

    test('a loja fora do ar na retomada tenta de novo', () async {
      shop.charge('chips_5k');
      shop.failUnfinished = true;
      final app = App(
        shop,
        server,
        retries: const <Duration>[Duration(milliseconds: 20)],
      );
      await settle();
      shop.failUnfinished = false;
      await Future<void>.delayed(const Duration(milliseconds: 50));
      await settle();
      expect(app.delivered, hasLength(1));
    });

    test('aviso de compra pendente antes de excluir a conta', () async {
      final app = App(shop, server, attach: false);
      expect(await app.coordinator.hasUndelivered(), isFalse);
      server.pendingOffers = <Map<String, Object>>[
        <String, Object>{'sku': 'chips_5k', 'chips': 5000},
      ];
      expect(await app.coordinator.hasUndelivered(), isTrue);
      server.pendingOffers = <Map<String, Object>>[];
      shop.charge('chips_5k', pending: true);
      expect(await app.coordinator.hasUndelivered(), isTrue);
    });

    test('a liberação atrasada avisa a tela', () async {
      final app = App(shop, server, gate: FakeAgeGate(cleared: false));
      var changes = 0;
      app.coordinator.addListener(() => changes++);
      app.gate.cleared = true;
      expect(changes, 1);
      app.coordinator.ageGate = const ClosedPurchaseAgeGate();
      expect(app.coordinator.ageGate.cleared, isFalse);
      app.gate.cleared = false;
      expect(changes, 2);
    });
  });
}
