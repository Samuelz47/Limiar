/// PNG de 24 bits (RGB, sem canal alfa), como o Google Play pede. O `ui.Image.toByteData` só grava
/// PNG com alfa.
library;

import 'dart:io';
import 'dart:typed_data';

/// [rgba] tem `width × height × 4` bytes e precisa ser todo opaco.
void writeRgbPng(String path, Uint8List rgba, int width, int height) {
  assert(rgba.length == width * height * 4);
  final raw = Uint8List(height * (width * 3 + 1));
  var o = 0;
  for (var y = 0; y < height; y++) {
    raw[o++] = 0; // sem filtro
    for (var x = 0; x < width; x++) {
      final i = (y * width + x) * 4;
      if (rgba[i + 3] != 255) {
        throw StateError('pixel transparente em $x,$y de $path');
      }
      raw[o++] = rgba[i];
      raw[o++] = rgba[i + 1];
      raw[o++] = rgba[i + 2];
    }
  }
  final header = ByteData(13)
    ..setUint32(0, width)
    ..setUint32(4, height)
    ..setUint8(8, 8) // bits por canal
    ..setUint8(9, 2); // RGB
  File(path)
    ..createSync(recursive: true)
    ..writeAsBytesSync(<int>[
      0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, //
      ..._chunk('IHDR', header.buffer.asUint8List()),
      ..._chunk('IDAT', ZLibCodec(level: 9).encode(raw)),
      ..._chunk('IEND', const <int>[]),
    ]);
}

List<int> _chunk(String type, List<int> data) {
  final body = <int>[...type.codeUnits, ...data];
  var crc = 0xFFFFFFFF;
  for (final b in body) {
    crc ^= b;
    for (var k = 0; k < 8; k++) {
      crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
    }
  }
  Uint8List u32(int v) => (ByteData(4)..setUint32(0, v)).buffer.asUint8List();
  return <int>[...u32(data.length), ...body, ...u32(crc ^ 0xFFFFFFFF)];
}
