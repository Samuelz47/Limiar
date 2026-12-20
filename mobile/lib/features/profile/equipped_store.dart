/// Cosméticos equipados do jogador local (cache de exibição; a verdade é do servidor).
///
/// - O **verso** que a mesa vê vem do servidor (`cardBackSku` do snapshot): aqui só serve à prévia.
/// - O **tema** de mesa é só do jogador local (cores do shader, `docs/05` §2.2): a mesa lê
///   [TableThemeScope].
/// - O que está equipado vem de `GET /api/me` (`equipped`) e de cada `equip` que o servidor aceitou.
///   Enquanto o servidor não devolver `equipped` (P-211), cai nos padrões grátis.
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/table_themes.dart';
import '../shop/shop_api.dart';

class EquippedStore extends ChangeNotifier {
  EquippedStore();

  static const String defaultBack = 'back_plain';
  static const String defaultAvatar = 'avatar_fox';

  final Map<String, String> _equipped = <String, String>{
    CosmeticType.tableTheme: TableThemeData.graphite.sku,
    CosmeticType.cardBack: defaultBack,
    CosmeticType.avatar: defaultAvatar,
  };

  String skuOf(String type) => _equipped[type]!;

  TableThemeData get theme =>
      TableThemeData.bySku(_equipped[CosmeticType.tableTheme]!);

  /// Aplica o `equipped` de `/api/me`: tipos ausentes ficam como estão.
  void applyFromServer(Map<String, String> equipped) {
    var changed = false;
    for (final type in CosmeticType.all) {
      final sku = equipped[type];
      if (sku != null && _equipped[type] != sku) {
        _equipped[type] = sku;
        changed = true;
      }
    }
    if (changed) notifyListeners();
  }

  /// O servidor aceitou equipar [sku].
  void didEquip(String type, String sku) {
    if (!_equipped.containsKey(type) || _equipped[type] == sku) return;
    _equipped[type] = sku;
    notifyListeners();
  }

  bool isEquipped(String type, String sku) => _equipped[type] == sku;
}

/// Entrega o tema de mesa equipado a quem desenha o feltro.
class TableThemeScope extends InheritedNotifier<EquippedStore> {
  const TableThemeScope({
    super.key,
    required EquippedStore store,
    required super.child,
  }) : super(notifier: store);

  /// Tema equipado; sem escopo (testes da mesa), o padrão.
  static TableThemeData of(BuildContext context) {
    final scope =
        context.dependOnInheritedWidgetOfExactType<TableThemeScope>();
    return scope?.notifier?.theme ?? TableThemeData.graphite;
  }
}
