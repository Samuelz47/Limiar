import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/core/scenery.dart';

void main() {
  test(
    'os SKUs usados nas contas continuam selecionando a cena e o retrato',
    () async {
      TestWidgetsFlutterBinding.ensureInitialized();
      final manifest = await AssetManifest.loadFromAssetBundle(rootBundle);
      final files = manifest.listAssets();
      for (final entry in const {
        'theme_graphite': 'classic',
        'theme_night_neon': 'lunar',
        'theme_copper': 'sequoia',
        'theme_aurora': 'horizon',
        'theme_jade': 'jade',
        'theme_spring': 'spring',
      }.entries) {
        final scene = sceneForTheme(TableThemeData.bySku(entry.key).sku);
        expect(scene, entry.value);
        expect(files, contains('assets/clareira/$scene.png'));
      }
      for (final entry in const {
        'avatar_fox': 'Ivo',
        'avatar_owl': 'Náira',
        'avatar_cat': 'Minguim',
        'avatar_wolf': 'Cerne',
        'avatar_robot': 'Dólmen',
        'avatar_astronaut': 'Vélar',
      }.entries) {
        expect(cosmeticName(entry.key, ''), entry.value);
        expect(files, contains(portraitAsset(entry.key)));
      }
      for (final sku in ['avatar_dragon', 'avatar_phoenix']) {
        expect(portraitAsset(sku), portraitAsset('avatar_fox'));
      }
      expect(sceneForTheme(null), 'classic');
    },
  );
  testWidgets('cenário respeita reduzir movimento e desliga o ticker ao sair', (
    tester,
  ) async {
    for (final scene in [
      'forest',
      'lake',
      'classic',
      'horizon',
      'spring',
      'shop',
    ]) {
      for (final reduce in [false, true]) {
        await tester.pumpWidget(
          MediaQuery(
            data: MediaQueryData(disableAnimations: reduce),
            child: Scenery(scene: scene),
          ),
        );
        await tester.pump(const Duration(milliseconds: 100));
        expect(tester.hasRunningAnimations, !reduce);
        expect(tester.takeException(), isNull);
      }
    }
    await tester.pumpWidget(const SizedBox());
    expect(tester.hasRunningAnimations, isFalse);
  });
}
