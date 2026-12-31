import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/profile/account_panel.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/legal_links.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';

import '../../support/account_fakes.dart';
import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

const _shots = String.fromEnvironment('PROFILE_SHOTS');

Future<void> shot(WidgetTester tester, String name) async {
  if (_shots.isEmpty) return;
  await settleImages(tester);
  await tester.runAsync(() async {
    final box = tester.renderObject<RenderRepaintBoundary>(
      find.byKey(const Key('shot')),
    );
    final image = await box.toImage(pixelRatio: 2);
    final png = await image.toByteData(format: ui.ImageByteFormat.png);
    File('$_shots/$name.png').writeAsBytesSync(png!.buffer.asUint8List());
    image.dispose();
  });
}

void main() {
  setUpAll(loadAppFonts);
  for (final size in const [Size(320, 568), Size(360, 640), Size(744, 1133)]) {
    for (final scale in [1.0, 1.3]) {
      for (final social in [true, false]) {
        testWidgets('Perfil $size, texto $scale, social $social', (
          tester,
        ) async {
          useScreen(tester, logical: size, dpr: 2, textScale: scale);
          final h = AccountHarness();
          addTearDown(h.account.dispose);
          await h.load();
          h.applyMe();
          final wallet = WalletStore(
            api: ProfileApi(authedFor(FakeShopServer())),
          )..set(3150);
          final equipped = EquippedStore()
            ..applyFromServer({
              'table_theme': 'theme_jade',
              'card_back': 'back_eclipse',
            });
          addTearDown(wallet.dispose);
          addTearDown(equipped.dispose);
          await tester.pumpWidget(
            RepaintBoundary(
              key: const Key('shot'),
              child: screenHarness(
                ProfileScreen(
                  displayName: social ? 'Corvo' : 'Jogador_482',
                  equipped: equipped,
                  wallet: wallet,
                  onBack: () {},
                  onSettings: () {},
                  onEditNickname: social ? () {} : null,
                  account: h.account,
                  onTutorial: () {},
                  onLicenses: () {},
                  onShop: () {},
                ),
              ),
            ),
          );
          await tester.pump();
          expect(find.text(social ? 'Corvo' : 'Jogador_482'), findsOneWidget);
          expect(find.bySemanticsLabel('Saldo 3150 fichas'), findsOneWidget);
          for (final label in ['Editar nick', 'Compartilhar perfil']) {
            final target = find.bySemanticsLabel(label);
            expect(target, social ? findsOneWidget : findsNothing);
            if (social) {
              expect(tester.getSize(target).height, greaterThanOrEqualTo(48));
            }
          }
          final account = find.bySemanticsLabel('Conta e privacidade').first;
          expect(tester.getSize(account).width, lessThanOrEqualTo(600));
          final name =
              'perfil-${social ? "on" : "off"}-${size.width.toInt()}-$scale';
          await shot(tester, name);
          await tester.ensureVisible(account);
          await tester.pump();
          await tester.tap(account);
          await tester.pump();
          expect(find.text(kPrivacyPolicyButton).hitTestable(), findsOneWidget);
          final delete = find.byKey(kAccountDeleteKey);
          expect(
            tester.getTopLeft(delete).dy,
            greaterThanOrEqualTo(
              tester.getBottomLeft(find.byKey(kAccountCopyKey)).dy + 12,
            ),
          );
          await Scrollable.ensureVisible(
            tester.element(delete),
            alignmentPolicy: ScrollPositionAlignmentPolicy.keepVisibleAtEnd,
          );
          await tester.pump();
          expect(delete.hitTestable(), findsOneWidget);
          if (social && size.width == 360 && scale == 1) {
            await shot(tester, 'conta');
          }
          expect(tester.takeException(), isNull);
        });
      }
    }
  }
}
