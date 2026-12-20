/// Configuração nativa de privacidade dos anúncios (M4-T28, D-096; P-170, P-198): ATT e
/// `SKAdNetworkItems` no iOS, `AD_ID` no Android. O que só um aparelho prova (o prompt do ATT, o
/// manifesto mesclado) está na P-207.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

void main() {
  final plist = File('ios/Runner/Info.plist').readAsStringSync();

  group('iOS (Info.plist)', () {
    test('NSUserTrackingUsageDescription presente, em PT-BR e não vazio', () {
      final m = RegExp(
        r'<key>NSUserTrackingUsageDescription</key>\s*<string>([^<]+)</string>',
      ).firstMatch(plist);
      expect(m, isNotNull);
      final text = m!.group(1)!;
      expect(text.length, greaterThan(40));
      expect(text, contains('anúncios'));
      // original: nenhum nome de terceiro no texto
      expect(text.toLowerCase(), isNot(contains('admob')));
    });

    test(
        'SKAdNetworkItems traz o do Google (cstr6suwn9) e identificadores únicos e válidos',
        () {
      expect(plist, contains('<key>SKAdNetworkItems</key>'));
      final ids = RegExp(
        r'<key>SKAdNetworkIdentifier</key>\s*<string>([^<]+)</string>',
      ).allMatches(plist).map((m) => m.group(1)!).toList();
      expect(ids, contains('cstr6suwn9.skadnetwork'));
      expect(ids.toSet().length, ids.length, reason: 'sem repetidos');
      for (final id in ids) {
        expect(id, matches(RegExp(r'^[a-z0-9]{10}\.skadnetwork$')), reason: id);
      }
      // A lista do Google (2026-12-20) tem 50 entradas; menos que isso é lista cortada.
      expect(ids.length, greaterThanOrEqualTo(50));
    });

    test(
        'o ID de app do AdMob continua vindo do xcconfig (não é fixo no plist)',
        () {
      expect(plist, contains(r'$(ADMOB_APP_ID)'));
    });
  });

  group('Android (manifesto)', () {
    // sem os comentários XML (eles citam IDs e `tools:node` para explicar)
    final manifest = File('android/app/src/main/AndroidManifest.xml')
        .readAsStringSync()
        .replaceAll(RegExp(r'<!--.*?-->', dotAll: true), '');

    test('AD_ID declarado de forma explícita', () {
      expect(
        manifest,
        contains(
            '<uses-permission android:name="com.google.android.gms.permission.AD_ID"/>',),
      );
    });

    test('o ID de app vem do placeholder do Gradle, nunca fixo', () {
      expect(manifest, contains(r'${admobAppId}'));
      expect(manifest, isNot(contains('ca-app-pub-')));
    });
  });
}
