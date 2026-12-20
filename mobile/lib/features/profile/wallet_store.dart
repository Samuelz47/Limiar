/// Saldo do jogador no lobby e na loja: o último valor que o **servidor** devolveu
/// (`GET /api/wallet`, compra, resgate). Nada é somado ou subtraído aqui (`AGENTS.md` §4, regra 1).
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import 'profile_api.dart';

class WalletStore extends ChangeNotifier {
  WalletStore({required ProfileApi api}) : _api = api;

  final ProfileApi _api;
  int? _balance;
  bool _disposed = false;

  /// Saldo conhecido, ou `null` até a primeira resposta.
  int? get balance => _balance;

  /// Consulta o servidor. Falha de rede ou de formato mantém o valor anterior.
  Future<void> refresh() async {
    try {
      final w = await _api.wallet();
      set(w.balance);
    } on Object {
      // sem rede: o saldo antigo continua na tela e a próxima abertura tenta de novo
    }
  }

  /// Guarda um saldo que o servidor acabou de devolver (compra, resgate).
  void set(int balance) {
    if (_balance == balance) return;
    _balance = balance;
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }
}
