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

  group('P-173: bloco próprio só no staging e com aparelho de teste', () {
    const device = '33BE2250B43518CCDA7DE426D04EE231';

    String? unit(
      Flavor flavor, {
      String own = _real,
      String testDevice = device,
      bool ios = false,
    }) => rewardedAdUnitId(
      flavor: flavor,
      isIos: ios,
      definedAndroid: '',
      definedIos: '',
      stagingAndroid: ios ? '' : own,
      stagingIos: ios ? own : '',
      testDevice: testDevice,
    );

    List<String> devices(
      Flavor flavor, {
      String own = _real,
      String testDevice = device,
      bool ios = false,
    }) => admobTestDeviceIds(
      flavor: flavor,
      isIos: ios,
      stagingAndroid: ios ? '' : own,
      stagingIos: ios ? own : '',
      testDevice: testDevice,
    );

    String public(bool ios) =>
        ios ? kAdMobTestRewardedIos : kAdMobTestRewardedAndroid;

    for (final ios in <bool>[false, true]) {
      test('staging com os dois: bloco próprio e aparelho (ios=$ios)', () {
        expect(unit(Flavor.staging, ios: ios), _real);
        expect(devices(Flavor.staging, ios: ios), <String>[device]);
        // o ID do iOS sai em minúsculas no log do SDK
        expect(
          devices(Flavor.staging, ios: ios, testDevice: device.toLowerCase()),
          <String>[device.toLowerCase()],
        );
      });

      test('falta ou está errado um dos dois: bloco público (ios=$ios)', () {
        for (final c in <(String, String)>[
          ('', device),
          (_real, ''),
          ('', ''),
          (_real, ' '),
          (_real, 'meu-celular'),
          (_real, '33BE2250'),
          (public(ios), device),
          ('ca-app-pub-1234567890123456~1234567890', device),
          ('lixo', device),
        ]) {
          final (own, d) = c;
          expect(
            unit(Flavor.staging, own: own, testDevice: d, ios: ios),
            public(ios),
            reason: '$c',
          );
          expect(
            devices(Flavor.staging, own: own, testDevice: d, ios: ios),
            isEmpty,
            reason: '$c',
          );
        }
      });

      test('dev ignora os dois; prod não muda (ios=$ios)', () {
        expect(unit(Flavor.dev, ios: ios), public(ios));
        expect(devices(Flavor.dev, ios: ios), isEmpty);
        // sem `ADMOB_REWARDED_*`, o prod segue sem vídeo: o do staging não serve
        expect(unit(Flavor.prod, ios: ios), isNull);
        expect(devices(Flavor.prod, ios: ios), isEmpty);
      });
    }

    test(
      'SEC-R223-01: bloco igual a um de produção do mesmo build: público',
      () {
        for (final ios in <bool>[false, true]) {
          for (final (android, apple) in <(String, String)>[
            (_real, ''),
            ('', _real),
            (' $_real ', ''),
          ]) {
            expect(
              rewardedAdUnitId(
                flavor: Flavor.staging,
                isIos: ios,
                definedAndroid: android,
                definedIos: apple,
                stagingAndroid: _real,
                stagingIos: _real,
                testDevice: device,
              ),
              public(ios),
            );
            expect(
              admobTestDeviceIds(
                flavor: Flavor.staging,
                isIos: ios,
                definedAndroid: android,
                definedIos: apple,
                stagingAndroid: _real,
                stagingIos: _real,
                testDevice: device,
              ),
              isEmpty,
            );
          }
        }
      },
    );

    test('o bloco do outro sistema não vale', () {
      expect(
        rewardedAdUnitId(
          flavor: Flavor.staging,
          isIos: true,
          stagingAndroid: _real,
          stagingIos: '',
          testDevice: device,
        ),
        kAdMobTestRewardedIos,
      );
    });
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
      kAdMobTestRewardedAndroid,
      startsWith('ca-app-pub-3940256099942544/'),
    );
    expect(kAdMobTestAppIdIos, startsWith('ca-app-pub-3940256099942544~'));
  });
}
