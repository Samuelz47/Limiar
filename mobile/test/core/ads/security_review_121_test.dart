/// Revisão do Security do #121 (M4-T8, AdMob Rewarded; P-184, D-092):
/// `docs/reviews/m4-t8-121-security-review.md`.
///
/// - **SEC-R121-01**: a guarda de escopo do `ad_formats_test.dart` e do `tools/check_ads_formats.sh`
///   não conhece os nomes do `google_mobile_ads` 9.3.0 que abrem banner, intersticial ou app open
///   **sem** escrever o nome da classe do formato (preloaders, fluid, canal de plataforma).
///   O teste abaixo fecha a brecha no CI; a correção do script fica na P-195.
/// - **SEC-R121-02**: em prod o app aceitava o bloco de **teste** do Google vindo do `--dart-define`, e o
///   `Release.xcconfig` saía com o ID de app de teste. **Invertidos na M4-T28 (D-096, P-196)**: os
///   testes `SEC_R121_02_*` agora exigem a recusa. O lado do CI/release (`check_release_defines.sh`,
///   `check_ads_formats.sh --binary --release` no `ci-mobile.yml`) fica para a M4-T16.
/// - Permissões nativas: M4-T28 (P-198) declara `AD_ID` e o ATT (`NSUserTrackingUsageDescription`).
///   S1-T17 declara câmera para leitura de QR sob toque. Novas permissões e descrições pedem revisão.
/// - M4-T28 (D-096): o `consent_gateway.dart` (UMP) é o segundo arquivo que importa o SDK, com lista
///   fechada de símbolos própria (a revisão do Security do PR da M4-T28 aprova a lista).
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

Iterable<File> _dartFiles(String dir) =>
    Directory(dir)
        .listSync(recursive: true)
        .whereType<File>()
        .where((f) => f.path.endsWith('.dart'));

String _code(String line) => line.split('//').first;

