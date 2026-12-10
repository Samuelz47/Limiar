/// Fundo "ondas de feltro" da mesa e do lobby (`docs/05` §3.2, M3-T9): pinta o fragment shader
/// `shaders/felt_waves.frag` com as cores do tema de mesa (`docs/05` §2.2) e cai num fundo liso
/// quando o shader não carrega.
///
/// ## Quando o tempo do shader (`uTime`) para
/// - App fora de primeiro plano (`AppLifecycleState` ≠ `resumed`): o `Ticker` para e nenhum frame
///   é pedido.
/// - "Reduzir movimento" (`docs/05` §5.5; padrão = `MediaQuery.disableAnimations`, o mesmo
///   mecanismo do `CardWidget`): quadro estático, `uTime` congelado.
/// - Telas sem animação (Loja): `animate: false`.
/// - Orçamento estourado (`docs/05` §3.2): raster médio > 12 ms em 120 frames congela `uTime`
///   até o widget sair da árvore ([RasterBudgetMonitor]). `uPulse` continua redesenhando.
///
/// ## Fallback
/// Se `FragmentProgram` falhar ao carregar, ou enquanto carrega, o fundo é um `ColoredBox` com
/// [FeltBackground.fallbackColor] (`felt900` na mesa, `abyss` no lobby): o mesmo pixel de antes
/// da M3-T9. Em `flutter test` o carregador padrão não carrega o shader (ver [FeltShaderLoader]),
/// então os goldens existentes ficam idênticos; testes que querem o shader injetam o loader.
///
/// ## Roteiro de medição da GPU (PO; alvo ≤ 3 ms por frame, `docs/05` §7)
/// 1. Aparelho de referência (Android intermediário de 2022 com 4 GB e/ou iPhone 11), cabo USB.
/// 2. `cd mobile && flutter run --profile -t lib/features/table/background/felt_benchmark.dart`
///    (o fundo sozinho em tela cheia, animando; nunca em debug).
/// 3. Deixe 60 s sem tocar. No painel do topo: `p95 raster` dos últimos 300 frames. Toque na tela
///    para alternar entre shader e fundo liso e anote os dois números: o custo do shader é a
///    diferença (o raster do fundo liso é o piso do aparelho).
/// 4. Para o tempo de GPU em si: DevTools (link que o `flutter run` imprime) → Performance →
///    selecione um frame → "Raster" (no iPhone, Xcode → Debug Navigator → GPU, ou Instruments
///    "Metal System Trace"; no Android, `adb shell dumpsys gfxinfo <pacote> framestats`).
/// 5. Passa se a diferença for ≤ 3 ms. Anote modelo, números e o tema no PR/`docs/STATUS.md`.
library;

import 'dart:async';
import 'dart:io' show Platform;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/table_themes.dart';
import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';

/// Carrega o programa do shader. Falha (exceção) = fallback.
typedef FeltProgramLoader = Future<ui.FragmentProgram> Function();

/// Carregadores do shader.
abstract final class FeltShaderLoader {
  /// Caminho declarado em `pubspec.yaml > flutter > shaders`.
  static const String assetKey = 'shaders/felt_waves.frag';

  /// Carrega o `.frag` compilado do bundle.
  static Future<ui.FragmentProgram> asset() =>
      ui.FragmentProgram.fromAsset(assetKey);

  /// Padrão do app: [asset], exceto em `flutter test`, onde lança [FeltShaderDisabled] e o fundo
  /// fica liso. Motivo: os goldens e testes de tela existentes (mesa, lobby) desenham o fundo liso
  /// e usam `pumpAndSettle`, que nunca termina com um `Ticker` rodando.
  static Future<ui.FragmentProgram> platformDefault() {
    if (_inFlutterTest) {
      return Future<ui.FragmentProgram>.error(const FeltShaderDisabled());
    }
    return asset();
  }

  static final bool _inFlutterTest =
      !kIsWeb && Platform.environment.containsKey('FLUTTER_TEST');
}

/// O carregador padrão desligou o shader (ambiente de teste).
final class FeltShaderDisabled implements Exception {
  const FeltShaderDisabled();

  @override
  String toString() => 'FeltShaderDisabled: shader desligado em flutter test';
}

