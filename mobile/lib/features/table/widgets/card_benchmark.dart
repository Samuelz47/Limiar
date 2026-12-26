import 'dart:async';
import 'dart:math' as math;
import 'dart:ui' show FramePhase, FrameTiming;

import 'package:flutter/foundation.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/motion.dart';
import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import 'card_widget.dart';

/// Cenário de benchmark da M3-T7 (`docs/05` §7: 60 fps, p95 do frame ≤ 16 ms em profile mode,
/// mesa de 6 jogadores com animação ativa): 6 jogadores × 5 cartas.
///
/// - Você (embaixo): 5 cartas normais com idle, tilt e seleção alternando (mola + escurecer).
/// - 5 oponentes (3 no topo, 2 nas laterais, `docs/05` §4): 5 minis cada, com flips contínuos
///   (verso ↔ face) e uma rodada de distribuição (voo com mola) a cada 6 s.
/// - Um relógio de idle compartilhado (um `Ticker` para a mesa toda, `docs/05` §5).
///
/// ## Roteiro de medição (PO, aparelho de referência de `docs/05` §7)
/// 1. Android intermediário de 2022 com 4 GB (e/ou iPhone 11), cabo USB, modo desenvolvedor.
/// 2. `cd mobile && flutter run --profile -t lib/features/table/widgets/card_benchmark.dart`
///    (perfil, nunca debug; no iPhone, o mesmo comando com o aparelho selecionado).
/// 3. Deixe rodar 60 s sem tocar; depois 30 s arrastando o dedo sobre as suas cartas (tilt).
/// 4. Leia o painel no topo (e o log `[bench]` a cada 5 s): `fps`, `p95 build` e `p95 raster` dos
///    últimos 300 frames. A barra do `PerformanceOverlay` deve ficar verde.
/// 5. Passa se `p95 build` e `p95 raster` ≤ 16 ms e `fps` ≥ 59 nas duas fases. Anote os números
///    e o modelo do aparelho no PR/`docs/STATUS.md`. Para detalhe, abra o DevTools
///    (link que o `flutter run` imprime) → Performance.
void main() {
  runApp(const CardBenchmarkApp());
}

class CardBenchmarkApp extends StatelessWidget {
  const CardBenchmarkApp({super.key, this.showStats = true});

  /// Painel de fps e `PerformanceOverlay` (desligado nos testes).
  final bool showStats;

  @override
  Widget build(BuildContext context) {
    return WidgetsApp(
      title: 'Limiar · benchmark de cartas',
      color: LimiarColors.abyss,
      debugShowCheckedModeBanner: false,
      showPerformanceOverlay: showStats && !kDebugMode,
      pageRouteBuilder: <T>(RouteSettings settings, WidgetBuilder builder) =>
          PageRouteBuilder<T>(
            settings: settings,
            pageBuilder: (context, _, __) => builder(context),
          ),
      home: PixelGrid(child: CardBenchmarkScene(showStats: showStats)),
    );
  }
}

/// A mesa de 6 × 5 cartas, animando sem parar.
class CardBenchmarkScene extends StatefulWidget {
  const CardBenchmarkScene({super.key, this.showStats = true});

  final bool showStats;

  @override
  State<CardBenchmarkScene> createState() => _CardBenchmarkSceneState();
}

