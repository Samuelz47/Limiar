/// A idade da abertura (M4-T43) vista pela compra (`docs/05` §4.9 e §4.10): só libera quem a loja
/// disse ter 18 anos ou mais nesta abertura do app.
library;

import 'package:flutter/foundation.dart';

import '../age/age_controller.dart';
import 'purchase_age_gate.dart';

/// Sem estado próprio: quem ouve é ligado direto no [AgeController], então não há o que descartar
/// além de soltar o ouvinte (o `PurchaseCoordinator.dispose` faz isso).
class AgePurchaseGate implements PurchaseAgeGate, Listenable {
  const AgePurchaseGate(this._age);

  final AgeController _age;

  @override
  bool get cleared => _age.purchaseCleared;

  /// Um sinal de menor aqui bloqueia o app inteiro (quem faz é o próprio controlador).
  @override
  Future<bool> recheck() => _age.recheckForPurchase();

  @override
  void addListener(VoidCallback listener) => _age.addListener(listener);

  @override
  void removeListener(VoidCallback listener) => _age.removeListener(listener);
}