class FeltBackground extends StatefulWidget {
  const FeltBackground({
    super.key,
    this.theme = TableThemeData.graphite,
    this.intensity = tableIntensity,
    this.vignette = defaultVignette,
    this.pulse = 0,
    this.pulseColor = LimiarColors.crimson800,
    this.animate = true,
    this.reduceMotion,
    this.fallbackColor = LimiarColors.felt900,
    this.loader,
    this.child,
  })  : assert(intensity >= 0 && intensity <= 1),
        assert(pulse >= 0 && pulse <= 1);

  /// `uIntensity` da mesa e do lobby (`docs/05` §3.2).
  static const double tableIntensity = 0.35;
  static const double lobbyIntensity = 0.25;

  /// `uVignette` padrão.
  static const double defaultVignette = 0.55;

  /// Tema de mesa: `deep/mid/hi` viram `uColorDeep/Mid/Hi`.
  final TableThemeData theme;
  final double intensity;
  final double vignette;

  /// 0..1: flash de evento (estouro → `crimson800`, vitória → `gold700`). Quem anima é o chamador.
  final double pulse;
  final Color pulseColor;

  /// `false` em telas sem animação (Loja): quadro estático.
  final bool animate;

  /// Força "Reduzir movimento". `null`: `MediaQuery.disableAnimations`.
  final bool? reduceMotion;

  /// Cor do fundo liso (fallback e enquanto o shader carrega).
  final Color fallbackColor;

  /// `null`: [FeltShaderLoader.platformDefault].
  final FeltProgramLoader? loader;

  final Widget? child;

  @override
  State<FeltBackground> createState() => FeltBackgroundState();
}

/// Público só para os testes lerem o estado do relógio.
class FeltBackgroundState extends State<FeltBackground>
    with SingleTickerProviderStateMixin, WidgetsBindingObserver {
  late final Ticker _ticker = createTicker(_onTick);
  final ValueNotifier<double> _time = ValueNotifier<double>(0);
  final RasterBudgetMonitor _budget = RasterBudgetMonitor();

  ui.FragmentShader? _shader;
  bool _loadFailed = false;
  bool _degraded = false;
  bool _timingsOn = false;
  double _timeBase = 0;
  AppLifecycleState? _lifecycle;

  /// O shader carregou e está sendo pintado.
  @visibleForTesting
  bool get usingShader => _shader != null;

  /// O carregamento falhou (fundo liso definitivo).
  @visibleForTesting
  bool get loadFailed => _loadFailed;

  /// `uTime` está avançando (o `Ticker` pede frames).
  @visibleForTesting
  bool get isAnimating => _ticker.isActive;

  /// `uTime` atual em segundos.
  @visibleForTesting
  double get time => _time.value;

  /// O orçamento de raster estourou e `uTime` ficou congelado.
  @visibleForTesting
  bool get degraded => _degraded;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _lifecycle = WidgetsBinding.instance.lifecycleState;
    unawaited(_load());
  }

  Future<void> _load() async {
    final loader = widget.loader ?? FeltShaderLoader.platformDefault;
    try {
      final program = await loader();
      if (!mounted) return;
      setState(() => _shader = program.fragmentShader());
      _sync();
    } catch (_) {
      // Qualquer falha (asset ausente, backend sem suporte, teste): fundo liso.
      if (!mounted) return;
      setState(() => _loadFailed = true);
    }
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _sync();
  }

  @override
  void didUpdateWidget(FeltBackground oldWidget) {
    super.didUpdateWidget(oldWidget);
    _sync();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _lifecycle = state;
    _sync();
  }

  bool get _reduceMotion =>
      widget.reduceMotion ??
      MediaQuery.maybeDisableAnimationsOf(context) ??
      false;

  bool get _foreground =>
      _lifecycle == null || _lifecycle == AppLifecycleState.resumed;

  bool get _shouldRun =>
      _shader != null &&
      widget.animate &&
      !_reduceMotion &&
      _foreground &&
      !_degraded;

  /// Liga ou desliga o relógio conforme as condições acima.
  void _sync() {
    final run = _shouldRun;
    if (run && !_ticker.isActive) {
      _ticker.start();
    } else if (!run && _ticker.isActive) {
      _timeBase = _time.value;
      _ticker.stop();
    }
    _setTimings(run);
  }

  void _onTick(Duration elapsed) {
    _time.value = _timeBase + elapsed.inMicroseconds / 1e6;
  }

  void _setTimings(bool on) {
    if (on == _timingsOn) return;
    _timingsOn = on;
    if (on) {
      _budget.reset();
      SchedulerBinding.instance.addTimingsCallback(_onTimings);
    } else {
      SchedulerBinding.instance.removeTimingsCallback(_onTimings);
    }
  }

  void _onTimings(List<ui.FrameTiming> timings) {
    if (!mounted || _degraded) return;
    if (_budget.add(timings)) {
      _degraded = true;
      _sync();
    }
  }

  /// Entrada de teste para o caminho de orçamento estourado.
  @visibleForTesting
  void debugReportTimings(List<ui.FrameTiming> timings) => _onTimings(timings);

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _setTimings(false);
    _ticker.dispose();
    _time.dispose();
    _shader?.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final shader = _shader;
    // Árvore estável (o filho não remonta quando o shader termina de carregar): o `ColoredBox`
    // é o fallback e fica por baixo; o shader, opaco, cobre-o na própria camada.
    return ColoredBox(
      color: widget.fallbackColor,
      child: Stack(
        fit: StackFit.passthrough,
        children: <Widget>[
          Positioned.fill(
            child: RepaintBoundary(
              child: CustomPaint(
                painter: shader == null
                    ? null
                    : FeltPainter(
                        shader: shader,
                        time: _time,
                        apDp: PixelGrid.of(context).ap,
                        theme: widget.theme,
                        intensity: widget.intensity,
                        vignette: widget.vignette,
                        pulse: widget.pulse,
                        pulseColor: widget.pulseColor,
                      ),
              ),
            ),
          ),
          widget.child ?? const SizedBox.expand(),
        ],
      ),
    );
  }
}

