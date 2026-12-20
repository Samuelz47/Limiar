/// IDs do AdMob usados pelo app (M4-T8, D-085, P-113).
///
/// **dev e staging só usam os IDs de teste públicos do Google**, mesmo que um `--dart-define` traga
/// outro: clicar ou assistir a anúncio de produção da própria conta em aparelho de teste é tráfego
/// inválido e pode suspender a conta AdMob. **prod exige** os IDs reais por `--dart-define`; sem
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

const String _kDefinedAndroid =
    String.fromEnvironment('ADMOB_REWARDED_ANDROID');
const String _kDefinedIos = String.fromEnvironment('ADMOB_REWARDED_IOS');

/// O ID do bloco Rewarded para [flavor] e plataforma, ou `null` se não há (prod sem ID real).
///
/// [definedAndroid] e [definedIos] existem para teste; no app valem os `--dart-define`.
String? rewardedAdUnitId({
  required Flavor flavor,
  required bool isIos,
  String definedAndroid = _kDefinedAndroid,
  String definedIos = _kDefinedIos,
}) {
  if (flavor != Flavor.prod) {
    return isIos ? kAdMobTestRewardedIos : kAdMobTestRewardedAndroid;
  }
  final id = (isIos ? definedIos : definedAndroid).trim();
  // prod nunca usa um bloco de teste do Google, nem se vier no `--dart-define` (SEC-R121-02, P-196):
  // falha fechada (sem vídeo) em vez de um release sem receita e com o crédito preso em "pendente".
  if (id.isEmpty || !_looksLikeAdUnit(id) || isTestAdUnit(id)) return null;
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
