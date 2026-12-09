/// Raiz do fluxo Lobby ↔ mesa: mostra o lobby ou a mesa conforme o [LobbyController].
library;

import 'package:flutter/widgets.dart';

import '../../core/net/hub_client.dart';
import '../../core/pixel/pixel.dart';
import 'lobby_controller.dart';
import 'lobby_screen.dart';
import 'table_placeholder.dart';

class LobbyFlow extends StatefulWidget {
  const LobbyFlow({super.key, required this.hub});

  final HubClient hub;

  @override
  State<LobbyFlow> createState() => _LobbyFlowState();
}

class _LobbyFlowState extends State<LobbyFlow> {
  late final LobbyController _controller = LobbyController(hub: widget.hub);

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return PixelGrid(
      child: ListenableBuilder(
        listenable: _controller,
        builder: (context, _) => _controller.inLobby
            ? LobbyScreen(controller: _controller)
            : TablePlaceholder(controller: _controller),
      ),
    );
  }
}
