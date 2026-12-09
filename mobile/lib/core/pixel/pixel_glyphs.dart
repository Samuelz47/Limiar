/// Glifos bitmap de 5×7 px de arte do `PixelDigits` (`docs/05` §2.3): `0–9`, `−`, `+`, `k`, `M`
/// e a vírgula decimal (`12,5k`, formato pt-BR do mesmo §2.3). Fonte própria, desenhada à mão.
///
/// Cada linha é uma string de [glyphHeight] linhas; `X` = pixel aceso. Todos os glifos têm a
/// mesma largura ([glyphWidth], inclusive `−`/`+`/`k`/`M`) — é isso que mantém o count-up sem
/// "pular". A vírgula é a única exceção (2 px), e tem sempre a mesma largura.
abstract final class PixelGlyphs {
  static const int glyphWidth = 5;
  static const int glyphHeight = 7;

  /// Espaço entre glifos, em px de glifo.
  static const int gap = 1;

  static const Map<String, List<String>> _bitmaps = <String, List<String>>{
    '0': ['.XXX.', 'X...X', 'X..XX', 'X.X.X', 'XX..X', 'X...X', '.XXX.'],
    '1': ['..X..', '.XX..', '..X..', '..X..', '..X..', '..X..', '.XXX.'],
    '2': ['.XXX.', 'X...X', '....X', '...X.', '..X..', '.X...', 'XXXXX'],
    '3': ['.XXX.', 'X...X', '....X', '..XX.', '....X', 'X...X', '.XXX.'],
    '4': ['...X.', '..XX.', '.X.X.', 'X..X.', 'XXXXX', '...X.', '...X.'],
    '5': ['XXXXX', 'X....', 'XXXX.', '....X', '....X', 'X...X', '.XXX.'],
    '6': ['..XX.', '.X...', 'X....', 'XXXX.', 'X...X', 'X...X', '.XXX.'],
    '7': ['XXXXX', '....X', '...X.', '..X..', '.X...', '.X...', '.X...'],
    '8': ['.XXX.', 'X...X', 'X...X', '.XXX.', 'X...X', 'X...X', '.XXX.'],
    '9': ['.XXX.', 'X...X', 'X...X', '.XXXX', '....X', '...X.', '.XX..'],
    '−': ['.....', '.....', '.....', 'XXXXX', '.....', '.....', '.....'],
    '+': ['.....', '..X..', '..X..', 'XXXXX', '..X..', '..X..', '.....'],
    'k': ['X....', 'X....', 'X..X.', 'X.X..', 'XX...', 'X.X..', 'X..X.'],
    'M': ['X...X', 'XX.XX', 'X.X.X', 'X.X.X', 'X...X', 'X...X', 'X...X'],
    ',': ['..', '..', '..', '..', '.X', '.X', 'X.'],
  };

  /// O hífen ASCII vale o sinal de menos (U+2212).
  static String _normalize(String char) => char == '-' ? '−' : char;

  static bool supports(String char) => _bitmaps.containsKey(_normalize(char));

  /// Linhas do glifo, ou `null` para caractere sem glifo (desenha em branco, com a largura cheia).
  static List<String>? bitmap(String char) => _bitmaps[_normalize(char)];

  /// Largura do glifo em px de glifo (5; vírgula 2; sem glifo: 5).
  static int widthOf(String char) => bitmap(char)?.first.length ?? glyphWidth;

  /// Largura total de [text] em px de glifo: glifos + [gap] entre eles. Só depende de **quais**
  /// caracteres são, nunca de quais dígitos (`0000` e `8888` medem o mesmo).
  static int measure(String text) {
    final chars = text.runes.map(String.fromCharCode).toList();
    if (chars.isEmpty) return 0;
    var total = 0;
    for (final c in chars) {
      total += widthOf(c);
    }
    return total + gap * (chars.length - 1);
  }

  /// Caracteres com glifo, para teste.
  static Iterable<String> get supported => _bitmaps.keys;
}
