/// Lembrete de pagamento pendente na Apple (P-657, `docs/05` §4.10.6): sobrevive a fechar o app,
/// vence em 24 h, é por conta, some com a conta excluída e nunca decide nada da compra.
library;

import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/pending_reminders.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';

import '../../support/purchase_fakes.dart';
import '../../support/shop_fakes.dart' show authedFor;

class _Session extends ChangeNotifier {
  void changed() => notifyListeners();
}

/// O que sobrevive ao app fechado: a nota no cofre e o relógio.
class _Device {
  String? note;
  DateTime time = DateTime(2026, 12, 26, 10);
  int writes = 0;
  bool failReads = false;

  Future<String?> read() async {
    if (failReads) throw StateError('cofre bloqueado');
    return note;
  }

  Future<void> write(String? value) async {
    writes++;
    note = value;
  }

  void pass(Duration d) => time = time.add(d);

  List<dynamic> get entries =>
      note == null ? <dynamic>[] : jsonDecode(note!) as List<dynamic>;
}

/// Um "app aberto" sobre o mesmo aparelho, loja e servidor.
class _App {
  _App(
    this.device,
    this.shop,
    this.server, {
    String? account = 'user-1',
    Duration launchHold = kLaunchHold,
  }) : accountId = account {
    coordinator = PurchaseCoordinator(
      api: PurchaseApi(authedFor(server)),
      store: shop.store,
      billing: () => shop,
      accountId: () => accountId,
      session: session,
      ageGate: FakeAgeGate(),
      retries: const <Duration>[],
      launchHold: launchHold,
      readReminders: device.read,
      writeReminders: device.write,
      accountDeleted: () => deleted,
      now: () => device.time,
    );
    addTearDown(close);
    coordinator.attach();
  }

  final _Device device;
  final FakeStore shop;
  final FakePurchaseServer server;
  final _Session session = _Session();
  String? accountId;
  bool deleted = false;
  bool _closed = false;
  late final PurchaseCoordinator coordinator;

  void close() {
    if (_closed) return;
    _closed = true;
    coordinator.dispose();
  }

  Future<void> switchAccount(String? id, {bool removed = false}) async {
    deleted = removed;
    accountId = id;
    if (id != null) server.account = id;
    session.changed();
    await _settle();
  }

  Future<bool> get undelivered => coordinator.hasUndelivered();
  bool get reminded => coordinator.hasPendingReminder;
}

