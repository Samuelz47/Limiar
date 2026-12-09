import 'dart:io';

/// `docs/05-ui-ux-and-visual-style.md` (os testes rodam com `mobile/` como diretório atual).
String readDoc05() =>
    File('../docs/05-ui-ux-and-visual-style.md').readAsStringSync();

/// Trecho entre o cabeçalho [from] e o próximo [to].
String docSection(String doc, String from, String to) {
  final i = doc.indexOf(from);
  final j = doc.indexOf(to, i + from.length);
  if (i < 0 || j < 0) {
    throw StateError('seção "$from" não encontrada no doc 05');
  }
  return doc.substring(i, j);
}
