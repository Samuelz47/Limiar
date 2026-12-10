import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/table_themes.dart';
import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import 'felt_background.dart';

/// Medição do shader `felt_waves` pelo PO (alvo ≤ 3 ms de GPU por frame, `docs/05` §7). O roteiro
/// está no topo de `felt_background.dart`:
/// `flutter run --profile -t lib/features/table/background/felt_benchmark.dart`.
///
/// - Tela cheia com o fundo da mesa animando (tema padrão).
/// - **Toque**: alterna shader ↔ fundo liso (o liso é o piso de raster do aparelho).
/// - **Toque duplo**: próximo tema de `docs/05` §2.2.
/// - Painel no rodapé: modo, tema, fps e p95 de raster dos últimos 300 frames (e log `[felt]`).
///
/// Se o raster médio passar de 12 ms em 120 frames, o próprio fundo congela `uTime` (fallback de
/// `docs/05` §3.2): ondas paradas durante a medição já indicam reprovação.
void main() {
  runApp(const FeltBenchmarkApp());
}

class FeltBenchmarkApp extends StatelessWidget {
  const FeltBenchmarkApp({super.key, this.showStats = true, this.loader});

  /// Painel e `PerformanceOverlay` (desligados nos testes).
  final bool showStats;

  /// Carregador do shader no modo "shader" (`null`: o asset do app).
  final FeltProgramLoader? loader;

  @override
  Widget build(BuildContext context) {
    return WidgetsApp(
      title: 'Limiar · benchmark do fundo',
      color: LimiarColors.abyss,
      debugShowCheckedModeBanner: false,
      showPerformanceOverlay: showStats && !kDebugMode,
      pageRouteBuilder: <T>(RouteSettings settings, WidgetBuilder builder) =>
          PageRouteBuilder<T>(
        settings: settings,
        pageBuilder: (context, _, __) => builder(context),
      ),
      home: PixelGrid(
        child: FeltBenchmarkScene(showStats: showStats, loader: loader),
      ),
    );
  }
}

class FeltBenchmarkScene extends StatefulWidget {
  const FeltBenchmarkScene({super.key, this.showStats = true, this.loader});

  final bool showStats;
  final FeltProgramLoader? loader;

  @override
  State<FeltBenchmarkScene> createState() => _FeltBenchmarkSceneState();
}

class _FeltBenchmarkSceneState extends State<FeltBenchmarkScene> {
  final _RasterStats _stats = _RasterStats();
  bool _flat = false;
  int _theme = 0;

  @override
  void initState() {
    super.initState();
    if (widget.showStats) {
      SchedulerBinding.instance.addTimingsCallback(_stats.add);
    }
  }

  @override
  void dispose() {
    if (widget.showStats) {
      SchedulerBinding.instance.removeTimingsCallback(_stats.add);
    }
    _stats.dispose();
    super.dispose();
  }

  static Future<ui.FragmentProgram> _noShader() =>
      Future<ui.FragmentProgram>.error(StateError('fundo liso'));

  void _toggle() => setState(() {
        _flat = !_flat;
        _stats.reset();
      });

  void _nextTheme() => setState(() {
        _theme = (_theme + 1) % TableThemeData.all.length;
        _stats.reset();
      });

  @override
  Widget build(BuildContext context) {
    final theme = TableThemeData.all[_theme];
    final grid = PixelGrid.of(context);
    _stats.label = '${_flat ? 'liso' : 'shader'} · ${theme.sku}';
    return GestureDetector(
      behavior: HitTestBehavior.opaque,
      onTap: _toggle,
      onDoubleTap: _nextTheme,
      child: FeltBackground(
        // remonta ao alternar: o carregador só roda no initState
        key: ValueKey<bool>(_flat),
        theme: theme,
        loader: _flat ? _noShader : (widget.loader ?? FeltShaderLoader.asset),
        child: widget.showStats
            ? Align(
                alignment: Alignment.bottomCenter,
                child: Padding(
                  padding: EdgeInsets.all(grid.toDp(4)),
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
              )
            : null,
      ),
    );
  }
}

/// Últimos 300 frames: fps e p95 de raster.
class _RasterStats {
  static const int window = 300;

  final List<ui.FrameTiming> _frames = <ui.FrameTiming>[];
  final ValueNotifier<String> summary = ValueNotifier<String>(
    'medindo… (rode em --profile)',
  );
  String label = '';
  DateTime _lastLog = DateTime.fromMillisecondsSinceEpoch(0);

  void reset() => _frames.clear();

  void add(List<ui.FrameTiming> timings) {
    _frames.addAll(timings);
    if (_frames.length > window) {
      _frames.removeRange(0, _frames.length - window);
    }
    if (_frames.length < 30) return;

    final ms = _frames
        .map((f) => f.rasterDuration.inMicroseconds / 1000)
        .toList()
      ..sort();
    final p95 = ms[math.min(ms.length - 1, (ms.length * 0.95).floor())];
    final first =
        _frames.first.timestampInMicroseconds(ui.FramePhase.vsyncStart);
    final last = _frames.last.timestampInMicroseconds(ui.FramePhase.vsyncStart);
    final fps = last > first ? (_frames.length - 1) * 1e6 / (last - first) : 0;
    summary.value = '$label · fps ${fps.toStringAsFixed(1)} · '
        'p95 raster ${p95.toStringAsFixed(2)} ms (${_frames.length} frames)';

    final now = DateTime.now();
    if (now.difference(_lastLog) >= const Duration(seconds: 5)) {
      _lastLog = now;
      debugPrint('[felt] ${summary.value}');
    }
  }

  void dispose() => summary.dispose();
}