Future<void> _settle() async {
  for (var i = 0; i < 60; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}

void main() {
  late _Device device;
  late FakeStore shop;
  late FakePurchaseServer server;

  setUp(() {
    device = _Device();
    shop = FakeStore(store: PurchaseStoreKind.apple);
    server = FakePurchaseServer(shop);
    // "Pedir para comprar": só o produto, sem número de transação
    shop.onBuy = (sku, intent) async {
      shop.emit(StoreTransaction(sku: sku, state: TransactionState.pending));
      return BillingLaunch.opened;
    };
  });

  Future<_App> open({String? account = 'user-1'}) async {
    final app = _App(device, shop, server, account: account);
    await _settle();
    return app;
  }

  Future<_App> ask({String sku = 'chips_5k', _App? on}) async {
    final app = on ?? await open();
    await app.coordinator.buy(sku);
    await _settle();
    return app;
  }

  /// O responsável aprova: a transação aparece na loja, na abertura [intent].
  Future<void> approve({String sku = 'chips_5k', int intent = 1}) async {
    shop.emit(shop.tx(shop.charge(sku, intentId: intentIdOf(intent))));
    await _settle();
  }

  group('fechar e reabrir', () {
    test(
      'o aviso continua e a exclusão avisa; o pacote não fica preso',
      () async {
        final before = await ask();
        expect(before.reminded, isTrue);
        before.close();

        final after = await open();
        expect(after.reminded, isTrue);
        expect(await after.undelivered, isTrue);
        expect(after.coordinator.stateOf('chips_5k'), SkuState.none);
        await ask(on: after);
        expect(shop.launches, hasLength(2));
      },
    );

    test(
      'aprovada com o app fechado: credita na volta e o aviso sai',
      () async {
        (await ask()).close();
        shop.charge('chips_5k', intentId: intentIdOf(1));

        final after = await open();
        expect(server.creditsFor('user-1'), 1);
        expect(after.reminded, isFalse);
        expect(await after.undelivered, isFalse);
        expect(device.note, isNull);
      },
    );

    test(
      'só o identificador da conta, o produto e a hora ficam no aparelho',
      () async {
        await ask();
        expect(device.entries, <dynamic>[
          <String, Object>{
            'a': 'user-1',
            's': 'chips_5k',
            't': device.time.millisecondsSinceEpoch,
          },
        ]);
      },
    );
  });

  group('prazo de 24 h', () {
    test('vale até 23h59 e some às 24 h, também do aparelho', () async {
      final app = await ask();
      app.coordinator.forgetUnproven();
      device.pass(const Duration(hours: 23, minutes: 59));
      expect(app.reminded, isTrue);
      expect(await app.undelivered, isTrue);
      device.pass(const Duration(minutes: 1));
      expect(app.reminded, isFalse);
      expect(await app.undelivered, isFalse);
      app.close();
      await open();
      expect(device.note, isNull);
    });

    test('um pedido novo do mesmo pacote conta o prazo dele', () async {
      final app = await ask();
      device.pass(const Duration(hours: 20));
      app.coordinator.forgetUnproven();
      await ask(on: app);
      device.pass(const Duration(hours: 10));
      expect(app.reminded, isTrue);
      app.coordinator.forgetUnproven(); // reabrir a aba apaga o vencido
      await _settle();
      expect(device.entries, hasLength(1));
    });

    test('relógio atrasado não faz o aviso durar para sempre', () async {
      final app = await ask();
      device.pass(const Duration(minutes: -4));
      expect(app.reminded, isTrue);
      device.pass(const Duration(days: -30));
      expect(app.reminded, isFalse);
    });
  });

  group('é só aviso', () {
    test('não credita, não finaliza e não manda nada ao servidor', () async {
      (await ask()).close();
      final after = await open();
      expect(after.reminded, isTrue);
      expect(server.confirms, 0);
      expect(shop.finished, isEmpty);
    });

    test('cancelar ou falhar outra cobrança não apaga o aviso', () async {
      final app = await ask();
      app.coordinator.forgetUnproven();
      for (final state in <TransactionState>[
        TransactionState.canceled,
        TransactionState.error,
      ]) {
        shop.onBuy = (sku, intent) async {
          shop.emit(StoreTransaction(sku: sku, state: state));
          return BillingLaunch.opened;
        };
        await ask(on: app);
        expect(app.reminded, isTrue, reason: state.name);
      }
    });

    test(
      'recibo sem resposta: vale o aviso de conferência; creditada, sai',
      () async {
        final app = await ask();
        server.faults.add(ServerFault.offline);
        await approve();
        expect(app.coordinator.hasConfirming, isTrue);
        expect(app.reminded, isFalse);
        expect(device.entries, hasLength(1));
        await app.coordinator.recover(manual: true);
        await _settle();
        expect(server.creditsFor('user-1'), 1);
        expect(app.reminded, isFalse);
        expect(device.note, isNull);
      },
    );

    for (final (name, prepare) in <(String, void Function(String proof))>[
      ('recusada', (p) => server.rejected.add(p)),
      ('reembolsada', (p) => server.refunded.add(p)),
    ]) {
      test('$name é desfecho: o aviso sai', () async {
        final app = await ask();
        final p = shop.charge('chips_5k', intentId: intentIdOf(1));
        prepare(p.proof);
        shop.emit(shop.tx(p));
        await _settle();
        expect(app.reminded, isFalse);
        expect(device.note, isNull);
      });
    }

    test('dois pedidos do mesmo pacote: uma entrega tira um', () async {
      final app = await ask();
      app.coordinator.forgetUnproven();
      await ask(on: app);
      await approve();
      expect(device.entries, hasLength(1));
      expect(await app.undelivered, isTrue);
      await approve(intent: 2);
      expect(device.note, isNull);
    });
  });

  group('por conta', () {
    test('trocar de conta esconde; voltar mostra', () async {
      final app = await ask();
      await app.switchAccount('user-2');
      expect(app.reminded, isFalse);
      expect(await app.undelivered, isFalse);
      app.close();
      final other = await open(account: 'user-2');
      expect(other.reminded, isFalse);
      await other.switchAccount('user-1');
      expect(other.reminded, isTrue);
    });

    test('pendência que chega depois da troca é da conta que pediu', () async {
      final answer = Completer<void>();
      shop.onBuy = (sku, intent) async {
        await answer.future;
        shop.emit(StoreTransaction(sku: sku, state: TransactionState.pending));
        return BillingLaunch.opened;
      };
      final app = await open();
      unawaited(app.coordinator.buy('chips_5k'));
      await _settle();
      await app.switchAccount('user-2');
      answer.complete();
      await _settle();
      expect(app.reminded, isFalse);
      expect(app.coordinator.stateOf('chips_5k'), SkuState.none);
      await app.switchAccount('user-1');
      expect(app.reminded, isTrue);
    });

    test(
      'aprovada com outra conta aberta: sai o aviso de quem pediu',
      () async {
        final app = await ask();
        await app.switchAccount('user-2');
        await approve();
        expect(server.creditsFor('user-2'), 0);
        expect(device.note, isNull);
      },
    );

    test('excluir a conta apaga o lembrete dela, e só o dela', () async {
      final app = await ask();
      await app.switchAccount('user-2');
      await ask(on: app, sku: 'chips_15k');
      await app.switchAccount(null, removed: true);
      expect(
        device.entries.map((e) => (e as Map<String, dynamic>)['a']),
        <String>['user-1'],
      );
    });

    test('pendência que chega depois da exclusão não é guardada', () async {
      final answer = Completer<void>();
      shop.onBuy = (sku, intent) async {
        await answer.future;
        shop.emit(StoreTransaction(sku: sku, state: TransactionState.pending));
        return BillingLaunch.opened;
      };
      final app = await open();
      unawaited(app.coordinator.buy('chips_5k'));
      await _settle();
      await app.switchAccount(null, removed: true);
      answer.complete();
      await _settle();
      expect(device.note, isNull);
    });

    test('perder a sessão sem excluir não apaga nem mostra a outro', () async {
      final app = await ask();
      await app.switchAccount(null);
      expect(app.reminded, isFalse);
      expect(device.entries, hasLength(1));
      await app.switchAccount('user-3');
      expect(app.reminded, isFalse);
    });
  });

  group('dado corrompido', () {
    for (final raw in <String>[
      '',
      'xx{',
      '{"a":"user-1"}',
      '7',
      'null',
      '[null,1,"x",[],{}]',
      '[{"a":1,"s":"chips_5k","t":0},{"a":"user-1","s":"chips_5k","t":"ontem"}]',
      '[{"a":"","s":"","t":1}]',
    ]) {
      test('ignora $raw e a loja segue', () async {
        device.note = raw;
        final app = await open();
        expect(app.reminded, isFalse);
        expect(await app.undelivered, isFalse);
        await ask(on: app);
        expect(app.reminded, isTrue);
        expect(device.entries, hasLength(1));
      });
    }

    test('entrada boa no meio de lixo continua valendo', () async {
      device.note = jsonEncode(<Object?>[
        null,
        <String, Object>{'a': 'user-1'},
        <String, Object>{
          'a': 'user-1',
          's': 'chips_5k',
          't': device.time.millisecondsSinceEpoch,
        },
      ]);
      expect((await open()).reminded, isTrue);
      expect(device.entries, hasLength(1));
    });

    test(
      'cofre que falha na leitura não é sobrescrito e é lido depois',
      () async {
        (await ask()).close();
        final kept = device.note;
        device.failReads = true;
        final app = await open();
        expect(app.reminded, isFalse);
        await ask(on: app, sku: 'chips_15k');
        expect(device.note, kept);
        expect(app.reminded, isTrue);
        device.failReads = false;
        app.coordinator.forgetUnproven(); // abrir a aba relê o cofre
        await _settle();
        expect(device.entries, hasLength(2));
      },
    );

    test('lista enorme é cortada', () async {
      device.note = jsonEncode(<Object>[
        for (var i = 0; i < 500; i++)
          <String, Object>{
            'a': 'user-1',
            's': 'sku-$i',
            't': device.time.millisecondsSinceEpoch,
          },
      ]);
      await open();
      expect(device.entries.length, lessThanOrEqualTo(20));
    });
  });

  group('Google não muda', () {
    setUp(() {
      shop = FakeStore();
      server = FakePurchaseServer(shop);
      shop.onBuy = (sku, intent) async {
        shop.emit(StoreTransaction(sku: sku, state: TransactionState.pending));
        return BillingLaunch.opened;
      };
    });

    test('pendência sem recibo não vai ao aparelho nem vira aviso', () async {
      final app = await ask();
      app.coordinator.forgetUnproven();
      expect(app.reminded, isFalse);
      expect(await app.undelivered, isTrue);
      device.pass(const Duration(days: 2));
      expect(await app.undelivered, isTrue);
      expect(device.writes, 0);
      app.close();
      expect(await (await open()).undelivered, isFalse);
    });
  });

  test('o prazo é o do "Pedir para comprar"', () {
    expect(kPendingReminderLife, const Duration(hours: 24));
  });
}
