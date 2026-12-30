/// Aba Fichas da Loja (M4-T40, `docs/05` §4.10): textos antes dos botões (`02` §8.8), preço da
/// loja, cada estado e a tela em 360×640 com texto 1,3 e no iPad.
library;

import 'dart:async';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/content_width.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/shop/chips_controller.dart';
import 'package:limiar/features/shop/chips_texts.dart';
import 'package:limiar/features/shop/seller_info.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';
import 'package:limiar/features/shop/shop_screen.dart';

import '../../support/purchase_fakes.dart';
import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

const List<(String, Size, double)> kScreens = <(String, Size, double)>[
  ('360×640 texto 1,3', Size(360, 640), 1.3),
  ('360×640', Size(360, 640), 1),
  ('iPad 744×1133 texto 1,3', Size(744, 1133), 1.3),
  ('iPad 1032×1376', Size(1032, 1376), 1),
];

/// A aba Fichas como o app a monta.
class Rig {
  Rig({
    PurchaseStoreKind store = PurchaseStoreKind.google,
    this.guest = true,
    bool cleared = true,
    DateTime Function()? now,
  }) : shop = FakeStore(store: store),
       gate = FakeAgeGate(cleared: cleared) {
    server = FakePurchaseServer(shop);
    coordinator = PurchaseCoordinator(
      api: PurchaseApi(authedFor(server)),
      store: store,
      billing: () => shop,
      accountId: () => 'user-1',
      ageGate: gate,
      retries: const <Duration>[],
      now: now,
    );
    detach = coordinator.attach();
    controller = ChipsController(
      api: PurchaseApi(authedFor(server)),
      coordinator: coordinator,
      isGuest: () => guest,
      openUrl: (url) {
        opened.add(url);
        return onOpen();
      },
    );
    final shopClient = authedFor(FakeShopServer());
    equipped = EquippedStore();
    wallet = WalletStore(api: ProfileApi(shopClient));
    cosmetics = ShopController(
      api: ShopApi(shopClient),
      equipped: equipped,
      wallet: wallet,
    );
  }

  /// Endereços pedidos ao navegador falso, e o que ele responde.
  final List<Uri> opened = <Uri>[];
  Future<bool> Function() onOpen = () async => true;
  final FakeStore shop;
  final FakeAgeGate gate;
  bool guest;
  late final FakePurchaseServer server;
  late final PurchaseCoordinator coordinator;
  late final ChipsController controller;
  late final EquippedStore equipped;
  late final WalletStore wallet;
  late final ShopController cosmetics;
  late final VoidCallback detach;

  void dispose() {
    detach();
    controller.dispose();
    coordinator.dispose();
    cosmetics.dispose();
    wallet.dispose();
    equipped.dispose();
  }
}

Future<void> settle(WidgetTester tester) async {
  for (var i = 0; i < 6; i++) {
    await tester.pump(const Duration(milliseconds: 10));
  }
}

Future<void> show(
  WidgetTester tester,
  Rig rig, {
  Size size = const Size(360, 640),
  double textScale = 1,
  bool openTab = true,
}) async {
  useScreen(tester, logical: size, dpr: 2, textScale: textScale);
  addTearDown(rig.dispose);
  await tester.pumpWidget(
    screenHarness(ShopScreen(controller: rig.cosmetics, chips: rig.controller)),
  );
  await settle(tester);
  if (openTab) {
    await tester.tap(find.byKey(const Key('shop-tab-chips')));
    await settle(tester);
  }
}

Future<void> tapKey(WidgetTester tester, String key) async {
  final finder = find.byKey(Key(key));
  await tester.ensureVisible(finder);
  await tester.pump();
  await tester.tap(finder);
  await settle(tester);
}

double topOf(WidgetTester tester, Finder f) => tester.getTopLeft(f).dy;

void expectText(String text) =>
    expect(find.text(text, skipOffstage: false), findsOneWidget, reason: text);

