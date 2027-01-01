/// Leitor de tela nos botões comuns: um alvo só, com nome e ação de toque.
library;

import 'package:flutter/semantics.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/lobby/lobby_screen.dart' show LobbyButton;
import 'package:limiar/features/shop/clareira_kit.dart';

void main() {
  Future<void> show(WidgetTester t, Widget child) => t.pumpWidget(
    Directionality(
      textDirection: TextDirection.ltr,
      child: MediaQuery(
        data: const MediaQueryData(size: Size(390, 844)),
        child: Align(alignment: Alignment.topCenter, child: child),
      ),
    ),
  );

  /// Nomes de tudo o que o leitor de tela pode tocar.
  List<String> targets(WidgetTester t) {
    final names = <String>[];
    void visit(SemanticsNode node) {
      final data = node.getSemanticsData();
      if (data.hasAction(SemanticsAction.tap)) names.add(data.label);
      node.visitChildren((child) {
        visit(child);
        return true;
      });
    }

    visit(t.getSemantics(find.byType(Directionality).first));
    return names;
  }

  testWidgets('LobbyButton: toca pelo leitor; desligado, não', (t) async {
    final handle = t.ensureSemantics();
    var taps = 0;
    await show(t, LobbyButton(label: 'JOGAR', onTap: () => taps++));
    expect(targets(t), ['JOGAR']);
    t.semantics.tap(find.semantics.byLabel('JOGAR'));
    expect(taps, 1);

    await show(t, const LobbyButton(label: 'JOGAR', onTap: null));
    expect(targets(t), isEmpty);
    expect(find.bySemanticsLabel('JOGAR'), findsOneWidget);
    handle.dispose();
  });

  testWidgets('SceneBar: o voltar é um alvo só, com nome', (t) async {
    final handle = t.ensureSemantics();
    var backs = 0;
    await show(t, SceneBar(title: 'Loja', onBack: () => backs++));
    expect(targets(t), ['Voltar']);
    t.semantics.tap(find.semantics.byLabel('Voltar'));
    expect(backs, 1);
    handle.dispose();
  });
}
