// TEMPORÁRIO (M4-T52): os goldens do repositório são rasterizados no Linux do CI. Este arquivo
// imprime no log as imagens dos goldens que a task mudou, para copiá-las; sai no commit seguinte.
import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';

const Set<String> _wanted = <String>{
  'lobby_com_rest.png',
  'lobby_baixo_texto1_3.png',
  'ipad13_lobby.png',
  'ipad13_perfil.png',
  'perfil.png',
  'perfil_privacidade.png',
};

class _Dump extends LocalFileComparator {
  _Dump(super.testFile);

  @override
  Future<bool> compare(Uint8List imageBytes, Uri golden) {
    final name = golden.pathSegments.last;
    if (_wanted.contains(name)) {
      final data = base64Encode(imageBytes);
      for (var i = 0, n = 0; i < data.length; i += 4000, n++) {
        // ignore: avoid_print
        print('GDUMP|$name|$n|${data.substring(i, math.min(i + 4000, data.length))}|');
      }
    }
    return super.compare(imageBytes, golden);
  }
}

Future<void> testExecutable(FutureOr<void> Function() testMain) async {
  final base = (goldenFileComparator as LocalFileComparator).basedir;
  goldenFileComparator = _Dump(base.resolve('x_test.dart'));
  await testMain();
}
