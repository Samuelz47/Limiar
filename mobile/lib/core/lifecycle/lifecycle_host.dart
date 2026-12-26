/// Liga o [LifecycleController] ao app: observa o ciclo de vida e põe o banner "reconectando"
/// por cima do conteúdo (M3-T12) e a tela cheia dos estados terminais (M3-T17).
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/theme/typography.dart';
import '../net/hub_client.dart';
import '../pixel/pixel.dart';
import 'lifecycle_controller.dart';
import 'terminal_screen.dart';

/// Texto do banner (PT-BR original, docs/05 §1).
const String kReconnectingText = 'Reconectando…';

/// Descrição para leitor de tela (o banner é uma região "viva": o aviso é lido ao aparecer).
const String kReconnectingSemantics = 'Reconectando ao servidor';

class LifecycleHost extends StatefulWidget {
  const LifecycleHost({super.key, required this.hub, required this.child});

  final HubClient hub;
  final Widget child;

  @override
  State<LifecycleHost> createState() => _LifecycleHostState();
}

class _LifecycleHostState extends State<LifecycleHost>
    with WidgetsBindingObserver {
  late final LifecycleController _controller = LifecycleController(
    hub: widget.hub,
  );

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _controller.dispose();
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    unawaited(_controller.onAppLifecycleState(state));
  }

  @override
  Widget build(BuildContext context) {
    return Stack(
      children: <Widget>[
        Positioned.fill(child: widget.child),
        Positioned(
          top: 0,
          left: 0,
          right: 0,
          child: ListenableBuilder(
            listenable: _controller,
            builder: (context, _) => _controller.showReconnecting
                ? const ReconnectBanner()
                : const SizedBox.shrink(),
          ),
        ),
        // Parada de vez por ordem do servidor: tela cheia por cima de tudo (docs/05 §4.3).
        Positioned.fill(
          child: ListenableBuilder(
            listenable: _controller,
            builder: (context, _) {
              final reason = _controller.terminal;
              if (reason == null) return const SizedBox.shrink();
              return TerminalScreen(
                reason: reason,
                onResume: reason == HubCloseReason.sessionReplaced
                    ? () => unawaited(_controller.resumeSession())
                    : null,
              );
            },
          ),
        ),
      ],
    );
  }
}

/// Faixa no topo, sem capturar toque: o jogo continua visível e os botões seguem no lugar.
/// Só texto (o ícone `wifi_off` é asset e ainda não existe; `AGENTS.md` §4, regra 13).
class ReconnectBanner extends StatelessWidget {
  const ReconnectBanner({super.key});

  @override
  Widget build(BuildContext context) {
    return IgnorePointer(
      child: SafeArea(
        bottom: false,
        child: Padding(
          padding: const EdgeInsets.all(8),
          child: Center(
            child: Semantics(
              liveRegion: true,
              container: true,
              label: kReconnectingSemantics,
              excludeSemantics: true,
              child: PixelPanel(
                style: PixelPanelStyle.sheet,
                child: Text(
                  kReconnectingText,
                  textAlign: TextAlign.center,
                  style: LimiarText.body,
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
