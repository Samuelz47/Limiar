/// M4-T34 (D-209): a ponte nativa com o perfil da loja está ligada como o `docs/05` §4.8.5 diz.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/store_platform.dart';

void main() {
  String read(String path) => File(path).readAsStringSync();

  final gradle = read('android/app/build.gradle.kts');
  final manifest = read('android/app/src/main/AndroidManifest.xml');
  final kotlin = read(
    'android/app/src/main/kotlin/tech/mastsoft/limiar/StoreAccountChannel.kt',
  );
  final swift = read('ios/Runner/StoreAccountChannel.swift');

  test('o nome do canal é o mesmo no Dart, no Android e no iOS', () {
    expect(kotlin, contains('"$kStoreChannelName"'));
    expect(swift, contains('"$kStoreChannelName"'));
    for (final method in <String>['signedIn', 'signIn', 'proof']) {
      expect(kotlin, contains('"$method"'));
      expect(swift, contains('"$method"'));
    }
  });

  test('a versão do SDK é a mesma das licenças', () {
    final version = RegExp(r'play-services-games-v2:([0-9.]+)"')
        .firstMatch(gradle)![1]!;
    expect(
      read('tool/gen_native_licenses.py'),
      contains('"play-services-games-v2", "$version"'),
    );
    expect(
      read('assets/LICENSES.md'),
      contains('play-services-games-v2` $version'),
    );
  });

  test('o SDK só se inicializa com os ids no build; o release os exige', () {
    expect(manifest, contains(r'android:enabled="${playGamesEnabled}"'));
    expect(manifest, contains('com.google.android.gms.games.APP_ID'));
    expect(gradle, contains('release && !playGamesReady'));
  });

  test('SEC-R243-04: a activity exportada dos atalhos sai do manifest', () {
    expect(
      RegExp(r'PlayGamesAppShortcutsActivity"\s+tools:node="remove"')
          .hasMatch(manifest),
      isTrue,
    );
    expect(gradle, contains('SEC-R243-04'));
  });

  test('SEC-R243-05: sem convite de perfil na abertura', () {
    expect(
      RegExp(r'SUPPRESS_GAME_PROFILE_CREATION"\s+android:value="true"')
          .hasMatch(manifest),
      isTrue,
    );
  });

  test('nenhum id de console no repositório', () {
    // ids reais entram só pelo build (`-PplayGames…`); no repositório só o nome das propriedades
    final ids = RegExp(r'\d{6,}-[a-z0-9]{8,}\.apps\.googleusercontent\.com');
    for (final path in <String>[
      'android/app/build.gradle.kts',
      'android/app/src/main/AndroidManifest.xml',
      'android/gradle.properties',
      'ios/Runner/Info.plist',
    ]) {
      expect(ids.hasMatch(read(path)), isFalse, reason: path);
    }
  });

  test('só o código de uso único e só o id persistente saem da loja', () {
    // sem escopo extra (tela de consentimento) e sem dado do jogador
    expect(kotlin, contains('requestServerSideAccess(serverClientId, false)'));
    for (final forbidden in <String>[
      'getPlayersClient',
      'displayName',
      'Log.',
      'println',
    ]) {
      expect(kotlin, isNot(contains(forbidden)));
    }
    expect(swift, contains('scopedIDsArePersistent()'));
    for (final forbidden in <String>[
      'displayName',
      'loadPhoto',
      'print(',
      'NSLog',
      'os_log',
    ]) {
      expect(swift, isNot(contains(forbidden)));
    }
  });

  test('iOS: capability Game Center em todas as configurações do app', () {
    expect(
      read('ios/Runner/Runner.entitlements'),
      contains('com.apple.developer.game-center'),
    );
    final project = read('ios/Runner.xcodeproj/project.pbxproj');
    expect(
      'CODE_SIGN_ENTITLEMENTS = Runner/Runner.entitlements;'
          .allMatches(project)
          .length,
      3,
    );
    expect(project, contains('StoreAccountChannel.swift in Sources'));
  });
}
