import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

/// D-244: o jogo é sempre escuro. Com o tema claro do celular, a barra de navegação de 3 botões saía
/// com um véu cinza-claro por cima da mesa.
void main() {
  for (final dir in <String>['values', 'values-night']) {
    test('NormalTheme de $dir é escuro e sem véu na barra de navegação', () {
      final xml = File('android/app/src/main/res/$dir/styles.xml')
          .readAsStringSync();
      final theme = RegExp(
        r'<style name="NormalTheme"(.*?)</style>',
        dotAll: true,
      ).firstMatch(xml)!.group(1)!;
      expect(theme, contains('Theme.Black.NoTitleBar'));
      expect(theme, contains('"android:windowLightNavigationBar">false<'));
      expect(theme, contains('"android:enforceNavigationBarContrast">false<'));
    });
  }
}
