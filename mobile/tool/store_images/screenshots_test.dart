/// Capturas de tela das lojas (Google Play, App Store iPhone/iPad) e do site: telas reais do app,
/// com estado fixo, em PNG RGB de 24 bits sem alfa, gravadas em `art/loja/`.
///
/// Fica em `tool/`, fora de `test/`: o `flutter test` comum e o CI não rodam. Para refazer, em
/// `mobile/`:
///
///     flutter test tool/store_images/screenshots_test.dart tool/store_images/feature_graphic_test.dart
library;

import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/rewards/rewards_screen.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';
import 'package:limiar/features/shop/shop_screen.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../test/support/ads_fakes.dart';
import '../../test/support/fx_fakes.dart';
import '../../test/support/hub_fakes.dart';
import '../../test/support/rewards_fakes.dart';
import '../../test/support/screen_capture.dart';
import '../../test/support/shop_fakes.dart';
import '../../test/support/table_harness.dart';
import 'png.dart';
import 'store_scenes.dart';

const int _balance = 6400;

/// Tema alternativo da captura `06_mesas` (`theme_copper` = Sequoia, `theme_aurora` = Horizonte,
/// `theme_spring` = Nascente).
const String _altTableThemeSku = 'theme_spring';

/// Alvo de captura: pasta de saída, dimensões lógicas, densidade e área segura.
class _Target {
  const _Target({
    required this.label,
    required this.dir,
    required this.spec,
    required this.width,
    required this.height,
  });

  final String label;
  final String dir;
  final CaptureSpec spec;
  final int width;
  final int height;
}

const List<_Target> _storeTargets = <_Target>[
  _Target(
    label: 'play',
    dir: '../art/loja/play',
    spec: CaptureSpec.store,
    width: 1080,
    height: 1920,
  ),
  _Target(
    label: 'iphone',
    dir: '../art/loja/apple/iphone',
    spec: CaptureSpec(
      Size(440, 956),
      3,
      safe: EdgeInsets.only(top: 62, bottom: 34),
    ),
    width: 1320,
    height: 2868,
  ),
  _Target(
    label: 'iphone-medio',
    dir: '../art/loja/apple/iphone-medio',
    spec: CaptureSpec(
      Size(402, 874),
      3,
      safe: EdgeInsets.only(top: 62, bottom: 34),
    ),
    width: 1206,
    height: 2622,
  ),
  _Target(
    label: 'ipad',
    dir: '../art/loja/apple/ipad',
    spec: CaptureSpec(
      Size(1032, 1376),
      2,
      safe: EdgeInsets.only(top: 24, bottom: 20),
    ),
    width: 2064,
    height: 2752,
  ),
];

const _Target _siteTarget = _Target(
  label: 'site',
  dir: '../art/loja/site',
  spec: CaptureSpec(Size(360, 640), 1.5),
  width: 540,
  height: 960,
);

Future<void> _save(WidgetTester tester, _Target target, String name) async {
  expect(tester.takeException(), isNull);
  final boundary = tester.renderObject<RenderRepaintBoundary>(
    find.byKey(const Key('capture-boundary')),
  );
  await tester.runAsync(() async {
    final image = await boundary.toImage(pixelRatio: target.spec.dpr);
    final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
    expect((image.width, image.height), (target.width, target.height));
    writeRgbPng(
      '${target.dir}/$name.png',
      data!.buffer.asUint8List(),
      image.width,
      image.height,
    );
    image.dispose();
  });
}

/// Deixa o REST falso responder e as imagens novas decodificarem.
Future<void> _load(WidgetTester tester) async {
  for (var i = 0; i < 3; i++) {
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }
  await settleImages(tester);
}

/// Loja de teste com o catálogo à venda hoje (`docs/02` §4, D-300): entram Jade e Nascente, saem
/// Dragão e Fênix.
class _StoreServer extends FakeShopServer {
  _StoreServer() : super(balance: _balance);

  static const List<(String, String, String, String, int)> _new =
      <(String, String, String, String, int)>[
        ('theme_jade', 'table_theme', 'Jade', 'common', 2500),
        ('theme_spring', 'table_theme', 'Nascente', 'rare', 6000),
      ];

  @override
  Future<RestResponse> send(RestRequest r) async {
    if ('${r.method} ${r.path}' != 'GET /api/shop/catalog') {
      return super.send(r);
    }
    final items = <(String, String, String, String, int)>[
      ...kSeedItems.where(
        (i) => i.$1 != 'avatar_dragon' && i.$1 != 'avatar_phoenix',
      ),
    ]..insertAll(1, _new);
    return RestResponse(200, <Object?>[
      for (final i in items)
        <String, Object?>{
          'sku': i.$1,
          'type': i.$2,
          'name': i.$3,
          'rarity': i.$4,
          'price': i.$5,
          'owned': owned.contains(i.$1),
        },
    ]);
  }
}

FakeShopServer _server() => _StoreServer()
  ..rooms.add(<String, Object?>{
    'tier': 'high',
    'ante': 250,
    'minBuyIn': 5000,
    'maxBuyIn': 25000,
    'playersOnline': 6,
  });

