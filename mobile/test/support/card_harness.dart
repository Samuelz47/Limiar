import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

/// Monta [root], decodifica de verdade todos os `Image` (assets) que aparecem e deixa as molas
/// assentarem. Sem isso o golden sai com as cartas vazias (a decodificação é assíncrona).
Future<void> pumpCards(WidgetTester tester, Widget root) async {
  await tester.pumpWidget(root);
  await tester.runAsync(() async {
    for (final element in find.byType(Image).evaluate().toList()) {
      final image = element.widget as Image;
      await precacheImage(image.image, element);
    }
  });
  await tester.pumpAndSettle();
}
