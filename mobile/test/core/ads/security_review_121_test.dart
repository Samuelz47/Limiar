/// Revisão do Security do #121 (M4-T8, AdMob Rewarded; P-184, D-092):
/// `docs/reviews/m4-t8-121-security-review.md`.
///
/// - **SEC-R121-01**: a guarda de escopo do `ad_formats_test.dart` e do `tools/check_ads_formats.sh`
///   não conhece os nomes do `google_mobile_ads` 9.3.0 que abrem banner, intersticial ou app open
///   **sem** escrever o nome da classe do formato (preloaders, fluid, canal de plataforma).
///   O teste abaixo fecha a brecha no CI; a correção do script fica na P-195.
/// - **SEC-R121-02**: em prod o app aceita o bloco de **teste** do Google vindo do `--dart-define`, e o
///   `Release.xcconfig` sai com o ID de app de teste. Os testes `SEC_R121_02_*` **documentam** o estado
///   de hoje e devem ser **invertidos** quando a P-196 fechar (M4-T28 ou release).
/// - Permissões nativas: o app só declara `INTERNET`; o que o SDK mescla no build vai para a M4-T28.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/ad_units.dart';

/// Tudo do `google_mobile_ads` 9.3.0 que leva a um formato fora do escopo (`AGENTS.md` §4 regra 10),
/// além do que o `ad_formats_test.dart` já barra.
final RegExp _forbiddenExtra = RegExp(
  r'\b(InterstitialAdPreloader|AppOpenAdPreloader|InterstitialAdLoadCallback|'
  r'AppOpenAdLoadCallback|RewardedInterstitialAdLoadCallback|FluidAdManagerBannerAd|'
  r'FluidAdWidget|FluidAdSize|InlineAdaptiveSize|SmartBannerAdSize|BannerAdListener|'
  r'AdManagerBannerAdListener|NativeAdListener|NativeAdOptions|AdWithView)\b',
);

/// O canal de plataforma do plugin: chamá-lo à mão contorna a guarda por nome de classe.
const String _pluginChannel = 'plugins.flutter.io/google_mobile_ads';

Iterable<File> _dartFiles(String dir) => Directory(dir)
    .listSync(recursive: true)
    .whereType<File>()
    .where((f) => f.path.endsWith('.dart'));

String _code(String line) => line.split('//').first;

void main() {
  group(
      'SEC-R121-01: escopo só Rewarded, nomes que a guarda do #121 não conhece',
      () {
    test('nenhum preloader, fluid, listener de banner/nativo no código do app',
        () {
      final hits = <String>[];
      for (final f in _dartFiles('lib')) {
        final lines = f.readAsLinesSync();
        for (var i = 0; i < lines.length; i++) {
          if (_forbiddenExtra.hasMatch(_code(lines[i]))) {
            hits.add('${f.path}:${i + 1}: ${lines[i].trim()}');
          }
        }
      }
      expect(hits, isEmpty, reason: hits.join('\n'));
    });

    test('ninguém fala com o canal de plataforma do plugin de anúncios', () {
      final hits = <String>[
        for (final f in _dartFiles('lib'))
          if (f.readAsStringSync().contains(_pluginChannel)) f.path,
      ];
      expect(hits, isEmpty);
    });

    test('o gateway só usa símbolos do SDK ligados ao Rewarded', () {
      // Lista fechada: um símbolo novo do SDK no gateway pede revisão do Security.
      const allowed = <String>{
        'MobileAds',
        'RewardedAd',
        'AdRequest',
        'RewardedAdLoadCallback',
        'FullScreenContentCallback',
        'ServerSideVerificationOptions',
        'AdWithoutView',
        'RewardItem',
      };
      final src = File('lib/core/ads/admob_gateway.dart')
          .readAsLinesSync()
          .map(_code)
          .join('\n');
      // Tipos do SDK citados no código: maiúscula + `Ad`/`Mobile`/`Reward`/`Server`/`FullScreen`.
      final used = RegExp(
        r'\b((?:[A-Z][A-Za-z]*)?(?:Ad|Ads|Reward|Verification|FullScreen)[A-Za-z]*)\b',
      )
          .allMatches(src)
          .map((m) => m.group(1)!)
          .where((s) => s.startsWith(RegExp('[A-Z]')))
          // tipos do próprio app (rewarded_service.dart)
          .where(
            (s) =>
                !s.startsWith('AdRun') &&
                s != 'RewardedAdGateway' &&
                s != 'AdMobRewardedGateway',
          )
          .toSet();
      expect(
        used.difference(allowed),
        isEmpty,
        reason: 'símbolos novos: $used',
      );
    });
  });

  group('SEC-R121-02: IDs de teste num build de produção (P-196)', () {
    test(
        'SEC_R121_02_prod_aceita_o_bloco_de_teste_do_google: documenta; '
        'inverter quando a P-196 fechar (prod deve devolver null)', () {
      for (final ios in <bool>[false, true]) {
        final test = ios ? kAdMobTestRewardedIos : kAdMobTestRewardedAndroid;
        final id = rewardedAdUnitId(
          flavor: Flavor.prod,
          isIos: ios,
          definedAndroid: kAdMobTestRewardedAndroid,
          definedIos: kAdMobTestRewardedIos,
        );
        expect(
          id,
          test,
          reason: 'hoje o formato de bloco basta; o de teste passa',
        );
        expect(isTestAdUnit(id!), isTrue);
      }
    });

    test(
        'SEC_R121_02_release_xcconfig_sai_com_o_id_de_app_de_teste: documenta; '
        'inverter quando a P-196 fechar', () {
      final release = File('ios/Flutter/Release.xcconfig').readAsStringSync();
      expect(release, contains('ADMOB_APP_ID = $kAdMobTestAppIdIos'));
      // Não há `#include?` de um arquivo local (fora do git) que troque o ID, como o Signing.xcconfig.
      expect(release, isNot(contains('AdMob.xcconfig')));
    });

    test('prod sem --dart-define não cai no ID de teste (falha fechada)', () {
      for (final ios in <bool>[false, true]) {
        expect(
          rewardedAdUnitId(
            flavor: Flavor.prod,
            isIos: ios,
            definedAndroid: '',
            definedIos: '',
          ),
          isNull,
        );
      }
    });
  });

  group('Permissões nativas do #121', () {
    test('o manifesto do app só declara INTERNET (o resto vem do SDK, M4-T28)',
        () {
      final manifest =
          File('android/app/src/main/AndroidManifest.xml').readAsStringSync();
      final perms = RegExp(r'uses-permission\s+android:name="([^"]+)"')
          .allMatches(manifest)
          .map((m) => m.group(1))
          .toList();
      expect(perms, <String>['android.permission.INTERNET']);
    });

    test('o Info.plist não pede rastreamento nem permissão de dispositivo', () {
      final plist = File('ios/Runner/Info.plist').readAsStringSync();
      final usage = RegExp(r'<key>(NS[A-Za-z]+UsageDescription)</key>')
          .allMatches(plist)
          .map((m) => m.group(1))
          .toList();
      // O ATT (`NSUserTrackingUsageDescription`), se a M4-T28 decidir por ele, entra aqui com revisão.
      expect(usage, isEmpty);
    });
  });
}
