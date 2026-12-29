import 'package:flutter/painting.dart';

import 'tokens.dart';

/// Famílias empacotadas em `assets/fonts/` (SIL OFL 1.1) e declaradas no `pubspec.yaml`.
/// Nunca baixar fonte em runtime (`docs/05` §2.3: offline e privacidade).
abstract final class LimiarFonts {
  static const String pixelify = 'PixelifySans';
  static const String silkscreen = 'Silkscreen';
}

/// Estilos de texto de `docs/05` §2.3. Os **números do jogo** não usam fonte: usam `PixelDigits`.
///
/// O Pixelify Sans é uma fonte variável eixo `wght` 400–700: o peso vai em `fontVariations`
/// (e em `fontWeight`, para quem consultar o estilo). `caption` (12 dp) é o mínimo absoluto.
abstract final class LimiarText {
  /// Sem a ligadura `fi`: no Pixelify Sans ela vira um glifo estranho em "Perfil" e "Grafite"
  /// (P-212). Todo estilo novo passa por um dos dois construtores abaixo.
  static const List<FontFeature> _features = <FontFeature>[
    FontFeature.disable('liga'),
  ];

  static TextStyle _pixelify(double size, int weight, [Color? color]) =>
      TextStyle(
        fontFamily: LimiarFonts.pixelify,
        fontSize: size,
        fontWeight: FontWeight.values[(weight ~/ 100) - 1],
        fontVariations: <FontVariation>[FontVariation('wght', weight * 1.0)],
        fontFeatures: _features,
        color: color ?? LimiarColors.text100,
        height: 1.2,
      );

  static TextStyle _silkscreen(double size, int weight, [Color? color]) =>
      TextStyle(
        fontFamily: LimiarFonts.silkscreen,
        fontSize: size,
        fontWeight: FontWeight.values[(weight ~/ 100) - 1],
        fontFeatures: _features,
        color: color ?? LimiarColors.text100,
        height: 1.2,
      );

  /// Título de resultado ("VOCÊ VENCEU").
  static final TextStyle display = _pixelify(40, 700);

  /// Títulos de tela, nome da sala.
  static final TextStyle title = _pixelify(28, 600);

  /// Texto corrido, nomes de jogador.
  static final TextStyle body = _pixelify(16, 400);

  /// Rótulos secundários (12 dp é o mínimo absoluto).
  static final TextStyle caption = _pixelify(12, 400, LimiarColors.text300);

  /// Botões (CAIXA ALTA).
  static final TextStyle button = _silkscreen(16, 700);

  /// PUXAR / PARAR.
  static final TextStyle buttonLg = _silkscreen(24, 700);

  /// Chips de status ("ALL-IN", "PAROU").
  static final TextStyle label = _silkscreen(12, 400);

  /// [base] em Silkscreen, para os algarismos no meio de uma frase em Pixelify Sans, onde o 5
  /// se lê "S" (`docs/05` §4.11.1, tutorial).
  static TextStyle digitsIn(TextStyle base) => base.copyWith(
    fontFamily: LimiarFonts.silkscreen,
    fontSize: base.fontSize! - 1,
  );

  static final Map<String, TextStyle> byName = <String, TextStyle>{
    'display': display,
    'title': title,
    'body': body,
    'caption': caption,
    'button': button,
    'buttonLg': buttonLg,
    'label': label,
  };
}
