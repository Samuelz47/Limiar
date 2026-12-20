import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/ad_units.dart';

const String _real = 'ca-app-pub-1234567890123456/1234567890';

void main() {
  group('dev e staging: só IDs de teste do Google (P-113)', () {
    for (final flavor in <Flavor>[Flavor.dev, Flavor.staging]) {
      test('${flavor.name}: teste, mesmo com ID real no --dart-define', () {
        expect(
          rewardedAdUnitId(
            flavor: flavor,
            isIos: false,
            definedAndroid: _real,
            definedIos: _real,
          ),
          kAdMobTestRewardedAndroid,
        );
        expect(
          rewardedAdUnitId(
            flavor: flavor,
            isIos: true,
            definedAndroid: _real,
            definedIos: _real,
          ),
          kAdMobTestRewardedIos,
        );
      });
    }
  });

  group('prod: só o ID real, nunca cai no de teste', () {
    test('usa o ID do --dart-define da plataforma', () {
      expect(
        rewardedAdUnitId(
          flavor: Flavor.prod,
          isIos: false,
          definedAndroid: _real,
        ),
        _real,
      );
      expect(
        rewardedAdUnitId(flavor: Flavor.prod, isIos: true, definedIos: _real),
        _real,
      );
    });

    test('sem ID: null (o app avisa que não há vídeo)', () {
      expect(rewardedAdUnitId(flavor: Flavor.prod, isIos: false), isNull);
      expect(rewardedAdUnitId(flavor: Flavor.prod, isIos: true), isNull);
    });

    test('um bloco de teste do Google no --dart-define é recusado (P-196)', () {
      for (final ios in <bool>[false, true]) {
        for (final testId in <String>[
          kAdMobTestRewardedAndroid,
          kAdMobTestRewardedIos,
          'ca-app-pub-3940256099942544/1033173712',
        ]) {
          expect(
            rewardedAdUnitId(
              flavor: Flavor.prod,
              isIos: ios,
              definedAndroid: testId,
              definedIos: testId,
            ),
            isNull,
            reason: '$testId ios=$ios',
          );
        }
      }
    });

    test('ID malformado ou o ID do APP (~) é recusado', () {
      for (final bad in <String>[
        'lixo',
        'ca-app-pub-1234567890123456~1234567890',
        'ca-app-pub-123/456',
        ' ',
      ]) {
        expect(
          rewardedAdUnitId(
            flavor: Flavor.prod,
            isIos: false,
            definedAndroid: bad,
          ),
          isNull,
          reason: bad,
        );
      }
    });
  });

  test('os blocos de teste são os publicados pelo Google', () {
    expect(isTestAdUnit(kAdMobTestRewardedAndroid), isTrue);
    expect(isTestAdUnit(kAdMobTestRewardedIos), isTrue);
    expect(isTestAdUnit(_real), isFalse);
    expect(
        kAdMobTestRewardedAndroid, startsWith('ca-app-pub-3940256099942544/'),);
    expect(kAdMobTestAppIdIos, startsWith('ca-app-pub-3940256099942544~'));
  });
}
