/// P-925: Política de Privacidade e Termos dentro do app (`docs/05` §4.2).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/browser/external_browser.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/legal_links.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';

import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

void main() {
  setUpAll(loadAppFonts);

  Future<void> pump(
    WidgetTester tester,
    UrlOpener openUrl, {
    double textScale = 1,
  }) async {
    final equipped = EquippedStore();
    final wallet = WalletStore(api: ProfileApi(authedFor(FakeShopServer())));
    addTearDown(() {
      wallet.dispose();
      equipped.dispose();
    });
    useScreen(
      tester,
      logical: const Size(360, 640),
      dpr: 2,
      textScale: textScale,
    );
    await tester.pumpWidget(
      screenHarness(
        ProfileScreen(
          displayName: 'Jogador_1',
          equipped: equipped,
          wallet: wallet,
          onBack: () {},
          onShop: () {},
          onLicenses: () {},
          onTutorial: () {},
          onSettings: () {},
          openUrl: openUrl,
        ),
      ),
    );
    await tester.pump();
  }

  Future<void> tap(WidgetTester tester, String label) async {
    await tester.ensureVisible(find.text(label));
    await tester.pump();
    await tester.tap(find.text(label));
    await tester.pump();
  }

  testWidgets('os dois botões abrem o endereço certo', (tester) async {
    final opened = <Uri>[];
    await pump(tester, (url) async {
      opened.add(url);
      return true;
    });
    await tap(tester, kPrivacyPolicyButton);
    await tap(tester, kTermsPageButton);
    expect(opened.map((u) => '$u'), <String>[
      'https://limiar.mastsoft.tech/privacidade/',
      'https://limiar.mastsoft.tech/termos',
    ]);
    expect(find.textContaining(kLegalOpenFailed), findsNothing);
  });

  for (final (name, opener) in <(String, UrlOpener)>[
    ('o aparelho não abre', (_) async => false),
    ('o plugin falha', (_) async => throw StateError('sem navegador')),
  ]) {
    testWidgets('$name: mostra o endereço e segue', (tester) async {
      await pump(tester, opener, textScale: 1.3);
      await tap(tester, kPrivacyPolicyButton);
      expect(find.textContaining(kPrivacyPolicyUrl), findsOneWidget);
      expect(tester.takeException(), isNull);
      await tap(tester, kTermsPageButton);
      expect(find.textContaining(kTermsPageUrl), findsOneWidget);
      expect(tester.takeException(), isNull);
    });
  }

  testWidgets('360x640 com texto 1,3: sem estouro', (tester) async {
    await pump(tester, (_) async => true, textScale: 1.3);
    expect(tester.takeException(), isNull);
    await tester.ensureVisible(find.text(kTermsPageButton));
    await tester.pump();
    expect(tester.takeException(), isNull);
    for (final label in <String>[kPrivacyPolicyButton, kTermsPageButton]) {
      expect(find.text(label), findsOneWidget);
    }
  });
}
