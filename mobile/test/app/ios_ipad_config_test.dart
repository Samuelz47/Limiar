import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/limiar_app.dart';

/// M4-T42: o projeto iOS declara iPad e só retrato (`docs/05` §4.7).
void main() {
  final plist = File('ios/Runner/Info.plist').readAsStringSync();
  final project =
      File('ios/Runner.xcodeproj/project.pbxproj').readAsStringSync();

  List<String> orientations(String key) {
    final array =
        RegExp('<key>$key</key>\\s*<array>(.*?)</array>', dotAll: true)
            .firstMatch(plist)![1]!;
    return RegExp('<string>(.*?)</string>')
        .allMatches(array)
        .map((m) => m[1]!)
        .toList();
  }

  test('o app sai para iPhone e iPad', () {
    final families = RegExp(r'TARGETED_DEVICE_FAMILY = "?([\d,]+)"?;')
        .allMatches(project)
        .map((m) => m[1])
        .toSet();
    expect(families, <String>{'1,2'});
  });

  test('só retrato, no plist e no app', () {
    const portrait = <String>['UIInterfaceOrientationPortrait'];
    expect(orientations('UISupportedInterfaceOrientations'), portrait);
    expect(orientations('UISupportedInterfaceOrientations~ipad'), portrait);
    expect(
      kAllowedOrientations,
      <DeviceOrientation>[DeviceOrientation.portraitUp],
    );
  });

  test(
      'tela cheia no iPad: sem isso a multitarefa ignora o retrato e a loja '
      'exige as quatro orientações', () {
    expect(
      plist,
      matches(RegExp(r'<key>UIRequiresFullScreen</key>\s*<true/>')),
    );
  });
}
