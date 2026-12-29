/// Marca de "já vi o Como jogar" (`docs/05` §4.11.4), guardada no aparelho. Nada vai ao servidor.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Versão do tutorial. Subir o número faz o tutorial aparecer de novo para todo mundo.
const int kTutorialVersion = 1;

class TutorialStore {
  TutorialStore({Future<SharedPreferences> Function()? open})
    : _open = open ?? SharedPreferences.getInstance;

  static const String seenKey = 'tutorial.seenVersion';

  final Future<SharedPreferences> Function() _open;

  /// Visto nesta abertura: vale mesmo se a gravação falhar.
  bool _seenNow = false;

  /// Deve aparecer sozinho? Falha ou demora na leitura vale "não visto".
  Future<bool> shouldShow({
    Duration timeout = const Duration(seconds: 2),
  }) async {
    if (_seenNow) return false;
    try {
      final prefs = await _open().timeout(timeout);
      return !_seenNow && (prefs.getInt(seenKey) ?? 0) < kTutorialVersion;
    } on Object catch (e) {
      debugPrint('TutorialStore: leitura falhou: $e');
      return !_seenNow;
    }
  }

  /// Concluído ou pulado.
  Future<void> markSeen() async {
    _seenNow = true;
    try {
      final prefs = await _open();
      await prefs.setInt(seenKey, kTutorialVersion);
    } on Object catch (e) {
      debugPrint('TutorialStore: gravação falhou: $e');
    }
  }
}
