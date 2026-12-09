import 'dart:ui' show Color;

/// Cores do Limiar. **A tabela de `docs/05` §2.1 é a fonte**: mude lá primeiro (e aprove com o
/// Orquestrador) e depois aqui; `test/theme/tokens_test.dart` lê o doc e falha se divergir.
abstract final class LimiarColors {
  // Feltro e superfícies
  static const Color abyss = Color(0xFF0A0F0E);
  static const Color felt900 = Color(0xFF0E1B17);
  static const Color felt800 = Color(0xFF132822);
  static const Color felt700 = Color(0xFF1A3A30);
  static const Color felt500 = Color(0xFF2C5E4C);
  static const Color graphite800 = Color(0xFF1B2023);
  static const Color graphite600 = Color(0xFF2A3135);
  static const Color graphite400 = Color(0xFF4B565B);
  static const Color ink900 = Color(0xFF08090A);

  // Carta
  static const Color paper100 = Color(0xFFEDE6D3);
  static const Color paper300 = Color(0xFFC9C0A8);
  static const Color cardInk = Color(0xFF1C1B19);

  // Texto
  static const Color text100 = Color(0xFFECE6D6);
  static const Color text300 = Color(0xFFA8A190);
  static const Color text500 = Color(0xFF5F5A4E);

  // Dourado (valioso), âmbar (aviso), carmesim (perigo), jade (positivo)
  static const Color gold300 = Color(0xFFE3C47E);
  static const Color gold500 = Color(0xFFC69C45);
  static const Color gold700 = Color(0xFF87672A);
  static const Color amber500 = Color(0xFFDE8A2F);
  static const Color crimson300 = Color(0xFFD64657);
  static const Color crimson500 = Color(0xFFB01F2E);
  static const Color crimson800 = Color(0xFF560E17);
  static const Color jade400 = Color(0xFF47A98C);
  static const Color jade700 = Color(0xFF1F5C4B);

  /// Os 24 tokens pelo nome do doc (`docs/05` §2.1). Base da validação da paleta dos sprites (M3-T13).
  static const Map<String, Color> byName = <String, Color>{
    'abyss': abyss,
    'felt900': felt900,
    'felt800': felt800,
    'felt700': felt700,
    'felt500': felt500,
    'graphite800': graphite800,
    'graphite600': graphite600,
    'graphite400': graphite400,
    'ink900': ink900,
    'paper100': paper100,
    'paper300': paper300,
    'cardInk': cardInk,
    'text100': text100,
    'text300': text300,
    'text500': text500,
    'gold300': gold300,
    'gold500': gold500,
    'gold700': gold700,
    'amber500': amber500,
    'crimson300': crimson300,
    'crimson500': crimson500,
    'crimson800': crimson800,
    'jade400': jade400,
    'jade700': jade700,
  };
}

/// Espaçamento em **pixels de arte** (`ap`, `docs/05` §2.4): sempre múltiplos de 2 ap.
abstract final class Spacing {
  static const int s1 = 2;
  static const int s2 = 4;
  static const int s3 = 6;
  static const int s4 = 8;
  static const int s6 = 12;
}

/// Alvo de toque mínimo, em dp, mesmo que o desenho seja menor (`docs/05` §2.4).
const double kMinTouchTargetDp = 48;
