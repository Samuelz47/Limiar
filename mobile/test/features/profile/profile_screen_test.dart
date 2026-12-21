import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:google_mobile_ads/google_mobile_ads.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/consent_gateway.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';

import '../../support/ads_fakes.dart';
import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

void main() {
  setUpAll(loadAppFonts);

  group('EquippedStore', () {
    test('começa nos padrões grátis', () {
      final s = EquippedStore();
      expect(s.theme.sku, 'theme_graphite');
      expect(s.skuOf('card_back'), 'back_plain');
      expect(s.skuOf('avatar'), 'avatar_fox');
    });

    test('applyFromServer troca só o que veio e notifica uma vez', () {
      final s = EquippedStore();
      var n = 0;
      s.addListener(() => n++);
      s.applyFromServer(<String, String>{
        'card_back': 'back_waves',
        'table_theme': 'theme_aurora',
      });
      expect(s.skuOf('card_back'), 'back_waves');
      expect(s.theme.sku, 'theme_aurora');
      expect(s.skuOf('avatar'), 'avatar_fox');
      expect(n, 1);
      s.applyFromServer(<String, String>{'card_back': 'back_waves'});
      expect(n, 1); // nada mudou
    });

    test('didEquip ignora tipo desconhecido; sku de tema desconhecido cai no padrão', () {
      final s = EquippedStore();
      s.didEquip('banner', 'x');
      expect(s.isEquipped('banner', 'x'), isFalse);
      s.didEquip('table_theme', 'theme_do_futuro');
      expect(s.theme.sku, TableThemeData.graphite.sku);
    });
  });

  testWidgets('perfil: avatar, nome, equipados e aviso de conta convidada',
      (tester) async {
    final server = FakeShopServer(balance: 3150);
    final equipped = EquippedStore()
      ..applyFromServer(<String, String>{
        'card_back': 'back_waves',
        'table_theme': 'theme_night_neon',
        'avatar': 'avatar_owl',
      });
    final wallet = WalletStore(api: ProfileApi(authedFor(server)));
    addTearDown(() {
      wallet.dispose();
      equipped.dispose();
    });
    wallet.set(3150);
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      screenHarness(
        ProfileScreen(
          displayName: 'Jogador_482',
          equipped: equipped,
          wallet: wallet,
          nameOf: (sku) =>
              <String, String>{
                'back_waves': 'Ondas',
                'theme_night_neon': 'Néon Noturno',
                'avatar_owl': 'Coruja',
                'avatar_fox': 'Raposa',
              }[sku] ??
              sku,
          onBack: () {},
          onShop: () {},
        ),
      ),
    );
    await tester.runAsync(() async {
      for (final e in find.byType(Image).evaluate().toList()) {
        await precacheImage((e.widget as Image).image, e);
      }
    });
    await tester.pump(const Duration(milliseconds: 50));
    expect(find.text('Jogador_482'), findsOneWidget);
    expect(find.text('Ondas'), findsOneWidget);
    expect(find.text('Néon Noturno'), findsOneWidget);
    expect(find.text('Coruja'), findsOneWidget);
    expect(find.text(kGuestNotice), findsOneWidget);
    expect(find.text('IR PARA A LOJA'), findsOneWidget);
    expect(tester.takeException(), isNull);
    await expectLater(
      find.byType(ProfileScreen),
      matchesGoldenFile('goldens/perfil.png'),
    );

    // equipar na loja atualiza o perfil sem recarregar
    equipped.didEquip('avatar', 'avatar_fox');
    await tester.pump();
    expect(find.text('Raposa'), findsOneWidget);
    expect(find.text('Coruja'), findsNothing);
  });

  group('Privacidade dos anúncios (M4-T30, P-208)', () {
    Future<(FakeConsentGateway, EquippedStore, WalletStore)> pump(
      WidgetTester tester, {
      required bool optionsRequired,
      bool withService = true,
      bool throwOnAsk = false,
    }) async {
      final consent = FakeConsentGateway()..optionsRequired = optionsRequired;
      final service = fakeRewarded(
        FakeAdsApi(),
        FakeAdGateway(),
        consent: throwOnAsk ? _ThrowingConsent(consent) : consent,
      );
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(authedFor(FakeShopServer())));
      addTearDown(() {
        wallet.dispose();
        equipped.dispose();
      });
      useScreen(tester, logical: const Size(360, 640), dpr: 2);
      await tester.pumpWidget(
        screenHarness(
          ProfileScreen(
            displayName: 'Jogador_1',
            equipped: equipped,
            wallet: wallet,
            onShop: () {},
            rewarded: withService ? service : null,
          ),
        ),
      );
      await tester.pump();
      return (consent, equipped, wallet);
    }

    testWidgets('exigido: o botão aparece e o toque abre as opções do UMP',
        (tester) async {
      final (consent, _, _) = await pump(tester, optionsRequired: true);
      expect(find.text(kAdPrivacyLabel), findsOneWidget);
      final box = tester.getSize(
        find
            .ancestor(
              of: find.text(kAdPrivacyLabel),
              matching: find.byType(ConstrainedBox),
            )
            .last,
      );
      expect(box.height, greaterThanOrEqualTo(48));
      await tester.runAsync(() async {
        for (final e in find.byType(Image).evaluate().toList()) {
          await precacheImage((e.widget as Image).image, e);
        }
      });
      await tester.pump(const Duration(milliseconds: 50));
      await expectLater(
        find.byType(ProfileScreen),
        matchesGoldenFile('goldens/perfil_privacidade.png'),
      );
      await tester.tap(find.text(kAdPrivacyLabel));
      await tester.pump();
      expect(consent.optionsShown, 1);
    });

    testWidgets(
        'Perfil aberto antes de qualquer vídeo: atualiza o UMP e mostra o botão (P-216)',
        (tester) async {
      final info = _UmpInfo();
      final forms = <String>[];
      const channel = MethodChannel(
        'plugins.flutter.io/google_mobile_ads/ump',
        StandardMethodCodec(),
      );
      tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
        channel,
        (call) async {
          forms.add(call.method);
          return null;
        },
      );
      addTearDown(
        () => tester.binding.defaultBinaryMessenger
            .setMockMethodCallHandler(channel, null),
      );
      final service = fakeRewarded(
        FakeAdsApi(),
        FakeAdGateway(),
        consent: UmpConsentGateway(flavor: Flavor.staging, information: info),
      );
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(authedFor(FakeShopServer())));
      addTearDown(() {
        wallet.dispose();
        equipped.dispose();
      });
      useScreen(tester, logical: const Size(360, 640), dpr: 2);
      await tester.pumpWidget(
        screenHarness(
          ProfileScreen(
            displayName: 'Jogador_1',
            equipped: equipped,
            wallet: wallet,
            onShop: () {},
            rewarded: service,
          ),
        ),
      );
      await tester.pump();
      expect(info.updates, 1);
      expect(find.text(kAdPrivacyLabel), findsOneWidget);
      expect(forms, isEmpty);
    });

    testWidgets('não exigido: o botão não existe e nada é aberto', (tester) async {
      final (consent, _, _) = await pump(tester, optionsRequired: false);
      expect(find.text(kAdPrivacyLabel), findsNothing);
      expect(consent.optionsShown, 0);
    });

    testWidgets('sem RewardedService (build sem anúncios): sem botão', (tester) async {
      await pump(tester, optionsRequired: true, withService: false);
      expect(find.text(kAdPrivacyLabel), findsNothing);
    });

    testWidgets('o UMP falha ao responder: falha fechada, sem botão e sem exceção',
        (tester) async {
      await pump(tester, optionsRequired: true, throwOnAsk: true);
      expect(find.text(kAdPrivacyLabel), findsNothing);
      expect(tester.takeException(), isNull);
    });
  });
}

