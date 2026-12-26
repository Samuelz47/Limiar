/// IDs do AdMob usados pelo app (M4-T8, D-085, P-113).
///
/// **dev só usa os IDs de teste públicos do Google**, e o `staging` também, mesmo que um
/// `--dart-define` traga outro: clicar ou assistir a anúncio de produção da própria conta é tráfego
/// inválido e pode suspender a conta AdMob. A única exceção é o **experimento da P-173** (só
/// `staging`, `05` §4.6): bloco próprio em `ADMOB_STAGING_REWARDED_ANDROID`/`_IOS` **junto** do ID
/// do aparelho de teste em `ADMOB_TEST_DEVICE`, que o app registra no SDK antes de pedir o anúncio.
/// Esse bloco é **criado só para o experimento** (nunca um dos blocos de produção) e apagado ou
/// desativado no fim (SEC-R223-01).
/// **prod exige** os IDs reais por `--dart-define`; sem
/// eles, ou com um bloco de teste, não há anúncio (o botão avisa que não há vídeo), em vez de cair
/// num ID de teste (SEC-R121-02, P-196).
///
/// Onde entra cada ID real (antes do release, vêm da conta AdMob do PO):
/// - **ID do bloco Rewarded** (`ca-app-pub-<pub>/<bloco>`): no build do app,
///   `--dart-define=ADMOB_REWARDED_ANDROID=...` e `--dart-define=ADMOB_REWARDED_IOS=...`;
///   e no servidor, `Ads__AdMob__AdUnitIds__0` (e `__1` para o segundo sistema) no compose/`.env`.
///   Com a lista vazia o SSV aceita qualquer `ad_unit` assinado pelo Google (P-113).
/// - **ID do app** (`ca-app-pub-<pub>~<app>`): Android, `-PadmobAppId=...` no Gradle
///   (`android/app/build.gradle.kts`; o build de release **falha** com o ID de teste); iOS,
///   `ADMOB_APP_ID` em `ios/Flutter/AdMob.xcconfig` (fora do git, incluído pelo `Release.xcconfig`;
///   `ios/Runner/Info.plist`, `GADApplicationIdentifier`).
/// Nunca inventar nem commitar ID real neste arquivo.
library;

import '../../app/flavor.dart';

/// Bloco Rewarded de teste do Android, publicado pelo Google
/// (https://developers.google.com/admob/android/test-ads).
const String kAdMobTestRewardedAndroid =
    'ca-app-pub-3940256099942544/5224354917';

/// Bloco Rewarded de teste do iOS, publicado pelo Google
/// (https://developers.google.com/admob/ios/test-ads).
const String kAdMobTestRewardedIos = 'ca-app-pub-3940256099942544/1712485313';

/// ID do app de teste do Android (o do manifesto em dev/staging).
const String kAdMobTestAppIdAndroid = 'ca-app-pub-3940256099942544~3347511713';

/// ID do app de teste do iOS (o do `Info.plist` em dev/staging).
const String kAdMobTestAppIdIos = 'ca-app-pub-3940256099942544~1458002511';

const String _kDefinedAndroid = String.fromEnvironment(
  'ADMOB_REWARDED_ANDROID',
);
const String _kDefinedIos = String.fromEnvironment('ADMOB_REWARDED_IOS');
const String _kStagingAndroid = String.fromEnvironment(
  'ADMOB_STAGING_REWARDED_ANDROID',
);
const String _kStagingIos = String.fromEnvironment(
  'ADMOB_STAGING_REWARDED_IOS',
);
const String _kTestDevice = String.fromEnvironment('ADMOB_TEST_DEVICE');

/// O ID do bloco Rewarded para [flavor] e plataforma, ou `null` se não há (prod sem ID real).
///
/// Os parâmetros `String` existem para teste; no app valem os `--dart-define`.
String? rewardedAdUnitId({
  required Flavor flavor,
  required bool isIos,
  String definedAndroid = _kDefinedAndroid,
  String definedIos = _kDefinedIos,
  String stagingAndroid = _kStagingAndroid,
  String stagingIos = _kStagingIos,
  String testDevice = _kTestDevice,
}) {
  if (flavor != Flavor.prod) {
    final own = _stagingOwnUnit(
      flavor: flavor,
      defined: isIos ? stagingIos : stagingAndroid,
      testDevice: testDevice,
      production: <String>[definedAndroid, definedIos],
    );
    return own ?? (isIos ? kAdMobTestRewardedIos : kAdMobTestRewardedAndroid);
  }
  final id = (isIos ? definedIos : definedAndroid).trim();
  // prod nunca usa um bloco de teste do Google, nem se vier no `--dart-define` (SEC-R121-02, P-196):
  // falha fechada (sem vídeo) em vez de um release sem receita e com o crédito preso em "pendente".
  if (id.isEmpty || !_looksLikeAdUnit(id) || isTestAdUnit(id)) return null;
  return id;
}

/// Os IDs de dispositivo de teste que o gateway registra no SDK antes do pedido: só quando o bloco
/// escolhido é o próprio do `staging`; nos demais casos, vazio (o SDK fica como está).
List<String> admobTestDeviceIds({
  required Flavor flavor,
  required bool isIos,
  String definedAndroid = _kDefinedAndroid,
  String definedIos = _kDefinedIos,
  String stagingAndroid = _kStagingAndroid,
  String stagingIos = _kStagingIos,
  String testDevice = _kTestDevice,
}) {
  final own = _stagingOwnUnit(
    flavor: flavor,
    defined: isIos ? stagingIos : stagingAndroid,
    testDevice: testDevice,
    production: <String>[definedAndroid, definedIos],
  );
  return own == null ? const <String>[] : <String>[testDevice.trim()];
}

/// O bloco próprio do experimento (P-173), ou `null` (usa o público): exige `staging`, um bloco
/// bem formado que não seja de teste **e** um ID de aparelho de teste com o formato que o SDK
/// mostra no log (32 dígitos hexadecimais). Bloco igual a um dos `ADMOB_REWARDED_*` de [production]
/// presentes no mesmo build é recusado: o `staging` nunca usa bloco de produção (SEC-R223-01).
String? _stagingOwnUnit({
  required Flavor flavor,
  required String defined,
  required String testDevice,
  required List<String> production,
}) {
  if (flavor != Flavor.staging) return null;
  if (!RegExp(r'^[0-9A-Fa-f]{32}$').hasMatch(testDevice.trim())) return null;
  final id = defined.trim();
  if (!_looksLikeAdUnit(id) || isTestAdUnit(id)) return null;
  if (production.any((p) => p.trim() == id)) return null;
  return id;
}

/// `ca-app-pub-<16 dígitos>/<10 dígitos>`: o formato de um bloco de anúncio (o ID do app usa `~`).
bool _looksLikeAdUnit(String id) =>
    RegExp(r'^ca-app-pub-\d{16}/\d{10}$').hasMatch(id);

/// Publisher dos IDs de teste públicos do Google (blocos `…/<bloco>` e apps `…~<app>`).
const String kAdMobTestPublisher = 'ca-app-pub-3940256099942544';

/// `true` se [id] é um bloco de teste do Google (qualquer bloco do publisher de teste, não só os dois
/// Rewarded conhecidos: um deles trocado por outro formato de teste não escapa).
bool isTestAdUnit(String id) => id.startsWith('$kAdMobTestPublisher/');
