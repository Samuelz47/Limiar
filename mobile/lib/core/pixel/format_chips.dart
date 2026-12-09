/// Formata fichas para o `PixelDigits` (`docs/05` §2.3).
///
/// - até 9.999: inteiro (`9999`);
/// - de 10.000 a 999.999: `12,5k`;
/// - de 1.000.000 em diante: `1,2M`.
///
/// Separador decimal: vírgula (pt-BR). O valor **trunca** em vez de arredondar: o jogador nunca
/// vê mais fichas do que tem (`12.599` → `12,5k`; `999.999` → `999,9k`, não `1000k`).
/// Negativo usa o sinal de menos U+2212 (`−120`); com [signed], positivo ganha `+`.
String formatChips(int value, {bool signed = false}) {
  final negative = value < 0;
  final abs = value.abs();
  final String body;
  if (abs < 10000) {
    body = '$abs';
  } else if (abs < 1000000) {
    body = '${_oneDecimal(abs, 1000)}k';
  } else {
    body = '${_oneDecimal(abs, 1000000)}M';
  }
  if (negative) return '−$body';
  return signed ? '+$body' : body;
}

/// `abs / unit` com 1 casa, truncada, sem `,0` quando a casa é zero (`12k`, não `12,0k`).
String _oneDecimal(int abs, int unit) {
  final tenths = abs * 10 ~/ unit;
  final whole = tenths ~/ 10;
  final dec = tenths % 10;
  return dec == 0 ? '$whole' : '$whole,$dec';
}