Future<void> _mountTable(
  WidgetTester tester,
  CaptureSpec spec,
  TableState state, {
  String? themeSku,
}) {
  Widget child = tableHarness(
    state: state,
    clock: clockFor(state),
    // como no aparelho: o `←` fica ligado
    screen: TableScreen(onLeave: () {}),
  );
  if (themeSku != null) {
    final equipped = EquippedStore()
      ..applyFromServer(<String, String>{CosmeticType.tableTheme: themeSku});
    addTearDown(equipped.dispose);
    child = TableThemeScope(store: equipped, child: child);
  }
  return mountForCapture(tester, spec, child);
}

Future<void> _mountLobby(WidgetTester tester, CaptureSpec spec) async {
  final hub = HubClient(
    transport: FakeTransport(),
    clock: ServerClock(),
    clockSamplesOnConnect: 0,
  );
  await tester.runAsync(hub.start);
  addTearDown(hub.dispose);
  await mountForCapture(
    tester,
    spec,
    Directionality(
      textDirection: TextDirection.ltr,
      child: Builder(
        builder: (context) => MediaQuery.fromView(
          view: View.of(context),
          child: LobbyFlow(hub: hub, rest: authedFor(_server())),
        ),
      ),
    ),
  );
  await _load(tester);
  // saldo 6.400: mostra a faixa intermediária (1.000 – 5.000), a mesma da mesa
  await tester.tap(find.byKey(const Key('lobby-range-next')));
  await tester.pumpAndSettle();
}

Future<void> _mountShop(WidgetTester tester, CaptureSpec spec) async {
  final server = _server()
    ..owned.addAll(<String>['theme_copper', 'avatar_cat']);
  final client = authedFor(server);
  final equipped = EquippedStore()..applyFromServer(server.equipped);
  final wallet = WalletStore(api: ProfileApi(client));
  final shop = ShopController(
    api: ShopApi(client),
    equipped: equipped,
    wallet: wallet,
  );
  addTearDown(() {
    shop.dispose();
    wallet.dispose();
    equipped.dispose();
  });
  // sem `chips`: venda de fichas desligada nas capturas
  await mountForCapture(
    tester,
    spec,
    screenHarness(ShopScreen(controller: shop, onBack: () {})),
  );
  await _load(tester);
  // aba Mesas com Nascente selecionada no balcão do mercador
  await tester.tap(find.byKey(const Key('shop-item-theme_spring')));
  await tester.pump();
  await _load(tester);
}

Future<void> _mountRewards(WidgetTester tester, CaptureSpec spec) async {
  final api = FakeRewardsApi()..statuses.add(status(balance: _balance));
  final controller = RewardsController(
    api: api,
    clock: ServerClock(
      localNow: () => kRewardsResetMs - const Duration(hours: 5).inMilliseconds,
    ),
    sfx: SfxService(backend: RecordingSfxBackend()),
    haptics: Haptics(RecordingHaptics()),
    rewarded: fakeRewarded(FakeAdsApi(), FakeAdGateway()),
  );
  addTearDown(controller.dispose);
  await mountForCapture(
    tester,
    spec,
    screenHarness(RewardsScreen(controller: controller, onBack: () {})),
  );
  await _load(tester);
}

void main() {
  setUpAll(loadAppFonts);

  test('a conta da mão fecha com o docs/01', checkStoreHand);

  for (final target in _storeTargets) {
    group(target.label, () {
      testWidgets('1: mesa, Puxar ou Parar', (tester) async {
        await _mountTable(tester, target.spec, sceneStorePlay());
        await _save(tester, target, '01_puxar_ou_parar');
      });

      testWidgets('2: showdown', (tester) async {
        await _mountTable(tester, target.spec, sceneStoreShowdown());
        await _save(tester, target, '02_showdown');
      });

      testWidgets('3: lobby e faixa de entrada', (tester) async {
        await _mountLobby(tester, target.spec);
        await _save(tester, target, '03_entrada');
      });

      testWidgets('4: loja', (tester) async {
        await _mountShop(tester, target.spec);
        await _save(tester, target, '04_loja');
      });

      testWidgets('5: recompensas', (tester) async {
        await _mountRewards(tester, target.spec);
        await _save(tester, target, '05_recompensas');
      });

      testWidgets('6: mesa com tema alternativo', (tester) async {
        await _mountTable(
          tester,
          target.spec,
          sceneStorePlay(),
          themeSku: _altTableThemeSku,
        );
        await _save(tester, target, '06_mesas');
      });
    });
  }

  group('site', () {
    testWidgets('mesa', (tester) async {
      await _mountTable(tester, _siteTarget.spec, sceneStorePlay());
      await _save(tester, _siteTarget, 'mesa');
    });

    testWidgets('loja', (tester) async {
      await _mountShop(tester, _siteTarget.spec);
      await _save(tester, _siteTarget, 'loja');
    });

    testWidgets('recompensas', (tester) async {
      await _mountRewards(tester, _siteTarget.spec);
      await _save(tester, _siteTarget, 'recompensas');
    });
  });
}
