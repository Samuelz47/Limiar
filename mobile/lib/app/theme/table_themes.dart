import 'dart:ui' show Color;

/// Tema de mesa (cosmético `table_theme`, `docs/05` §2.2): o SKU seleciona o cenário. As três
/// primeiras alimentam os uniforms `uColorDeep/Mid/Hi` do shader (M3-T9) e a quarta tinge a borda.
final class TableThemeData {
  const TableThemeData({
    required this.sku,
    required this.deep,
    required this.mid,
    required this.hi,
    required this.borderTint,
  });

  final String sku;
  final Color deep;
  final Color mid;
  final Color hi;
  final Color borderTint;

  /// Padrão (todo jogador tem).
  static const TableThemeData graphite = TableThemeData(
    sku: 'theme_graphite',
    deep: Color(0xFF0E1B17),
    mid: Color(0xFF132822),
    hi: Color(0xFF1A3A30),
    borderTint: Color(0xFF2C5E4C),
  );

  static const TableThemeData nightNeon = TableThemeData(
    sku: 'theme_night_neon',
    deep: Color(0xFF0D0E1C),
    mid: Color(0xFF15183A),
    hi: Color(0xFF1F2550),
    borderTint: Color(0xFF3D4A9E),
  );

  static const TableThemeData copper = TableThemeData(
    sku: 'theme_copper',
    deep: Color(0xFF141110),
    mid: Color(0xFF241B16),
    hi: Color(0xFF3A2A1F),
    borderTint: Color(0xFF9A5B34),
  );

  static const TableThemeData aurora = TableThemeData(
    sku: 'theme_aurora',
    deep: Color(0xFF0B1618),
    mid: Color(0xFF10292C),
    hi: Color(0xFF1D3D3F),
    borderTint: Color(0xFF5E4A8C),
  );

  // Paletas do shader legado, ainda usadas pelo benchmark.
  static const List<TableThemeData> all = <TableThemeData>[
    graphite,
    nightNeon,
    copper,
    aurora,
  ];

  /// Tema pelo SKU do catálogo (`02` §4); SKU desconhecido cai no padrão.
  static TableThemeData bySku(String sku) => switch (sku) {
    'theme_jade' => const TableThemeData(
      sku: 'theme_jade',
      deep: Color(0xff10291f),
      mid: Color(0xff174738),
      hi: Color(0xff327969),
      borderTint: Color(0xff79ae86),
    ),
    'theme_spring' => const TableThemeData(
      sku: 'theme_spring',
      deep: Color(0xff06232b),
      mid: Color(0xff084454),
      hi: Color(0xff168584),
      borderTint: Color(0xff63dcd4),
    ),
    _ => all.firstWhere((t) => t.sku == sku, orElse: () => graphite),
  };
}
