import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/admob_gateway.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

/// Liga um canal de mentira do plugin e devolve o que o app mandou, em ordem.
List<String> _recordChannel() {
  // o plugin fala com o nativo ao ser usado pela primeira vez: responde vazio e anota
  final sent = <String>[];
  final messenger =
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
  const channel = 'plugins.flutter.io/google_mobile_ads';
  messenger.setMockMessageHandler(channel, (message) async {
    sent.add(
      latin1.decode(
        message!.buffer.asUint8List(
          message.offsetInBytes,
          message.lengthInBytes,
        ),
      ),
    );
    return const StandardMethodCodec().encodeSuccessEnvelope(null);
  });
  addTearDown(() => messenger.setMockMessageHandler(channel, null));
  return sent;
}

Future<AdRunResult> _run(AdMobRewardedGateway gateway) => gateway.loadAndShow(
  adUnitId: 'ca-app-pub-1234567890123456/1234567890',
  userId: 'u',
  customData: 'n',
  personalized: false,
);

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('teto por plataforma (D-201): iOS MA, Android T', () {
    expect(maxAdContentRatingFor(isIos: true), 'MA');
    expect(maxAdContentRatingFor(isIos: false), 'T');
    expect(
      File('lib/core/ads/rewarded_factory.dart').readAsStringSync(),
      contains('maxAdContentRatingFor(isIos: ios)'),
    );
  });

  for (final rating in <String>['T', 'MA']) {
    test('P-530: o teto $rating vai ao SDK antes do initialize e do 1º load', () async {
      final sent = _recordChannel();
      // o anúncio nunca carrega no canal de mentira: não esperar o fim
      unawaited(_run(AdMobRewardedGateway(maxAdContentRating: rating)));
      for (
        var i = 0;
        i < 100 && !sent.any((m) => m.contains('loadRewardedAd'));
        i++
      ) {
        await Future<void>.delayed(const Duration(milliseconds: 10));
      }
      int at(String method) => sent.indexWhere((m) => m.contains(method));
      final config = at('MobileAds#updateRequestConfiguration');
      expect(config, greaterThanOrEqualTo(0));
      // no canal: a chave, o tipo texto (7), o tamanho e o valor
      expect(
        sent[config],
        contains(
          'maxAdContentRating\u0007${String.fromCharCode(rating.length)}$rating',
        ),
      );
      expect(config, lessThan(at('MobileAds#initialize')));
      expect(at('MobileAds#initialize'), lessThan(at('loadRewardedAd')));
    });
  }

  // P-173 (`05` §4.6) e P-530: sem a configuração aplicada, nada é pedido.
  test('falha ao aplicar a configuração: nenhum anúncio é pedido', () async {
    final sent = _recordChannel();
    // sem importar o SDK (a guarda só deixa os gateways): anota o que interessa
    final applied = <(String?, List<String>?)>[];
    final gateway = AdMobRewardedGateway(
      maxAdContentRating: 'T',
      testDeviceIds: const <String>['33BE2250B43518CCDA7DE426D04EE231'],
      applyConfiguration: (configuration) async {
        applied.add((
          configuration.maxAdContentRating,
          configuration.testDeviceIds,
        ));
        throw StateError('sem SDK');
      },
    );

    expect(await _run(gateway), isA<AdRunFailed>());
    expect(applied.single.$1, 'T');
    expect(applied.single.$2, <String>['33BE2250B43518CCDA7DE426D04EE231']);
    expect(sent.where((m) => m.contains('loadRewardedAd')), isEmpty);
    expect(sent.where((m) => m.contains('MobileAds#initialize')), isEmpty);
  });
}
