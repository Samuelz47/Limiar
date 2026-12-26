/// A liberação de idade, vista pela compra (M4-T40, `docs/05` §4.10). A checagem é da M4-T43
/// (`core/age`); aqui só existe a pergunta "liberada ou não" e o pedido de conferir de novo.
library;

/// Quem implementa e for um `Listenable` avisa as mudanças (resposta atrasada da loja).
abstract interface class PurchaseAgeGate {
  /// `true` só com o sinal 18+ lido nesta abertura.
  bool get cleared;

  /// Toque em `CONFERIR DE NOVO`: refaz o pedido à loja e devolve [cleared].
  Future<bool> recheck();
}

/// Sem a checagem ligada, a compra não abre.
class ClosedPurchaseAgeGate implements PurchaseAgeGate {
  const ClosedPurchaseAgeGate();

  @override
  bool get cleared => false;

  @override
  Future<bool> recheck() async => false;
}
