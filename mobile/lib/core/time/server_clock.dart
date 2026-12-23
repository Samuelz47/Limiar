/// Relógio do servidor no cliente (docs/03 §3.2; `AGENTS.md` §4, regra 4; teste MOB-02).
///
/// O servidor é dono do tempo: todo `deadline` e todo `serverTime` vêm em epoch ms UTC. O cliente só
/// estima `offset = serverTime − localNow` (mediana das últimas [kClockSamples] amostras, que corta
/// um pico de latência) e mostra o tempo restante como `deadline − serverNow`. Nenhum contador local
/// começa "ao receber o evento": voltar do background, atrasar a entrega ou reconectar não muda o
/// anel, porque ele sempre recalcula contra o mesmo `deadline`.
library;

import 'dart:collection';

/// Quantas amostras entram na mediana (docs/03 §3.2).
const int kClockSamples = 5;

/// Fonte de tempo local em epoch ms. Injetável para teste.
typedef LocalClock = int Function();

/// Relógio local monotônico ancorado no relógio de parede do momento da criação: um ajuste do
/// relógio do aparelho no meio da partida não faz o anel saltar (só uma amostra nova corrige).
LocalClock monotonicLocalClock() {
  final anchor = DateTime.now().millisecondsSinceEpoch;
  final watch = Stopwatch()..start();
  return () => anchor + watch.elapsedMilliseconds;
}

class ServerClock {
  ServerClock({LocalClock? localNow, LocalClock? wallNow})
      : _localNow = localNow ?? monotonicLocalClock(),
        _wallNow = wallNow ?? _deviceWallClock;

  static int _deviceWallClock() => DateTime.now().millisecondsSinceEpoch;

  final LocalClock _localNow;
  final LocalClock _wallNow;
  final ListQueue<int> _offsets = ListQueue<int>(kClockSamples);
  int _offset = 0;
  int _wallLead = 0;
  int _samplesSeen = 0;

  /// Já recebeu ao menos uma amostra. Antes disso [offsetMs] é 0 (relógio local puro).
  bool get isSynced => _offsets.isNotEmpty;

  /// Amostras na janela (no máximo [kClockSamples]).
  int get sampleCount => _offsets.length;

  /// Total de amostras já recebidas (só cresce): diz se chegou alguma depois de um certo momento.
  int get samplesSeen => _samplesSeen;

  /// `serverTime − localNow` estimado: mediana das últimas [kClockSamples] amostras.
  int get offsetMs => _offset;

  /// Agora local (epoch ms), pela fonte injetada.
  int get localNowMs => _localNow();

  /// Agora no relógio do servidor (epoch ms UTC).
  int serverNowMs() => _localNow() + _offset;

  /// [serverNowMs] mais o tempo em que o relógio monotônico pode ter ficado parado com o aparelho
  /// suspenso: o quanto o relógio de parede andou **a mais** que ele desde a última amostra (P-90).
  ///
  /// Serve para prazos de minutos (validade do access JWT), não para o anel do timer: um ajuste do
  /// relógio do aparelho para a frente também aparece aqui, até a próxima amostra. Um ajuste para
  /// trás não muda nada.
  int serverNowAcrossSuspendMs() {
    final slept = _wallNow() - _localNow() - _wallLead;
    return serverNowMs() + (isSynced && slept > 0 ? slept : 0);
  }

  /// Amostra de um `serverTime` de evento recebido agora: `offset = serverTime − localNow`
  /// (docs/03 §3.2).
  void addServerTime(int serverTimeMs) => _add(serverTimeMs - _localNow());

  /// Amostra de um `SyncClock` (docs/03 §3.3): o `serverTime` do ack corresponde ao meio da ida e
  /// volta, então `offset = serverTime − (enviado + recebido) / 2`. Tira a latência de uma via, que
  /// a amostra de evento carrega.
  void addRoundTrip({
    required int clientSentMs,
    required int serverTimeMs,
    required int clientReceivedMs,
  }) {
    final midpoint = clientSentMs + (clientReceivedMs - clientSentMs) ~/ 2;
    _add(serverTimeMs - midpoint);
  }

  /// Tempo até [deadlineMs] (epoch ms UTC do servidor): `deadline − serverNow`, nunca negativo.
  Duration remaining(int deadlineMs) {
    final ms = deadlineMs - serverNowMs();
    return Duration(milliseconds: ms > 0 ? ms : 0);
  }

  /// Fração restante de uma janela `[startMs, deadlineMs]` (1 → 0), para o anel do timer.
  /// Janela vazia ou invertida vale 0.
  double fractionRemaining({required int startMs, required int deadlineMs}) {
    final total = deadlineMs - startMs;
    if (total <= 0) return 0;
    final left = remaining(deadlineMs).inMilliseconds;
    return left >= total ? 1 : left / total;
  }

  /// Descarta as amostras (ex.: o servidor mudou). Volta a `offset = 0` até a próxima.
  void reset() {
    _offsets.clear();
    _offset = 0;
  }

  void _add(int offset) {
    if (_offsets.length == kClockSamples) _offsets.removeFirst();
    _offsets.addLast(offset);
    _samplesSeen++;
    _wallLead = _wallNow() - _localNow();
    _offset = _median(_offsets);
  }

  static int _median(Iterable<int> values) {
    final sorted = values.toList()..sort();
    final mid = sorted.length ~/ 2;
    if (sorted.length.isOdd) return sorted[mid];
    // Par (menos de 5 amostras): média dos dois do meio, arredondada para baixo.
    return (sorted[mid - 1] + sorted[mid]) ~/ 2;
  }
}