/// Preenche os uniforms de `felt_waves.frag` (a ordem é a do arquivo) e pinta a área toda.
class FeltPainter extends CustomPainter {
  FeltPainter({
    required this.shader,
    required this.time,
    required this.apDp,
    required this.theme,
    required this.intensity,
    required this.vignette,
    required this.pulse,
    required this.pulseColor,
  }) : super(repaint: time);

  final ui.FragmentShader shader;
  final ValueListenable<double> time;

  /// 1 ap em dp (`uPixel`).
  final double apDp;
  final TableThemeData theme;
  final double intensity;
  final double vignette;
  final double pulse;
  final Color pulseColor;

  @override
  void paint(Canvas canvas, Size size) {
    var i = 0;
    void f(double v) => shader.setFloat(i++, v);
    void rgb(Color c) {
      f(c.r);
      f(c.g);
      f(c.b);
    }

    f(size.width); // uSize
    f(size.height);
    f(time.value); // uTime
    f(apDp); // uPixel
    f(intensity); // uIntensity
    f(vignette); // uVignette
    f(pulse); // uPulse
    rgb(theme.deep); // uColorDeep
    rgb(theme.mid); // uColorMid
    rgb(theme.hi); // uColorHi
    rgb(pulseColor); // uPulseColor
    canvas.drawRect(Offset.zero & size, Paint()..shader = shader);
  }

  @override
  bool shouldRepaint(FeltPainter old) =>
      old.shader != shader ||
      old.time != time ||
      old.apDp != apDp ||
      old.theme != theme ||
      old.intensity != intensity ||
      old.vignette != vignette ||
      old.pulse != pulse ||
      old.pulseColor != pulseColor;
}

/// Regra de fallback de `docs/05` §3.2: raster médio > [limit] em [window] frames seguidos.
final class RasterBudgetMonitor {
  RasterBudgetMonitor({
    this.window = 120,
    this.limit = const Duration(milliseconds: 12),
  });

  final int window;
  final Duration limit;

  int _frames = 0;
  int _rasterMicros = 0;

  void reset() {
    _frames = 0;
    _rasterMicros = 0;
  }

  /// Soma os frames; a cada [window] frames fecha a janela. `true` se a janela fechada estourou.
  bool add(Iterable<ui.FrameTiming> timings) {
    var exceeded = false;
    for (final t in timings) {
      _frames++;
      _rasterMicros += t.rasterDuration.inMicroseconds;
      if (_frames == window) {
        if (_rasterMicros / window > limit.inMicroseconds) exceeded = true;
        reset();
      }
    }
    return exceeded;
  }
}
