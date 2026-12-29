/// As 5 capturas de telefone da ficha do Google Play (M4-T53): as telas reais do app, com estado
/// fixo, em 1080×1920 sem alfa, gravadas em `art/loja/play/`.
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
import 'package:limiar/core/pixel/pixel.dart';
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
import 'package:limiar/features/table/background/felt_background.dart';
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

const CaptureSpec _spec = CaptureSpec.store;
const String _out = '../art/loja/play';
const int _balance = 6400;

/// Segundos do feltro na foto (o fundo se mexe no aparelho).
const double _feltTime = 7;

/// O `flutter test` desliga o shader do feltro (`FeltShaderLoader.platformDefault`): aqui o mesmo
/// `.frag` e o mesmo `FeltPainter` do app são ligados no fundo já montado.
Future<void> _paintFelt(WidgetTester tester) async {
  final felts = find.byType(FeltBackground);
  if (felts.evaluate().isEmpty) return;
  final program = (await tester.runAsync(FeltShaderLoader.asset))!;
  for (final element in felts.evaluate().toList()) {
    final felt = element.widget as FeltBackground;
    final paint = find
        .descendant(
          of: find.byElementPredicate((e) => e == element),
          matching: find.byType(CustomPaint),
        )
        .evaluate()
        .first;
    (paint.renderObject! as RenderCustomPaint).painter = FeltPainter(
      shader: program.fragmentShader(),
      time: ValueNotifier<double>(_feltTime),
      apDp: PixelGrid.of(paint).ap,
      theme: felt.theme,
      intensity: felt.intensity,
      vignette: felt.vignette,
      pulse: felt.pulse,
      pulseColor: felt.pulseColor,
    );
  }
  await tester.pump();
}

Future<void> _save(WidgetTester tester, String name) async {
  await _paintFelt(tester);
  expect(tester.takeException(), isNull);
  final boundary = tester.renderObject<RenderRepaintBoundary>(
    find.byKey(const Key('capture-boundary')),
  );
  await tester.runAsync(() async {
    final image = await boundary.toImage(pixelRatio: _spec.dpr);
    final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
    expect((image.width, image.height), (1080, 1920));
    writeRgbPng(
      '$_out/$name.png',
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

FakeShopServer _server() => FakeShopServer(balance: _balance)
  ..rooms.add(<String, Object?>{
    'tier': 'high',
    'ante': 250,
    'minBuyIn': 5000,
    'maxBuyIn': 25000,
    'playersOnline': 6,
  });

void main() {
  setUpAll(loadAppFonts);

  Future<void> table(WidgetTester tester, TableState state) => mountForCapture(
    tester,
    _spec,
    tableHarness(
      state: state,
      clock: clockFor(state),
      // como no aparelho: o `←` fica ligado
      screen: TableScreen(onLeave: () {}),
    ),
  );

  test('a conta da mão fecha com o docs/01', checkStoreHand);

  testWidgets('1: mesa, Puxar ou Parar', (tester) async {
    await table(tester, sceneStorePlay());
    await _save(tester, '01_puxar_ou_parar');
  });

  testWidgets('2: showdown', (tester) async {
    await table(tester, sceneStoreShowdown());
    await _save(tester, '02_showdown');
  });

  testWidgets('3: lobby e salas', (tester) async {
    final hub = HubClient(
      transport: FakeTransport(),
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await tester.runAsync(hub.start);
    addTearDown(hub.dispose);
    await mountForCapture(
      tester,
      _spec,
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
    // saldo 6.400 ≥ 5 × 1.000: a sala sugerida é a Intermediária (`02` §2)
    await tester.tap(find.text('Intermediária'));
    await tester.pumpAndSettle();
    await _save(tester, '03_salas');
  });

  testWidgets('4: loja de itens, avatares', (tester) async {
    final client = authedFor(_server());
    final equipped = EquippedStore();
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
    // sem `chips`: nesta fase não há venda de fichas
    await mountForCapture(
      tester,
      _spec,
      screenHarness(ShopScreen(controller: shop)),
    );
    await _load(tester);
    await tester.tap(find.text('AVATAR'));
    await tester.pump();
    await _load(tester);
    await _save(tester, '04_loja');
  });

  testWidgets('5: recompensas', (tester) async {
    final api = FakeRewardsApi()..statuses.add(status(balance: _balance));
    final controller = RewardsController(
      api: api,
      clock: ServerClock(
        localNow: () =>
            kRewardsResetMs - const Duration(hours: 5).inMilliseconds,
      ),
      sfx: SfxService(backend: RecordingSfxBackend()),
      haptics: Haptics(RecordingHaptics()),
      rewarded: fakeRewarded(FakeAdsApi(), FakeAdGateway()),
    );
    addTearDown(controller.dispose);
    await mountForCapture(
      tester,
      _spec,
      screenHarness(RewardsScreen(controller: controller)),
    );
    await _load(tester);
    // A tela rola. Parada no topo, o primeiro vídeo fica cortado ao meio: rola até a folga entre o
    // título "Login diário" e os dias, e o pé da área cai na folga entre o segundo e o terceiro
    // vídeo. Nada fica pela metade.
    final scroll = tester.state<ScrollableState>(find.byType(Scrollable).first);
    final viewport = tester.getRect(find.byType(SingleChildScrollView));
    final title = tester.getRect(find.text('Login diário'));
    final days = tester.getRect(find.byKey(const Key('day-1-claimed')));
    final second = tester.getRect(find.byKey(const Key('slot-1')));
    final third = tester.getRect(find.byKey(const Key('slot-2')));
    final offset = (second.bottom + third.top) / 2 - viewport.bottom;
    expect(offset, greaterThanOrEqualTo(title.bottom - viewport.top));
    expect(offset, lessThanOrEqualTo(days.top - viewport.top));
    scroll.position.jumpTo(offset);
    await tester.pump();
    await _save(tester, '05_recompensas');
  });
}