/// Consentimento cuja pergunta `privacyOptionsRequired` falha.
class _ThrowingConsent implements AdConsentGateway {
  _ThrowingConsent(this._inner);

  final AdConsentGateway _inner;

  @override
  Future<AdConsentState> gather() => _inner.gather();

  @override
  Future<bool> privacyOptionsRequired() async => throw StateError('UMP');

  @override
  Future<void> showPrivacyOptions() => _inner.showPrivacyOptions();
}

/// SDK do UMP como numa sessão nova: o requisito só é conhecido depois da atualização.
class _UmpInfo implements ConsentInformation {
  int updates = 0;

  @override
  void requestConsentInfoUpdate(
    ConsentRequestParameters params,
    OnConsentInfoUpdateSuccessListener success,
    OnConsentInfoUpdateFailureListener failure,
  ) {
    updates++;
    success();
  }

  @override
  Future<PrivacyOptionsRequirementStatus>
      getPrivacyOptionsRequirementStatus() async => updates == 0
          ? PrivacyOptionsRequirementStatus.unknown
          : PrivacyOptionsRequirementStatus.required;

  @override
  Future<bool> canRequestAds() async => false;

  @override
  Future<ConsentStatus> getConsentStatus() async => ConsentStatus.unknown;

  @override
  Future<bool> isConsentFormAvailable() async => true;

  @override
  Future<void> reset() async {}
}