class _CardBenchmarkSceneState extends State<CardBenchmarkScene>
    with SingleTickerProviderStateMixin {
  static const int players = 6;
  static const int cardsPerPlayer = 5;

  /// Valores fixos por carta (só para desenhar: nada aqui é regra de jogo).
  static const List<int> _values = <int>[-1, 1, 2, 3, 4, 5, 6, 7];
  static const List<String> _backs = <String>[
    'back_constellation',
    'back_stained_glass',
    'back_matte_gold',
    'back_plain',
  ];

  late final Ticker _ticker;
  final ValueNotifier<Duration> _clock = ValueNotifier<Duration>(Duration.zero);
  Timer? _stepTimer;
  int _step = 0;

  /// Rodada de distribuição: muda a key das minis para elas nascerem de novo voando.
  int _dealRound = 0;

  /// `faceUp[p][c]` das minis dos oponentes.
  final List<List<bool>> _faceUp = List.generate(
    players,
    (_) => List.filled(cardsPerPlayer, false),
  );
  int _selected = -1;

  final _FrameStats _stats = _FrameStats();

  @override
  void initState() {
    super.initState();
    _ticker = createTicker((elapsed) => _clock.value = elapsed)..start();
    _stepTimer = Timer.periodic(const Duration(milliseconds: 250), _onStep);
    if (widget.showStats) {
      SchedulerBinding.instance.addTimingsCallback(_stats.add);
    }
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    unawaited(CardSprites.precache(context, backs: _backs));
  }

  @override
  void dispose() {
    if (widget.showStats) {
      SchedulerBinding.instance.removeTimingsCallback(_stats.add);
    }
    _stepTimer?.cancel();
    _ticker.dispose();
    _clock.dispose();
    _stats.dispose();
    super.dispose();
  }

  void _onStep(Timer timer) {
    setState(() {
      _step++;
      // um flip a cada 250 ms num oponente, girando pela mesa
      final p = 1 + _step % (players - 1);
      final c = (_step ~/ (players - 1)) % cardsPerPlayer;
      _faceUp[p][c] = !_faceUp[p][c];
      // a seleção anda pelas suas cartas a cada 1 s
      if (_step % 4 == 0) {
        _selected = (_selected + 2) % (cardsPerPlayer + 1) - 1;
      }
      // nova distribuição a cada 6 s
      if (_step % 24 == 0) _dealRound++;
    });
  }

  int _value(int player, int card) =>
      _values[(player * cardsPerPlayer + card) % _values.length];

  Widget _opponent(PixelGridData grid, int player, Offset deckDelta) {
    const fanAp = 8;
    return SizedBox(
      width: grid.toDp(CardSize.mini.widthAp + fanAp * (cardsPerPlayer - 1)),
      height: grid.toDp(CardSize.mini.heightAp),
      child: Stack(
        children: [
          for (var c = 0; c < cardsPerPlayer; c++)
            Positioned(
              left: grid.toDp(c * fanAp),
              child: CardWidget(
                key: ValueKey('p$player-c$c-r$_dealRound'),
                size: CardSize.mini,
                value: _faceUp[player][c] ? _value(player, c) : null,
                backSku: _backs[player % _backs.length],
                dealFrom: deckDelta - Offset(grid.toDp(c * fanAp), 0),
                dealDelay: CardMotion.dealStagger * (player + c * players),
              ),
            ),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final screen = MediaQuery.sizeOf(context);
    final deck = Offset(screen.width / 2, screen.height * 0.45);
    final oppWidthAp = CardSize.mini.widthAp + 8 * (cardsPerPlayer - 1);

    // posições dos oponentes (docs/05 §4): O1 e O5 nas laterais, O2–O4 no topo
    final seats = <Offset>[
      Offset(grid.toDp(4), screen.height * 0.24),
      Offset(grid.toDp(4), screen.height * 0.10),
      Offset((screen.width - grid.toDp(oppWidthAp)) / 2, screen.height * 0.06),
      Offset(screen.width - grid.toDp(4 + oppWidthAp), screen.height * 0.10),
      Offset(screen.width - grid.toDp(4 + oppWidthAp), screen.height * 0.24),
    ];

    final handWidth = grid.toDp(
      CardSize.normal.widthAp * cardsPerPlayer + 2 * (cardsPerPlayer - 1),
    );
    final hand = Offset((screen.width - handWidth) / 2, screen.height * 0.58);

    return ColoredBox(
      color: LimiarColors.felt900,
      child: Stack(
        children: [
          for (var i = 0; i < seats.length; i++)
            Positioned(
              left: seats[i].dx,
              top: seats[i].dy,
              child: _opponent(grid, i + 1, deck - seats[i]),
            ),
          Positioned(
            left: hand.dx,
            top: hand.dy,
            child: Row(
              children: [
                for (var c = 0; c < cardsPerPlayer; c++) ...[
                  if (c > 0) SizedBox(width: grid.toDp(2)),
                  CardWidget(
                    key: ValueKey('me-c$c-r$_dealRound'),
                    value: _value(0, c),
                    idle: true,
                    idleSeed: c,
                    idleClock: _clock,
                    tilt: true,
                    selected: _selected == c,
                    dimmed: _selected >= 0 && _selected != c,
                    dealFrom:
                        deck -
                        hand -
                        Offset(grid.toDp((CardSize.normal.widthAp + 2) * c), 0),
                    dealDelay: CardMotion.dealStagger * c,
                  ),
                ],
              ],
            ),
          ),
          if (widget.showStats)
            Positioned(
              left: grid.toDp(4),
              right: grid.toDp(4),
              bottom: grid.toDp(4),
              child: ValueListenableBuilder<String>(
                valueListenable: _stats.summary,
                builder: (context, text, _) => Text(
                  text,
                  textDirection: TextDirection.ltr,
                  style: const TextStyle(
                    color: LimiarColors.text100,
                    fontSize: 14,
                  ),
                ),
              ),
            ),
        ],
      ),
    );
  }
}

/// Janela dos últimos 300 frames: fps e p95 de build e raster (`docs/05` §7).
class _FrameStats {
  static const int window = 300;

  final List<FrameTiming> _frames = <FrameTiming>[];
  final ValueNotifier<String> summary = ValueNotifier<String>(
    'medindo… (rode em --profile)',
  );
  DateTime _lastLog = DateTime.fromMillisecondsSinceEpoch(0);

  void add(List<FrameTiming> timings) {
    _frames.addAll(timings);
    if (_frames.length > window) {
      _frames.removeRange(0, _frames.length - window);
    }
    if (_frames.length < 30) return;

    double p95(Iterable<Duration> values) {
      final ms = values.map((d) => d.inMicroseconds / 1000).toList()..sort();
      return ms[math.min(ms.length - 1, (ms.length * 0.95).floor())];
    }

    final build = p95(_frames.map((f) => f.buildDuration));
    final raster = p95(_frames.map((f) => f.rasterDuration));
    final first = _frames.first.timestampInMicroseconds(FramePhase.vsyncStart);
    final last = _frames.last.timestampInMicroseconds(FramePhase.vsyncStart);
    final fps = last > first ? (_frames.length - 1) * 1e6 / (last - first) : 0;
    final ok = build <= 16 && raster <= 16;
    summary.value =
        'fps ${fps.toStringAsFixed(1)} · '
        'p95 build ${build.toStringAsFixed(1)} ms · '
        'p95 raster ${raster.toStringAsFixed(1)} ms · '
        '${ok ? 'OK' : 'ACIMA DE 16 ms'} (${_frames.length} frames)';

    final now = DateTime.now();
    if (now.difference(_lastLog) >= const Duration(seconds: 5)) {
      _lastLog = now;
      debugPrint('[bench] ${summary.value}');
    }
  }

  void dispose() => summary.dispose();
}
