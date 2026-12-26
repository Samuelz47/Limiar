/// Revisão do Security do #159 (guarda do binário, P-276), antes do merge (D-124):
/// `docs/reviews/m4-159-160-security-review.md`.
library;

import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

/// O pacote Android do SDK de anúncios de nova geração, que o plugin 9.3.0 usa no lugar do atual com
/// `--dart-define=USE_NEXT_GEN_SDK=true`. As classes de anúncio dele têm outro prefixo.
const String _nextGen = 'com.google.android.libraries.ads';

String _script() {
  for (var d = Directory.current; d.path != d.parent.path; d = d.parent) {
    final f = File('${d.path}/tools/check_ads_formats.sh');
    if (f.existsSync()) return f.path;
  }
  throw StateError('tools/check_ads_formats.sh não encontrado');
}

void main() {
  /// SEC-R159-02 (Info), corrigido na P-318: a busca no código nativo também cita o SDK de nova
  /// geração, e o `--source` o recusa.
  test('SEC_R159_02_sdk_nativo_de_nova_geracao_e_recusado_no_source', () {
    final dir = Directory.systemTemp.createTempSync('limiar-r159-');
    addTearDown(() => dir.deleteSync(recursive: true));
    for (final (path, text) in <(String, String)>[
      ('lib/x.dart', ''),
      ('test/x.dart', ''),
      ('ios/Runner/M.swift', ''),
      (
        'android/app/src/main/kotlin/M.kt',
        'import $_nextGen.mobile.sdk.banner.AdView\n',
      ),
    ]) {
      File('${dir.path}/$path')
        ..createSync(recursive: true)
        ..writeAsStringSync(text);
    }
    final r = Process.runSync('bash', <String>[
      _script(),
      '--source',
      dir.path,
    ]);
    expect(r.exitCode, 1, reason: '${r.stderr}'); // SEC-R159-02
    expect('${r.stderr}', contains('código nativo do app usa o SDK'));
  });

  test('o projeto Android do app não usa o SDK de nova geração', () {
    final hits = <String>[];
    var seen = 0;
    for (final f in <FileSystemEntity>[
      ...Directory('android/app/src').listSync(recursive: true),
      File('android/app/build.gradle.kts'),
      File('android/build.gradle.kts'),
      File('android/settings.gradle.kts'),
      File('android/gradle.properties'),
    ]) {
      if (f is! File) continue;
      seen++;
      final text = latin1.decode(f.readAsBytesSync());
      if (text.contains(_nextGen) || text.contains('USE_NEXT_GEN_SDK')) {
        hits.add(f.path);
      }
    }
    expect(seen, greaterThan(4));
    expect(hits, isEmpty);
  });
}
