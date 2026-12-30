import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

/// O voltar da Loja, das Recompensas e do Perfil, seja botão de texto ou seta.
Finder backButton() => find
    .byWidgetPredicate(
      (w) => w is Semantics && w.properties.label?.toLowerCase() == 'voltar',
    )
    .first;
