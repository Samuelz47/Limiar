/// Licenças no `LicenseRegistry`, mostradas em Perfil > Licenças: as fontes empacotadas (SIL OFL
/// 1.1, P-65) e as bibliotecas nativas (P-548), que o Flutter não registra sozinho. As dos pacotes
/// Dart entram sozinhas: o Flutter registra o `LICENSE` de cada pacote no build.
///
/// As nativas cobrem os SDKs diretos (origem em `assets/LICENSES.md`); o inventário transitivo do
/// Gradle e dos pods é a P-549.
library;

import 'dart:convert';
import 'dart:io' show gzip;

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart' show rootBundle;

import 'native_licenses.g.dart';

/// Família como aparece na tela → texto da licença no bundle (`pubspec.yaml`).
const Map<String, String> kFontLicenses = <String, String>{
  'Pixelify Sans': 'assets/fonts/OFL-PixelifySans.txt',
  'Silkscreen': 'assets/fonts/OFL-Silkscreen.txt',
};

bool _registered = false;

/// Chamar uma vez, no `main`: fontes e bibliotecas nativas. Repetir não duplica.
void registerFontLicenses() {
  if (_registered) return;
  _registered = true;
  LicenseRegistry.addLicense(fontLicenses);
  LicenseRegistry.addLicense(nativeLicenses);
}

Stream<LicenseEntry> fontLicenses() async* {
  for (final font in kFontLicenses.entries) {
    yield LicenseEntryWithLineBreaks(
      <String>[font.key],
      await rootBundle.loadString(font.value),
    );
  }
}

/// Os avisos das bibliotecas que vão no binário **desta** plataforma.
Stream<LicenseEntry> nativeLicenses() => switch (defaultTargetPlatform) {
      TargetPlatform.android => Stream<LicenseEntry>.fromIterable(_android()),
      TargetPlatform.iOS => Stream<LicenseEntry>.fromIterable(_ios()),
      _ => const Stream<LicenseEntry>.empty(),
    };

String _unpack(String base64Gzip) =>
    utf8.decode(gzip.decode(base64.decode(base64Gzip.replaceAll('\n', ''))));

LicenseEntry _entry(String name, String text) =>
    LicenseEntryWithLineBreaks(<String>[name], text);

/// Uma biblioteca sob a Apache 2.0: de quem é e o texto da licença.
LicenseEntry _apache(String name, String components) => _entry(
    name,
    '$components\n\nLicenciado sob a Apache License 2.0.\n\n'
    '$kApacheLicense');

/// Avisos que as entradas anteriores não trazem; os repetidos vão só pelo nome, com o lugar em que
/// o texto já está ([shownIn]).
Iterable<LicenseEntry> _extraNotices(
  String name,
  String packed, {
  String shownIn = 'na entrada AdMob e UMP',
}) sync* {
  final notices = jsonDecode(_unpack(packed)) as Map<String, Object?>;
  final repeated = (notices['repeated']! as List<Object?>).cast<String>();
  if (repeated.isNotEmpty) {
    yield _entry(
      name,
      'Também inclui os componentes abaixo, com os mesmos avisos já mostrados '
      '$shownIn: ${repeated.join(', ')}.',
    );
  }
  for (final item in (notices['new']! as List<Object?>).cast<List<Object?>>()) {
    final components = (item[0]! as List<Object?>).cast<String>();
    yield _entry(
      name,
      'Componentes: ${components.join(', ')}\n\n${item[1]! as String}',
    );
  }
}

Iterable<LicenseEntry> _android() sync* {
  const admob = 'AdMob e UMP (Android)';
  yield _entry(
    admob,
    'Google Mobile Ads SDK (play-services-ads) e User Messaging Platform, do '
    'Google. Distribuídos sob a Android Software Development Kit License: '
    'https://developer.android.com/studio/terms\n\n'
    'Abaixo, os termos e depois os avisos que o Google publica dentro desses '
    'SDKs.',
  );
  yield _entry(admob, _unpack(kAndroidSdkTerms));
  final notices = jsonDecode(_unpack(kAndroidAdsNotices)) as List<Object?>;
  String? protobuf;
  for (final item in notices.cast<List<Object?>>()) {
    final components = (item[0]! as List<Object?>).cast<String>();
    final text = item[1]! as String;
    if (components.contains('Protocol Buffers')) protobuf = text;
    yield _entry(admob, 'Componentes: ${components.join(', ')}\n\n$text');
  }
  const games = 'Google Play Games (Android)';
  yield _entry(
    games,
    'Play Games Services (play-services-games-v2) e play-services-base, do '
    'Google. Distribuídos sob a Android Software Development Kit License: '
    'https://developer.android.com/studio/terms (os termos estão na entrada '
    'AdMob e UMP).',
  );
  yield* _extraNotices(games, kAndroidGamesNotices);
  const age = 'Play Age Signals (Android)';
  yield _entry(
    age,
    'Play Age Signals (age-signals), do Google, distribuído sob a Android '
    'Software Development Kit License: https://developer.android.com/studio/terms '
    '(os termos estão na entrada AdMob e UMP). Traz o Play Core (core-common), '
    'do Google, sob os Play Core Software Development Kit Terms of Service: '
    'https://developer.android.com/guide/playcore/license',
  );
  yield* _extraNotices(age, kAndroidAgeNotices);
  yield* _billing();
  yield _apache(
    'AndroidX',
    'Bibliotecas AndroidX (Jetpack), do The Android Open Source Project.',
  );
  yield _apache(
    'Kotlin (Android)',
    'Biblioteca padrão do Kotlin e kotlinx.coroutines, do Kotlin Team '
        '(JetBrains).',
  );
  yield _apache('Tink (Android)', 'Tink (tink-android), do Google.');
  // O Tink leva dentro dele uma cópia do Protocol Buffers, sob outra licença.
  yield _entry(
    'Tink (Android)',
    'Inclui o Protocol Buffers:\n\n${protobuf!}',
  );
  yield _apache('Error Prone (Android)', 'error_prone_annotations, do Google.');
}

/// Cobrança do Google Play (M4-T40): o `billing` e o que ele traz.
Iterable<LicenseEntry> _billing() sync* {
  const billing = 'Cobrança do Google Play (Android)';
  yield _entry(
    billing,
    'Google Play Billing Library (billing), play-services-location e '
    'play-services-places-placereport, do Google. Distribuídos sob a Android '
    'Software Development Kit License: '
    'https://developer.android.com/studio/terms (os termos estão na entrada '
    'AdMob e UMP).',
  );
  yield* _extraNotices(
    billing,
    kAndroidBillingNotices,
    shownIn: 'nas entradas AdMob e UMP e Google Play Games',
  );
  yield _apache(
    'DataTransport (Android)',
    'transport-api, transport-backend-cct e transport-runtime (Google '
        'DataTransport), firebase-encoders e javax.inject, do Google e dos '
        'autores do JSR-330.',
  );
}

Iterable<LicenseEntry> _ios() sync* {
  yield _entry(
    'AdMob (iOS)',
    'Google Mobile Ads SDK. Copyright 2026 Google LLC.\n\n'
        '${_unpack(kIosAdsNotices)}',
  );
  yield _entry(
    'UMP (iOS)',
    'Google User Messaging Platform. Copyright 2025 Google LLC.',
  );
}
