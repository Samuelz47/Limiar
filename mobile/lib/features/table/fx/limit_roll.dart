/// Sorteio do limite (`docs/05` §5.2): por 600 ms a placa cicla números de 5 a 12 (puramente
/// cosmético) e para no valor do evento `LimitRolled`. Só começa **depois** do evento chegar
/// (a batida `LimitRollCue` sai da fila) e termina na hora num flush ou com "Reduzir movimento".
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import 'juice_cues.dart';
import 'table_fx.dart';

/// Números que a placa cicla (5–12) e a troca a cada 50 ms.
const int kRollMin = 5;
const int kRollMax = 12;
const Duration kRollStep = Duration(milliseconds: 50);

class LimitRoll extends StatefulWidget {
  const LimitRoll({super.key, required this.limit, required this.builder});

  /// Limite do estado (o do servidor).
  final int? limit;

  /// Desenha a placa com o número da vez.
  final Widget Function(BuildContext context, int? shown) builder;

  @override
  State<LimitRoll> createState() => LimitRollState();
}

/// Estado do [LimitRoll]. Público só para os testes.
class LimitRollState extends State<LimitRoll> {
  FxController? _controller;
  StreamSubscription<JuiceCue>? _sub;
  Timer? _timer;
  int _ticks = 0;
  int? _rolling;

  /// Rolando agora.
  bool get rolling => _rolling != null;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final c = FxScope.maybeOf(context);
    if (c == _controller) return;
    _controller?.flushes.removeListener(_stop);
    unawaited(_sub?.cancel());
    _controller = c;
    _sub = c?.visuals.listen((cue) {
      if (cue is LimitRollCue) _start();
    });
    c?.flushes.addListener(_stop);
  }

  void _start() {
    if (!mounted || (_controller?.reduceMotion ?? false)) return;
    _timer?.cancel();
    _ticks = 0;
    setState(() => _rolling = kRollMin);
    final steps = kLimitRoll.inMilliseconds ~/ kRollStep.inMilliseconds;
    _timer = Timer.periodic(kRollStep, (t) {
      _ticks++;
      if (_ticks >= steps) {
        _stop();
        return;
      }
      setState(
        () => _rolling = kRollMin + (_ticks * 3) % (kRollMax - kRollMin + 1),
      );
    });
  }

  void _stop() {
    _timer?.cancel();
    _timer = null;
    if (mounted && _rolling != null) setState(() => _rolling = null);
  }

  @override
  void dispose() {
    _timer?.cancel();
    _controller?.flushes.removeListener(_stop);
    unawaited(_sub?.cancel());
    super.dispose();
  }

  @override
  Widget build(BuildContext context) =>
      widget.builder(context, _rolling ?? widget.limit);
}
