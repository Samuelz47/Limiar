/// Haptics da mesa (`docs/05` §5.4). "Vibração" desligada (`docs/05` §5.5) não dispara nenhum.
library;

import 'dart:async';

import 'package:flutter/services.dart';

/// Os níveis de `docs/05` §5.4.
enum HapticKind {
  /// Selecionar carta, passo do slider, toque em botão.
  selection,

  /// Receber carta, ficha batendo.
  light,

  /// Começo do seu turno; cada segundo ≤ 3 s no seu turno.
  medium,

  /// All-in (seu), vitória.
  heavy,

  /// Seu estouro: `heavyImpact()` + `heavyImpact()` com 90 ms de intervalo.
  bust,
}

/// Intervalo entre os dois impactos do estouro.
const Duration kBustHapticGap = Duration(milliseconds: 90);

/// Saída de um impacto (o sistema no app, um gravador nos testes).
abstract interface class HapticsSink {
  void fire(HapticKind kind);
}

class SystemHapticsSink implements HapticsSink {
  const SystemHapticsSink();

  @override
  void fire(HapticKind kind) {
    final Future<void> call = switch (kind) {
      HapticKind.selection => HapticFeedback.selectionClick(),
      HapticKind.light => HapticFeedback.lightImpact(),
      HapticKind.medium => HapticFeedback.mediumImpact(),
      HapticKind.heavy || HapticKind.bust => HapticFeedback.heavyImpact(),
    };
    unawaited(call);
  }
}

/// Dispara haptics respeitando "Vibração".
class Haptics {
  Haptics(this._sink);

  final HapticsSink _sink;
  final List<Timer> _timers = <Timer>[];

  /// "Vibração" (padrão ligado).
  bool enabled = true;

  void play(HapticKind kind) {
    if (!enabled) return;
    if (kind == HapticKind.bust) {
      _sink.fire(HapticKind.heavy);
      _timers
        ..removeWhere((t) => !t.isActive)
        ..add(
          Timer(kBustHapticGap, () {
            if (enabled) _sink.fire(HapticKind.heavy);
          }),
        );
      return;
    }
    _sink.fire(kind);
  }

  void dispose() {
    for (final t in _timers) {
      t.cancel();
    }
    _timers.clear();
  }
}
