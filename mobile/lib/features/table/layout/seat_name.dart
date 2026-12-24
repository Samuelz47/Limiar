/// Nome no assento do oponente (`docs/05` §4.4, P-544): quando não cabe, encurta sem perder o que
/// distingue um nome do outro. Só exibição: quem identifica o assento é o `playerId`.
library;

/// Formato do nome gerado pelo servidor (`docs/03` §3.5): `Adjetivo_Animal_NNN`.
final RegExp _generated = RegExp(r'^([^_]+)_([^_]+)_(\d+)$');

/// Letras que ficam do adjetivo e do animal. Três bastam para não haver duas palavras da mesma
/// lista com o mesmo começo (`DisplayNames` no servidor; o teste confere).
const int _kept = 3;

const int _tailChars = 4;
const String _ellipsis = '…';

/// O nome inteiro se [fits]; senão `Vel_Lin_318` (nome gerado) ou `começo…fim` (outro formato).
/// Sem nada que caiba, devolve a forma mais curta e quem desenha reduz a fonte.
String seatNameLabel(String name, bool Function(String) fits) {
  if (fits(name)) return name;
  final parts = _generated.firstMatch(name);
  if (parts != null) {
    return '${_head(parts[1]!, _kept)}_${_head(parts[2]!, _kept)}_${parts[3]}';
  }
  final chars = name.runes.toList();
  if (chars.length <= _tailChars + 1) return name;
  final tail = String.fromCharCodes(chars.sublist(chars.length - _tailChars));
  var label = name;
  for (var head = chars.length - _tailChars - 1; head >= 1; head--) {
    label = '${String.fromCharCodes(chars.sublist(0, head))}$_ellipsis$tail';
    if (fits(label)) break;
  }
  return label;
}

String _head(String word, int count) =>
    String.fromCharCodes(word.runes.take(count));
