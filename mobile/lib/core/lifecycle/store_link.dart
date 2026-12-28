/// Página do app na loja, para o `ATUALIZAR` de `ClientOutdated` (D-275, docs/05 §4.3).
library;

import 'package:flutter/foundation.dart' show TargetPlatform;

/// O `applicationId` de `android/app/build.gradle.kts`.
const String kPlayPackageName = 'tech.mastsoft.limiar';

/// ID numérico do app na App Store ("ID Apple"), por `--dart-define=APP_STORE_ID=…`. Vazio até o
/// build o passar; o release o exige (`tools/check_release_defines.sh`).
const String kAppStoreId = String.fromEnvironment('APP_STORE_ID');

final RegExp _appStoreId = RegExp(r'^[1-9][0-9]*$');

/// `null` quando não há página para abrir: iOS sem um [appStoreId] válido, ou outra plataforma.
Uri? storeUrl(TargetPlatform platform, {String appStoreId = kAppStoreId}) =>
    switch (platform) {
      TargetPlatform.android => Uri.https(
        'play.google.com',
        '/store/apps/details',
        <String, String>{'id': kPlayPackageName},
      ),
      TargetPlatform.iOS when _appStoreId.hasMatch(appStoreId) => Uri.https(
        'apps.apple.com',
        '/app/id$appStoreId',
      ),
      _ => null,
    };
