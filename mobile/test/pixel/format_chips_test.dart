import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/format_chips.dart';

void main() {
  group('formatChips (docs/05 §2.3)', () {
    const cases = <int, String>{
      0: '0',
      7: '7',
      600: '600',
      9999: '9999', // até 9.999 inteiro
      10000: '10k', // sem ",0"
      12500: '12,5k',
      12599: '12,5k', // trunca: nunca mostra mais do que tem
      99999: '99,9k',
      999999: '999,9k', // não vira "1000k"
      1000000: '1M',
      1200000: '1,2M',
      1299999: '1,2M',
      45600000: '45,6M',
    };
    cases.forEach((value, text) {
      test('$value → $text', () => expect(formatChips(value), text));
    });

    test('negativo usa o sinal de menos U+2212', () {
      expect(formatChips(-120), '−120');
      expect(formatChips(-12500), '−12,5k');
    });

    test('signed põe + nos ganhos', () {
      expect(formatChips(450, signed: true), '+450');
      expect(formatChips(-450, signed: true), '−450');
      expect(formatChips(0, signed: true), '+0');
    });
  });
}
