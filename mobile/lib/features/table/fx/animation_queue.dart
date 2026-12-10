/// Fila de animação por cima do estado (`docs/05` §5.3).
///
/// - Os eventos já atualizaram o estado no `TableStore`; a fila só decide **quando** cada batida
///   de juice começa. Ela nunca atrasa nem altera o estado verdadeiro.
/// - As batidas rodam em ordem: a próxima começa quando a anterior libera ([JuiceBeat.occupancy]).
///   Batidas [JuiceBeat.immediate] (início do seu turno) furam a fila.
/// - Se uma batida nova fosse começar com mais de [maxLag] (1,5 s) de atraso, a fila faz
///   **fast-forward**: descarta o que estava pendente (e a própria batida) e avisa quem desenha
///   para terminar tudo na hora e mostrar o snapshot atual.
/// - `TableSnapshot`/`Resync`: [clear] (sem animar).
library;

import 'dart:async';
import 'dart:collection';

import 'package:flutter/foundation.dart';

import 'juice_cues.dart';

/// Atraso máximo da fila antes do fast-forward (`docs/05` §5.3).
const Duration kMaxAnimationLag = Duration(milliseconds: 1500);

/// Por que a fila esvaziou de uma vez.
enum QueueFlush {
  /// Acumulou mais de 1,5 s de atraso.
  fastForward,

  /// `TableSnapshot`/`Resync` (ou a mesa sumiu).
  reset,
}

class AnimationQueue {
  AnimationQueue({
    required this.onBeat,
    this.onFlush,
    this.maxLag = kMaxAnimationLag,
    Duration Function()? elapsed,
  }) : _elapsed = elapsed ?? _stopwatchElapsed();

  /// Começo de uma batida (tocar sons, haptics, efeitos).
  final void Function(JuiceBeat beat) onBeat;

  /// A fila foi esvaziada de uma vez: quem desenha termina tudo na hora.
  final void Function(QueueFlush reason)? onFlush;

  final Duration maxLag;
  final Duration Function() _elapsed;

  final Queue<JuiceBeat> _pending = Queue<JuiceBeat>();
  Timer? _timer;
  Duration _currentEnd = Duration.zero;
  bool _running = false;
  int _fastForwards = 0;

  static Duration Function() _stopwatchElapsed() {
    final sw = Stopwatch()..start();
    return () => sw.elapsed;
  }

  /// Quantos fast-forwards a fila já fez (diagnóstico e testes).
  int get fastForwards => _fastForwards;

  /// Batidas esperando a vez.
  int get pendingCount => _pending.length;

  /// Quanto falta para a fila liberar a próxima batida que chegar agora.
  Duration get backlog {
    var lag = Duration.zero;
    if (_running) {
      final left = _currentEnd - _elapsed();
      if (left > Duration.zero) lag += left;
    }
    for (final b in _pending) {
      lag += b.occupancy;
    }
    return lag;
  }

  /// Enfileira [beat] (ou toca já, se for imediata).
  void add(JuiceBeat beat) {
    if (beat.immediate) {
      onBeat(beat);
      return;
    }
    if (backlog > maxLag) {
      fastForward();
      return;
    }
    _pending.add(beat);
    if (!_running) _next();
  }

  /// Termina tudo na hora (`docs/05` §5.3).
  @visibleForTesting
  void fastForward() {
    _fastForwards++;
    _drop();
    onFlush?.call(QueueFlush.fastForward);
  }

  /// `TableSnapshot`/`Resync`: limpa a fila e renderiza sem animar.
  void clear() {
    _drop();
    onFlush?.call(QueueFlush.reset);
  }

  void dispose() => _drop();

  void _drop() {
    _timer?.cancel();
    _timer = null;
    _pending.clear();
    _running = false;
  }

  void _next() {
    if (_pending.isEmpty) {
      _running = false;
      return;
    }
    final beat = _pending.removeFirst();
    _running = true;
    _currentEnd = _elapsed() + beat.occupancy;
    onBeat(beat);
    _timer = Timer(beat.occupancy, _next);
  }
}
