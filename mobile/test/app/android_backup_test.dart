import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

/// SEC-M4L2-09 (b): confere o manifest de ORIGEM e as regras. O manifest mesclado (com os plugins) é
/// conferido pelo Gradle em todo build (`check*BackupManifest`, no job `android-apk` do CI).
void main() {
  String read(String path) => File(path)
      .readAsStringSync()
      .replaceAll(RegExp(r'<!--.*?-->', dotAll: true), '');

  test('o manifest desliga o backup e aponta as regras de extração', () {
    final app = RegExp(r'<application\b[^>]*>')
        .firstMatch(read('android/app/src/main/AndroidManifest.xml'))!
        .group(0)!;
    expect(app, contains('android:allowBackup="false"'));
    expect(
      app,
      contains('android:dataExtractionRules="@xml/data_extraction_rules"'),
    );
  });

  test('nuvem e transferência entre aparelhos excluem todos os domínios', () {
    final xml = read('android/app/src/main/res/xml/data_extraction_rules.xml');
    expect(xml, isNot(contains('<include')));
    for (final section in <String>['cloud-backup', 'device-transfer']) {
      final body = RegExp('<$section>(.*?)</$section>', dotAll: true)
          .firstMatch(xml)!
          .group(1)!;
      final excluded = RegExp(r'<exclude domain="(\w+)" path="\."\s*/>')
          .allMatches(body)
          .map((m) => m.group(1)!)
          .toSet();
      expect(
        excluded,
        <String>{
          for (final p in <String>['', 'device_'])
            for (final d in <String>['root', 'file', 'database', 'sharedpref'])
              '$p$d',
          'external',
        },
        reason: section,
      );
    }
  });
}
