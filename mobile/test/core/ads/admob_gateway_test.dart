import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/admob_gateway.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

/// P-173 (`05` §4.6): sem registrar o aparelho de teste, o bloco próprio não é pedido.
void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('falha ao registrar o aparelho: nenhum anúncio é pedido', () async {
    // o plugin fala com o nativo ao ser usado pela primeira vez: responde vazio e anota
    final sent = <String>[];
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    const channel = 'plugins.flutter.io/google_mobile_ads';
    messenger.setMockMessageHandler(channel, (message) async {
      sent.add(
        latin1.decode(
          message!.buffer
              .asUint8List(message.offsetInBytes, message.lengthInBytes),
        ),
      );
      return const StandardMethodCodec().encodeSuccessEnvelope(null);
    });
    addTearDown(() => messenger.setMockMessageHandler(channel, null));

    final applied = <List<String>>[];
    final gateway = AdMobRewardedGateway(
      testDeviceIds: const <String>['33BE2250B43518CCDA7DE426D04EE231'],
      applyTestDevices: (ids) async {
        applied.add(ids);
        throw StateError('sem SDK');
      },
    );
    final run = await gateway.loadAndShow(
      adUnitId: 'ca-app-pub-1234567890123456/1234567890',
      userId: 'u',
      customData: 'n',
      personalized: false,
    );

    expect(run, isA<AdRunFailed>());
    expect(applied.single, <String>['33BE2250B43518CCDA7DE426D04EE231']);
    expect(sent.where((m) => m.contains('loadRewardedAd')), isEmpty);
  });
}
