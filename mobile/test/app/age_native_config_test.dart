/// M4-T43 (D-213): a ponte nativa da idade está ligada como o `docs/05` §4.9.4 diz, e a tabela do
/// MOB-08 é a mesma no doc, no teste em Kotlin e no teste em Swift (os dois rodam no nativo).
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_signal.dart';

import '../support/docs.dart';

typedef _Row = (String lower, String upper, String result);

void main() {
  String read(String path) => File(path).readAsStringSync();
  const kotlinDir = 'android/app/src/main/kotlin/tech/mastsoft/limiar';

  final kotlin = read('$kotlinDir/AgeSignalChannel.kt');
  final kotlinRule = read('$kotlinDir/AgeSignalRule.kt');
  final swift = read('ios/Runner/AgeSignalChannel.swift');
  final swiftRule = read('ios/Runner/AgeSignalRule.swift');

  test('MOB-08: doc, Kotlin e Swift têm a mesma tabela', () {
    String bound(String raw) => RegExp(r'\d+').firstMatch(raw)?[0] ?? '-';
    List<_Row> rows(String source, RegExp row) => <_Row>[
          for (final m in row.allMatches(source))
            (bound(m[1]!), bound(m[2]!), m[3]!),
        ];
    final doc = rows(
      docSection(readDoc05(), '#### 4.9.3', '#### 4.9.4'),
      RegExp(
        r'^\| (?:Google|Apple) \| ([^|]+) \| ([^|]+) \| `(\w+)`',
        multiLine: true,
      ),
    );
    final inKotlin = rows(
      read(
          'android/app/src/test/kotlin/tech/mastsoft/limiar/AgeSignalRuleTest.kt',),
      RegExp(r'Triple\((\w+), (\w+), "(\w+)"\)'),
    );
    final inSwift = rows(
      read('ios/RunnerTests/RunnerTests.swift'),
      RegExp(r'\((\w+), (\w+), "(\w+)"\)'),
    );
    expect(doc, hasLength(9));
    expect(inKotlin, containsAll(doc.toSet()));
    expect(inSwift, inKotlin);
  });

  test('o canal é o mesmo e só passa o resultado da regra', () {
    expect(kotlin, contains('"$kAgeSignalChannelName"'));
    expect(swift, contains('"$kAgeSignalChannelName"'));
    expect(kotlin, contains('reply(ageSignal('));
    expect(swift, contains('return ageSignal('));
  });

  test('SEC-R250-05: o iOS só confere a versão 26', () {
    expect(
      RegExp(r'iOS (\d+(?:\.\d+)?), \*')
          .allMatches(swift)
          .map((m) => m[1])
          .toSet(),
      <String>{'26.0'},
    );
    expect(swift, contains('requestAgeRange(ageGates: 18, in:'));
  });

  test('nada do sinal vai para log nem para o disco', () {
    final sources = <String>[
      kotlin,
      kotlinRule,
      swift,
      swiftRule,
      for (final f in Directory('lib/core/age').listSync().whereType<File>())
        f.readAsStringSync(),
    ];
    for (final forbidden in <String>[
      'Log.',
      'print(',
      'println',
      'NSLog',
      'os_log',
      'Logger',
      'SharedPreferences',
      'UserDefaults',
      'writeNote',
      'dart:developer',
    ]) {
      for (final source in sources) {
        expect(source, isNot(contains(forbidden)));
      }
    }
  });

  test('a versão da biblioteca é fixa e a mesma das licenças', () {
    final version = RegExp(r'play:age-signals:([0-9.]+)"')
        .firstMatch(read('android/app/build.gradle.kts'))![1]!;
    expect(
      read('tool/gen_native_licenses.py'),
      contains('"age-signals", "$version"'),
    );
    expect(read('assets/LICENSES.md'), contains('`age-signals` $version'));
  });

  test('MOB-08 em Kotlin roda no ci-mobile', () {
    expect(
      read('../.github/workflows/ci-mobile.yml'),
      contains('./gradlew :app:testDebugUnitTest'),
    );
  });

  test('iOS: permissão, arquivos no projeto e Game Center só depois', () {
    expect(
      read('ios/Runner/Runner.entitlements'),
      contains('com.apple.developer.declared-age-range'),
    );
    final project = read('ios/Runner.xcodeproj/project.pbxproj');
    for (final file in <String>['AgeSignalChannel', 'AgeSignalRule']) {
      expect('$file.swift in Sources'.allMatches(project), hasLength(2));
    }
    // a entrada automática começa na 1ª chamada do canal, não no `init`
    final store = read('ios/Runner/StoreAccountChannel.swift');
    expect('authenticate()'.allMatches(store), hasLength(2));
    expect(
      store.indexOf('self.authenticate()'),
      greaterThan(store.indexOf('setMethodCallHandler')),
    );
  });
}