void main() {
  group(
    'SEC-R121-01: escopo só Rewarded, nomes que a guarda do #121 não conhece',
    () {
      test(
        'nenhum preloader, fluid, listener de banner/nativo no código do app',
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
        },
      );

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
          // P-530 (D-201): teto de classificação; não pede nem mostra anúncio.
          'MaxAdContentRating',
        };
        final src = File('lib/core/ads/admob_gateway.dart')
            .readAsLinesSync()
            .map(_code)
            .join('\n');
        // Tipos do SDK citados no código: maiúscula + `Ad`/`Mobile`/`Reward`/`Server`/`FullScreen`.
        final used =
            RegExp(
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
    },
  );

  group('M4-T28: o gateway do UMP (consent_gateway.dart)', () {
    test('só usa símbolos de consentimento do SDK, nenhum de anúncio', () {
      // Lista fechada: um símbolo novo do SDK aqui pede revisão do Security.
      const allowed = <String>{
        'ConsentInformation',
        'ConsentRequestParameters',
        'ConsentDebugSettings',
        'ConsentForm',
        'ConsentStatus',
        'FormError',
        'DebugGeography',
        'PrivacyOptionsRequirementStatus',
      };
      final src = File('lib/core/ads/consent_gateway.dart')
          .readAsLinesSync()
          .map(_code)
          .join('\n');
      final used = RegExp(
        r'\b(Consent[A-Za-z]*|FormError|DebugGeography|PrivacyOptions[A-Za-z]*|UserMessaging[A-Za-z]*)\b',
      ).allMatches(src).map((m) => m.group(1)!).toSet();
      expect(
        used.difference(allowed),
        isEmpty,
        reason: 'símbolos novos: $used',
      );
      // Nada de anúncio: o `MobileAds.initialize` e o pedido ficam no admob_gateway.dart.
      final adSymbols = RegExp(
        r'\b(MobileAds|RewardedAd|AdRequest|RewardItem|ServerSideVerificationOptions|'
        r'FullScreenContentCallback|AdWithoutView|AdWithView)\b',
      ).allMatches(src).map((m) => m.group(0)).toList();
      expect(adSymbols, isEmpty);
    });

    test('o consentimento não inicializa nem pede anúncio: o init fica no admob_gateway.dart', () {
      final consent = File('lib/core/ads/consent_gateway.dart')
          .readAsStringSync();
      expect(consent, isNot(contains('.initialize(')));
      expect(consent, isNot(contains('.load(')));
    });
  });

  group('SEC-R121-02: IDs de teste num build de produção (P-196, fechado na M4-T28)', () {
    test('SEC_R121_02_prod_recusa_o_bloco_de_teste_do_google (invertido)', () {
      for (final ios in <bool>[false, true]) {
        expect(
          rewardedAdUnitId(
            flavor: Flavor.prod,
            isIos: ios,
            definedAndroid: kAdMobTestRewardedAndroid,
            definedIos: kAdMobTestRewardedIos,
          ),
          isNull,
          reason: 'prod com bloco de teste: sem vídeo, não crédito de teste',
        );
      }
      // qualquer bloco do publisher de teste, não só os dois Rewarded conhecidos
      expect(
        rewardedAdUnitId(
          flavor: Flavor.prod,
          isIos: false,
          definedAndroid: 'ca-app-pub-3940256099942544/1033173712',
        ),
        isNull,
      );
    });

    test('SEC_R121_02_release_xcconfig_deixa_o_id_real_entrar_por_arquivo_local (invertido)', () {
      final release = File('ios/Flutter/Release.xcconfig').readAsStringSync();
      // O padrão local continua o de teste, mas há um `#include?` de um arquivo fora do git DEPOIS
      // dele (como o Signing.xcconfig), de modo que o ID real do release o substitui.
      expect(release, contains('ADMOB_APP_ID = $kAdMobTestAppIdIos'));
      expect(release, contains('#include? "AdMob.xcconfig"'));
      expect(
        release.indexOf('#include? "AdMob.xcconfig"'),
        greaterThan(release.indexOf('ADMOB_APP_ID =')),
      );
      expect(
        File('ios/.gitignore').readAsStringSync(),
        contains('Flutter/AdMob.xcconfig'),
      );
    });

    test('o Gradle recusa um build de release com o ID de app de teste', () {
      final gradle = File('android/app/build.gradle.kts').readAsStringSync();
      expect(gradle, contains(kAdMobTestPublisher));
      expect(gradle, contains('taskGraph.whenReady'));
      expect(gradle, contains('GradleException'));
      expect(gradle, contains('endsWith("Release")'));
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

  group('Permissões nativas (#121, M4-T28 / P-198)', () {
    test('o manifesto do app declara INTERNET, CAMERA e AD_ID', () {
      // sem os comentários XML (o do AD_ID cita o `tools:node` para explicar)
      final manifest = File('android/app/src/main/AndroidManifest.xml')
          .readAsStringSync()
          .replaceAll(RegExp(r'<!--.*?-->', dotAll: true), '');
      final perms = RegExp(r'uses-permission\s+android:name="([^"]+)"')
          .allMatches(manifest)
          .map((m) => m.group(1))
          .toList();
      expect(perms, <String>[
        'android.permission.INTERNET',
        'android.permission.CAMERA',
        // M4-T28 (P-198): declarada e mantida (pedido personalizado, com consentimento). Tirá-la
        // (`tools:node="remove"`) só com a decisão do PO de ser sempre não personalizado e o Security.
        'com.google.android.gms.permission.AD_ID',
      ]);
      // Só as activities dos atalhos do Play Games (SEC-R243-04) e do leitor padrão do ZXing
      // (S1-T17, que usa BarcodeView na tela interna).
      expect(
        RegExp(r'<([\w-]+)\s+android:name="([^"]+)"\s+tools:node="remove"')
            .allMatches(manifest)
            .map((m) => '${m[1]} ${m[2]}')
            .toList(),
        <String>[
          'activity com.journeyapps.barcodescanner.CaptureActivity',
          'activity com.google.android.gms.games.internal.v2.appshortcuts.PlayGamesAppShortcutsActivity',
        ],
      );
      expect('tools:node='.allMatches(manifest), hasLength(2));
      expect(manifest, isNot(contains('tools:remove')));
    });

    test('o Info.plist só declara câmera e o rastreamento do ATT', () {
      final plist = File('ios/Runner/Info.plist').readAsStringSync();
      final usage = RegExp(r'<key>(NS[A-Za-z]+UsageDescription)</key>')
          .allMatches(plist)
          .map((m) => m.group(1))
          .toList();
      expect(usage, <String>[
        'NSCameraUsageDescription',
        'NSUserTrackingUsageDescription',
      ]);
    });
  });
}