void expectFits(WidgetTester tester, Size size) {
  expect(tester.takeException(), isNull);
  for (final e in find.byType(PixelPanel).evaluate()) {
    expect(e.size!.width, lessThanOrEqualTo(size.width));
    expect(e.size!.width, lessThanOrEqualTo(kMaxContentWidthDp));
  }
}

void main() {
  setUpAll(loadAppFonts);

  testWidgets(
    'a Loja abre na aba Mesa; fichas só por toque e nada antes disso',
    (tester) async {
      final rig = Rig();
      await show(tester, rig, openTab: false);
      expect(find.byKey(const Key('shop-tab-chips')), findsOneWidget);
      expect(find.byKey(const Key('shop-item-theme_graphite')), findsOneWidget);
      expect(find.byKey(const Key('chips-terms')), findsNothing);
      expect(rig.server.requests, isEmpty);
      await tapKey(tester, 'shop-tab-chips');
      expect(find.byKey(const Key('chips-terms')), findsOneWidget);
      await tester.tap(find.text('Mesas'));
      await settle(tester);
      expect(find.byKey(const Key('chips-terms')), findsNothing);
    },
  );

  testWidgets('sem compra ligada a aba não aparece', (tester) async {
    final rig = Rig();
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    addTearDown(rig.dispose);
    await tester.pumpWidget(
      screenHarness(ShopScreen(controller: rig.cosmetics)),
    );
    await settle(tester);
    expect(find.byKey(const Key('shop-tab-chips')), findsNothing);
  });

  testWidgets('os textos obrigatórios vêm antes dos botões (02 §8.8)', (
    tester,
  ) async {
    final rig = Rig();
    await show(tester, rig);
    final firstBuy = topOf(tester, find.byKey(const Key('chips-buy-chips_5k')));
    for (final text in <String>[
      kVirtualNotice,
      kAdultNotice,
      guestNotice(PurchaseStoreKind.google),
      kRefundNotice,
      refundStoreNotice(PurchaseStoreKind.google),
      kTermsButton,
      'Suporte: $kSupportEmail',
      'Vendedor: $kSellerName',
    ]) {
      expectText(text);
      expect(
        topOf(tester, find.text(text, skipOffstage: false)),
        lessThan(firstBuy),
        reason: text,
      );
    }
  });

  testWidgets('pacotes: quantidade exata e o preço que a loja devolveu', (
    tester,
  ) async {
    final rig = Rig();
    rig.shop.prices = <String, String>{
      'chips_5k': 'US\$ 0.99',
      'chips_35k': '€ 4,99',
      'chips_80k': 'R\$ 123,45',
    };
    await show(tester, rig);
    for (final q in <String>['5.000', '15.000', '35.000', '80.000']) {
      expectText('$q fichas');
    }
    expectText('US\$ 0.99');
    expectText('€ 4,99');
    expectText('R\$ 123,45');
    // o que a loja não conhece não tem preço nem compra
    expect(
      find.byKey(const Key('chips-price-chips_15k'), skipOffstage: false),
      findsNothing,
    );
    expectText(kChipsUnavailableInStore);
    await tapKey(tester, 'chips-buy-chips_15k');
    expect(rig.shop.launches, isEmpty);
  });

  testWidgets('conta salva não vê o aviso de convidado; textos da Apple', (
    tester,
  ) async {
    final rig = Rig(store: PurchaseStoreKind.apple, guest: false);
    await show(tester, rig);
    expect(find.byKey(const Key('chips-guest')), findsNothing);
    expectText(refundStoreNotice(PurchaseStoreKind.apple));
  });

  testWidgets('convidado na Apple: o aviso fala em Game Center', (
    tester,
  ) async {
    final rig = Rig(store: PurchaseStoreKind.apple);
    await show(tester, rig);
    expectText(guestNotice(PurchaseStoreKind.apple));
  });

  testWidgets('copiar o endereço dos Termos e do suporte', (tester) async {
    final copied = <String>[];
    tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
      SystemChannels.platform,
      (call) async {
        if (call.method == 'Clipboard.setData') {
          copied.add(
            (call.arguments as Map<Object?, Object?>)['text']! as String,
          );
        }
        return null;
      },
    );
    addTearDown(
      () => tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
        SystemChannels.platform,
        null,
      ),
    );
    final rig = Rig();
    await show(tester, rig);
    // o endereço dos Termos só aparece para copiar se o navegador não abrir
    rig.onOpen = () async => false;
    await tapKey(tester, 'chips-terms-open');
    await tapKey(tester, 'chips-copy-terms');
    await tapKey(tester, 'chips-copy-support');
    expect(copied, <String>[kTermsUrl, kSupportEmail]);
    expect(find.text('Copiado', skipOffstage: false), findsNWidgets(2));
  });

  testWidgets('comprar: abrindo, confirmada com o número do servidor', (
    tester,
  ) async {
    final rig = Rig();
    await show(tester, rig);
    rig.server.holdIntent = Completer<void>();
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText('Abrindo...');
    // enquanto abre, outro pacote não abre
    await tapKey(tester, 'chips-buy-chips_15k');
    rig.server.holdIntent!.complete();
    await settle(tester);
    expect(rig.server.intentCalls, 1);
    expectText('Compra confirmada: +5.000 fichas.');
    expect(find.text('Abrindo...', skipOffstage: false), findsNothing);
  });

  testWidgets('dívida abatida aparece no aviso da compra', (tester) async {
    final rig = Rig();
    await show(tester, rig);
    rig.server.nextConfirm = <String, Object?>{
      'status': 'credited',
      'chips': 5000,
      'debtPaid': 1200,
      'balance': 3900,
      'finish': true,
    };
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText(
      'Compra confirmada: +5.000 fichas. 1.200 fichas abateram sua dívida de fichas.',
    );
  });

  testWidgets('cancelada e falhou', (tester) async {
    final rig = Rig();
    await show(tester, rig);
    rig.shop.onBuy = (sku, intent) async {
      rig.shop.emit(
        const StoreTransaction(sku: '', state: TransactionState.canceled),
      );
      return BillingLaunch.opened;
    };
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText(kCanceledNotice);
    rig.shop.onBuy = (sku, intent) async => BillingLaunch.failed;
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText(kFailedNotice);
    expect(find.text(kCanceledNotice, skipOffstage: false), findsNothing);
  });

  testWidgets('pagamento pendente: aviso e pacote sem compra', (tester) async {
    final rig = Rig();
    await show(tester, rig);
    rig.shop.onBuy = (sku, intent) async {
      final p = rig.shop.charge(sku, intentId: intent, pending: true);
      scheduleMicrotask(() => rig.shop.emit(rig.shop.tx(p)));
      return BillingLaunch.opened;
    };
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText(kPendingNotice);
    expectText('Pagamento pendente');
    await tapKey(tester, 'chips-buy-chips_5k');
    expect(rig.shop.launches, hasLength(1));
  });

  testWidgets('em conferência: conferir agora resolve', (tester) async {
    final rig = Rig();
    await show(tester, rig);
    rig.server.faults.add(ServerFault.offline);
    await tapKey(tester, 'chips-buy-chips_5k');
    expectText(kConfirmingNotice);
    expectText('Em conferência');
    await tapKey(tester, 'chips-confirm-now');
    expect(find.text(kConfirmingNotice, skipOffstage: false), findsNothing);
    expectText('Compra confirmada: +5.000 fichas.');
  });

  testWidgets('recusada e de outra conta', (tester) async {
    final rig = Rig(store: PurchaseStoreKind.apple);
    final p = rig.shop.charge('chips_5k');
    rig.server.rejected.add(p.proof);
    rig.server.intents['z'] = 'user-2';
    rig.shop.charge('chips_15k', intentId: 'z');
    await show(tester, rig);
    expectText(rejectedNotice(PurchaseStoreKind.apple));
    expectText(kOtherAccountNotice);
    expect(
      find.text('Indisponível por enquanto', skipOffstage: false),
      findsNWidgets(2),
    );
    await tapKey(tester, 'chips-buy-chips_5k');
    await tapKey(tester, 'chips-buy-chips_15k');
    expect(rig.shop.launches, isEmpty);
  });

  testWidgets('recusa por dívida usa o texto do app e relê o estado', (
    tester,
  ) async {
    final rig = Rig();
    await show(tester, rig);
    rig.server
      ..refuseIntent = (409, 'CHIP_DEBT', <String, Object?>{'chipDebt': 1200})
      ..reason = 'CHIP_DEBT'
      ..chipDebt = 1200;
    await tapKey(tester, 'chips-buy-chips_5k');
    expect(find.text('recado CHIP_DEBT', skipOffstage: false), findsNothing);
    expectText(kDebtNotice);
    expectText(debtRemaining(1200));
    expect(rig.shop.launches, isEmpty);
  });

  test('CHIP_DEBT ignora a message do servidor (P-784)', () {
    expect(
      refusalText(
        const PurchaseNotice(
          PurchaseNoticeKind.refused,
          code: 'CHIP_DEBT',
          message: 'Há fichas a devolver de um reembolso.',
        ),
      ),
      kDebtNotice,
    );
  });

  testWidgets('textos de reembolsada e de outra conta (SEC-R253-05)', (
    tester,
  ) async {
    final rig = Rig();
    final p = rig.shop.charge('chips_5k');
    rig.server.refunded.add(p.proof);
    await show(tester, rig);
    expectText('Essa compra foi cancelada ou reembolsada.');
  });

  testWidgets('outra conta sem crédito manda ao suporte', (tester) async {
    final rig = Rig();
    rig.server.intents['z'] = 'user-2';
    rig.shop.charge('chips_5k', intentId: 'z');
    await show(tester, rig);
    expectText('Essa compra é de outra conta do Limiar. Fale com o suporte.');
  });

  testWidgets('recusada da Apple: ENTENDI finaliza e libera (SEC-R253-01)', (
    tester,
  ) async {
    final rig = Rig(store: PurchaseStoreKind.apple);
    rig.server.appleFinishesRefusals = true;
    final p = rig.shop.charge('chips_5k');
    rig.server.rejected.add(p.proof);
    await show(tester, rig, textScale: 1.3);
    expectText(rejectedNotice(PurchaseStoreKind.apple));
    expect(rig.shop.finished, isEmpty);
    await tapKey(tester, 'chips-ack-rejected');
    expect(rig.shop.finished, <String>[p.proof]);
    expect(
      find.text(rejectedNotice(PurchaseStoreKind.apple), skipOffstage: false),
      findsNothing,
    );
    await tapKey(tester, 'chips-buy-chips_5k');
    expect(rig.shop.launches, hasLength(1));
  });

  testWidgets('o recado da recusada aparece com a venda desligada', (
    tester,
  ) async {
    final rig = Rig(store: PurchaseStoreKind.apple)
      ..server.reason = 'PURCHASES_DISABLED'
      ..server.appleFinishesRefusals = true;
    final p = rig.shop.charge('chips_5k');
    rig.server.rejected.add(p.proof);
    await show(tester, rig);
    expect(find.byKey(const Key('chips-ack-rejected')), findsOneWidget);
  });

  testWidgets('INVALID_RECEIPT repetido mostra o suporte', (tester) async {
    final rig = Rig();
    rig.server.faults.addAll(<ServerFault>[
      for (var i = 0; i < 9; i++) ServerFault.invalidReceipt,
    ]);
    rig.shop.charge('chips_5k');
    await show(tester, rig);
    expectText(kConfirmingNotice);
    while (rig.server.confirms < kInvalidReceiptTries) {
      expect(find.text(kConfirmingSupport, skipOffstage: false), findsNothing);
      await tapKey(tester, 'chips-confirm-now');
    }
    expectText(kConfirmingSupport);
  });

  testWidgets(
    '"Pedir para comprar": o pacote volta na aba e o aviso fica 24 h',
    (tester) async {
      var now = DateTime(2026, 12, 26, 10);
      final rig = Rig(store: PurchaseStoreKind.apple, now: () => now);
      rig.shop.onBuy = (sku, intent) async {
        rig.shop.emit(
          StoreTransaction(sku: sku, state: TransactionState.pending),
        );
        return BillingLaunch.opened;
      };
      Future<void> reopen() async {
        await tester.tap(find.text('Mesas'));
        await settle(tester);
        await tester.tap(find.byKey(const Key('shop-tab-chips')));
        await settle(tester);
      }

      await show(tester, rig);
      await tapKey(tester, 'chips-buy-chips_5k');
      expectText('Pagamento pendente');
      expectText(kPendingReminderNotice);
      await reopen();
      // só o aviso, uma vez: o pacote está livre
      expect(
        find.text('Pagamento pendente', skipOffstage: false),
        findsNothing,
      );
      expectText(kPendingNotice);
      expectText(kPendingReminderNotice);
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.shop.launches, hasLength(2));

      now = now.add(const Duration(hours: 24));
      await reopen();
      expect(find.text(kPendingNotice, skipOffstage: false), findsNothing);
      expect(
        find.text(kPendingReminderNotice, skipOffstage: false),
        findsNothing,
      );
    },
  );

  testWidgets('pendente do Google não ganha o aviso da Apple', (tester) async {
    final rig = Rig();
    rig.server.pendingOffers = <Map<String, Object>>[
      <String, Object>{'sku': 'chips_5k', 'chips': 5000},
    ];
    await show(tester, rig);
    expectText(kPendingNotice);
    expect(
      find.text(kPendingReminderNotice, skipOffstage: false),
      findsNothing,
    );
  });

  testWidgets('loja que não responde aos preços vira "sem loja"', (
    tester,
  ) async {
    final rig = Rig()..shop.holdProducts = Completer<void>();
    await show(tester, rig);
    expectText(kChipsLoading);
    await tester.pump(kStoreCallLimit);
    await settle(tester);
    expectText(kChipsNoStore);
    rig.shop.holdProducts!.complete();
    await settle(tester);
    expectText(kChipsNoStore);
  });

  group('impedimentos', () {
    testWidgets('sem rede: tentar de novo', (tester) async {
      final rig = Rig()..server.offersDown = true;
      await show(tester, rig);
      expectText(kChipsNetwork);
      rig.server.offersDown = false;
      await tapKey(tester, 'chips-retry');
      expect(find.byKey(const Key('chips-terms')), findsOneWidget);
    });

    testWidgets('venda desligada: sem pacotes', (tester) async {
      final rig = Rig()..server.reason = 'PURCHASES_DISABLED';
      await show(tester, rig);
      expectText(kChipsDisabled);
      expect(find.byKey(const Key('chips-terms')), findsOneWidget);
      expect(
        find.byKey(const Key('chips-pack-chips_5k'), skipOffstage: false),
        findsNothing,
      );
    });

    testWidgets('sem a loja do aparelho', (tester) async {
      final rig = Rig()..shop.available = false;
      await show(tester, rig);
      expectText(kChipsNoStore);
      expect(find.byKey(const Key('chips-retry')), findsOneWidget);
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.server.intentCalls, 0);
      rig.shop.available = true;
      await tapKey(tester, 'chips-retry');
      expect(find.text(kChipsNoStore, skipOffstage: false), findsNothing);
    });

    testWidgets('a loja falha ao dar os preços', (tester) async {
      final rig = Rig()..shop.failProducts = true;
      await show(tester, rig);
      expectText(kChipsNoStore);
    });

    testWidgets('idade: recado, sugestão da Play Store e conferir de novo', (
      tester,
    ) async {
      final rig = Rig(cleared: false);
      await show(tester, rig);
      expectText(ageNotice(PurchaseStoreKind.google));
      expect(ageNotice(PurchaseStoreKind.google), contains('Play Store'));
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.server.intentCalls, 0);

      rig.gate.holdRecheck = Completer<void>();
      await tapKey(tester, 'chips-recheck-age');
      expectText(kAgeChecking);
      expectText('Conferindo...');
      rig.gate.holdRecheck!.complete();
      await settle(tester);
      expect(rig.gate.rechecks, 1);
      expect(
        find.text(ageNotice(PurchaseStoreKind.google), skipOffstage: false),
        findsNothing,
      );
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.server.intentCalls, 1);
    });

    testWidgets('idade na Apple: sem falar de Play Store', (tester) async {
      final rig = Rig(store: PurchaseStoreKind.apple, cleared: false);
      await show(tester, rig);
      expectText(kAgeNotice);
      expect(
        find.textContaining('Play Store', skipOffstage: false),
        findsNothing,
      );
      rig.gate.recheckResult = false;
      await tapKey(tester, 'chips-recheck-age');
      expectText(kAgeNotice);
    });

    testWidgets('sentado: nunca vende', (tester) async {
      final rig = Rig()..server.reason = 'SEATED';
      await show(tester, rig);
      expectText(kSeatedNotice);
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.server.intentCalls, 0);
    });

    testWidgets('sentado no app, mesmo com o servidor liberando', (
      tester,
    ) async {
      final rig = Rig()..coordinator.atTable = () => true;
      await show(tester, rig);
      expectText(kSeatedNotice);
      await tapKey(tester, 'chips-buy-chips_5k');
      expect(rig.server.intentCalls, 0);
    });

    testWidgets('suspensa', (tester) async {
      final rig = Rig()..server.reason = 'PURCHASES_SUSPENDED';
      await show(tester, rig);
      expectText(kSuspendedNotice);
    });

    testWidgets('limite: data em que libera, sem contagem', (tester) async {
      final release = DateTime(2027, 1, 3, 14, 5).millisecondsSinceEpoch;
      final rig = Rig()
        ..server.reason = 'PURCHASE_LIMIT'
        ..server.nextAvailableAt = release;
      await show(tester, rig);
      expectText(kLimitNotice);
      expectText('Libera em 03/01 às 14:05.');
    });

    testWidgets('limite por compra pendente', (tester) async {
      final rig = Rig()
        ..server.reason = 'PURCHASE_LIMIT'
        ..server.pendingOffers = <Map<String, Object>>[
          <String, Object>{'sku': 'chips_5k', 'chips': 5000},
        ];
      await show(tester, rig);
      expectText(kLimitPending);
      expectText(kPendingNotice);
    });
  });

  group('termos e dados do vendedor (D-265)', () {
    testWidgets('tocar abre a página publicada, na seção da compra', (
      tester,
    ) async {
      final rig = Rig();
      await show(tester, rig);
      expect(rig.opened, isEmpty);
      final button = find.byKey(const Key('chips-terms-open'));
      expect(tester.getSize(button).height, greaterThanOrEqualTo(48));
      await tapKey(tester, 'chips-terms-open');
      expect(rig.opened, <Uri>[
        Uri.parse('https://limiar.mastsoft.tech/termos#5-compra-de-fichas'),
      ]);
      expect(
        find.byKey(const Key('chips-copy-terms'), skipOffstage: false),
        findsNothing,
      );
    });

    test('a âncora existe na página publicada', () {
      final page = File('../site/public/termos/index.html').readAsStringSync();
      expect(page, contains('id="${Uri.parse(kTermsUrl).fragment}"'));
    });

    for (final (name, onOpen) in <(String, Future<bool> Function())>[
      ('recusa', () async => false),
      ('lança', () async => throw PlatformException(code: 'x')),
    ]) {
      testWidgets('o navegador $name: mostra o endereço com COPIAR', (
        tester,
      ) async {
        const size = Size(360, 640);
        final rig = Rig()..onOpen = onOpen;
        await show(tester, rig, textScale: 1.3);
        await tapKey(tester, 'chips-terms-open');
        expectText(kTermsOpenFailed);
        expectText('Termos: $kTermsUrl');
        expect(
          find.byKey(const Key('chips-copy-terms'), skipOffstage: false),
          findsOneWidget,
        );
        expectFits(tester, size);
        // abriu na segunda tentativa: o aviso sai
        rig.onOpen = () async => true;
        await tapKey(tester, 'chips-terms-open');
        expect(find.text(kTermsOpenFailed, skipOffstage: false), findsNothing);
      });
    }

    testWidgets('CPF e endereço não aparecem na aba, só o nome', (
      tester,
    ) async {
      final rig = Rig();
      await show(tester, rig);
      expectText('Vendedor: $kSellerName');
      for (final label in <String>['CPF', 'CNPJ', 'Endereço:']) {
        expect(
          find.textContaining(label, skipOffstage: false),
          findsNothing,
          reason: label,
        );
      }
    });
  });

  group('layout', () {
    testWidgets('textos de dívida em 360×640 texto 1,3 (P-784)', (
      tester,
    ) async {
      const size = Size(360, 640);
      final rig = Rig();
      await show(tester, rig, textScale: 1.3);
      rig.server.nextConfirm = <String, Object?>{
        'status': 'credited',
        'chips': 35000,
        'debtPaid': 34000,
        'balance': 1000,
        'finish': true,
      };
      await tapKey(tester, 'chips-buy-chips_5k');
      expectText(
        'Compra confirmada: +35.000 fichas. 34.000 fichas abateram sua dívida de fichas.',
      );
      expectFits(tester, size);
      rig.server
        ..refuseIntent = (
          409,
          'CHIP_DEBT',
          <String, Object?>{'chipDebt': 1000000},
        )
        ..reason = 'CHIP_DEBT'
        ..chipDebt = 1000000;
      await tapKey(tester, 'chips-buy-chips_5k');
      expectText(kDebtNotice);
      expectText(debtRemaining(1000000));
      expectFits(tester, size);
    });

    for (final (name, size, scale) in kScreens) {
      testWidgets(name, (tester) async {
        final rig = Rig(store: PurchaseStoreKind.apple);
        final p = rig.shop.charge('chips_35k');
        rig.server.rejected.add(p.proof);
        rig.shop.prices['chips_5k'] = 'R\$ 1.234.567,89';
        await show(tester, rig, size: size, textScale: scale);
        expectFits(tester, size);
        rig.server.faults.add(ServerFault.offline);
        await tapKey(tester, 'chips-buy-chips_5k');
        expectFits(tester, size);
        rig.gate.cleared = false;
        await settle(tester);
        expectFits(tester, size);
        await tester.drag(
          find.byKey(const Key('chips-scroll')),
          const Offset(0, -3000),
        );
        await settle(tester);
        expectFits(tester, size);
      });
    }
  });

  testWidgets('golden: aba Fichas', (tester) async {
    await show(tester, Rig(), size: const Size(390, 844));
    await tester.runAsync(() async {
      for (final e in find.byType(Image).evaluate().toList()) {
        await precacheImage((e.widget as Image).image, e);
      }
    });
    await tester.pump(const Duration(milliseconds: 300));
    await expectLater(
      find.byType(ShopScreen),
      matchesGoldenFile('goldens/loja_fichas.png'),
    );
  });

  test('os textos não vendem com pressa nem promessa (02 §8.4)', () {
    final all = <String>[
      kVirtualNotice,
      kAdultNotice,
      kRefundNotice,
      kLimitNotice,
      kLimitPending,
      kPendingNotice,
      kCanceledNotice,
      kFailedNotice,
      guestNotice(PurchaseStoreKind.google),
    ].join(' ').toLowerCase();
    for (final word in <String>[
      'promoção',
      'desconto',
      'bônus',
      'corra',
      'últimas',
      'só hoje',
      'grátis',
      'ganhe',
    ]) {
      expect(all, isNot(contains(word)));
    }
  });
}
