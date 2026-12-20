/// Escopo fechado da v1.0 (`AGENTS.md` §4 regra 10, `docs/02` §3.3): só Rewarded. Este teste roda no
/// CI e varre o código; `tools/check_ads_formats.sh --binary` faz o mesmo no binário do build.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

final RegExp _forbidden = RegExp(
  r'\b(BannerAd|AdManagerBannerAd|InterstitialAd|AdManagerInterstitialAd|'
  r'RewardedInterstitialAd|AppOpenAd|NativeAd|NativeTemplateStyle|AdWidget|AdSize)\b',
);

Iterable<File> _dartFiles(String dir) => Directory(dir)
    .listSync(recursive: true)
    .whereType<File>()
    .where((f) => f.path.endsWith('.dart'));

void main() {
  test('nenhum banner, intersticial, app open ou nativo no código do app', () {
    final hits = <String>[];
    for (final f in _dartFiles('lib')) {
      final lines = f.readAsLinesSync();
      for (var i = 0; i < lines.length; i++) {
        // comentários podem citar os formatos para dizer que estão fora do escopo
        final code = lines[i].split('//').first;
        if (_forbidden.hasMatch(code)) hits.add('${f.path}:${i + 1}: ${lines[i].trim()}');
      }
    }
    expect(hits, isEmpty, reason: hits.join('\n'));
  });

  test(
      'só os dois gateways (anúncio e UMP) importam o SDK do AdMob; o do anúncio só usa RewardedAd',
      () {
    final importers = <String>[
      for (final f in _dartFiles('lib'))
        if (f.readAsStringSync().contains('package:google_mobile_ads')) f.path,
    ];
    importers.sort();
    expect(importers, <String>[
      'lib/core/ads/admob_gateway.dart',
      'lib/core/ads/consent_gateway.dart',
    ]);
    final gateway = File('lib/core/ads/admob_gateway.dart').readAsStringSync();
    expect(gateway, contains('RewardedAd.load('));
    expect(gateway, isNot(contains('InterstitialAd')));
  });

  test(
      'o pedido de anúncio nunca sai com o AdRequest() padrão: carrega a escolha de personalização (M4-T28)',
      () {
    final gateway = File('lib/core/ads/admob_gateway.dart').readAsStringSync();
    final code = gateway.split('\n').map((l) => l.split('//').first).join('\n');
    expect(code, isNot(contains('AdRequest()')));
    expect(code, contains('AdRequest(nonPersonalizedAds: !personalized)'));
  });

  test('a config nativa não declara activity ou view de formato proibido', () {
    final native = <File>[
      File('android/app/src/main/AndroidManifest.xml'),
      File('ios/Runner/Info.plist'),
    ];
    for (final f in native) {
      final text = f.readAsStringSync();
      expect(text, isNot(contains('AdActivity')), reason: f.path);
      expect(text, isNot(contains('GADBannerView')), reason: f.path);
      expect(text, isNot(contains('GADInterstitial')), reason: f.path);
    }
  });

  test(
      'o ID de APP do AdMob está no manifesto e no Info.plist (o SDK não abre sem ele)',
      () {
    expect(
      File('android/app/src/main/AndroidManifest.xml').readAsStringSync(),
      contains('com.google.android.gms.ads.APPLICATION_ID'),
    );
    expect(
      File('ios/Runner/Info.plist').readAsStringSync(),
      contains('GADApplicationIdentifier'),
    );
  });
}
