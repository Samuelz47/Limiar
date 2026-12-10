/// Raiz do fluxo Lobby ↔ mesa: mostra o lobby ou a mesa conforme o [LobbyController].
///
/// Cria o `TableStore` (Riverpod) já ligado a `HubClient.events` e ao `HubClient.clock`, para o
/// store ouvir o `TableSnapshot` do assento antes de a mesa aparecer; ao voltar ao lobby, o store
/// esquece a mesa.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/lifecycle/command_outbox.dart';
import '../../core/net/hub_client.dart';
import '../../core/pixel/pixel.dart';
import '../table/layout/table_clock.dart';
import '../table/layout/table_screen.dart';
import '../table/state/table_commands.dart';
import '../table/state/table_state.dart';
import '../table/state/table_store.dart';
import 'lobby_controller.dart';
import 'lobby_screen.dart';

class LobbyFlow extends StatefulWidget {
  const LobbyFlow({super.key, required this.hub});

  final HubClient hub;

  @override
  State<LobbyFlow> createState() => _LobbyFlowState();
}

class _LobbyFlowState extends State<LobbyFlow> {
  late final LobbyController _controller;
  late final ProviderContainer _container;
  late final ProviderSubscription<TableState?> _store;
  StreamSubscription<HubStatus>? _statusSub;
  bool _syncing = false;

  @override
  void initState() {
    super.initState();
    _container = ProviderContainer(
      overrides: [
        tableEventsProvider.overrideWithValue(widget.hub.events),
        serverClockProvider.overrideWithValue(widget.hub.clock),
        // comandos de mesa por `CommandOutbox`: o reenvio repete o mesmo `commandId` (M3-T12)
        tableCommandsProvider.overrideWithValue(
          HubTableCommands(
            hub: widget.hub,
            outbox: CommandOutbox(hub: widget.hub),
          ),
        ),
      ],
    );
    // `listen` mantém o store vivo e inscrito nos eventos mesmo antes da mesa ser mostrada.
    _store = _container.listen(tableStoreProvider, (previous, next) {});
    _controller = LobbyController(hub: widget.hub)
      ..addListener(_forgetTable)
      ..addListener(_ensureTable);
    _statusSub = widget.hub.statusChanges.listen((s) {
      if (s == HubStatus.connected) _ensureTable();
    });
    // Snapshot que chegou antes de este fluxo existir (o hub sobe antes do app): o stream não
    // repete, mas o hub lembra a mesa. Pede o estado de novo (P-34).
    _ensureTable(widget.hub.tableId);
  }

  /// A mesa deve aparecer e o store não tem snapshot (chegou antes de o store existir, ou se
  /// perdeu): pede `Resync` em vez de ficar em "Sincronizando a mesa..." (docs/05 §4.3, P-34).
  /// A resposta é o snapshot (entra pelo `events`, como qualquer outro) ou `NOT_SEATED` (o
  /// `LobbyController` volta ao lobby com o aviso). Se a chamada falhar, o próximo `connected`
  /// tenta de novo; a reconexão também traz o snapshot sozinha. [initialTable] só vale na montagem.
  void _ensureTable([String? initialTable]) {
    if (_syncing || _store.read() != null) return;
    final table = _controller.inLobby ? initialTable : _controller.tableId;
    if (table == null || widget.hub.status != HubStatus.connected) return;
    _syncing = true;
    unawaited(
      widget.hub
          .resync(table)
          .then<void>((_) {}, onError: (Object _) {})
          .whenComplete(() {
        _syncing = false;
      }),
    );
  }

  /// De volta ao lobby (saiu ou foi removido): descarta o cache da mesa.
  void _forgetTable() {
    if (_controller.inLobby && _store.read() != null) {
      _container.read(tableStoreProvider.notifier).clear();
    }
  }

  @override
  void dispose() {
    unawaited(_statusSub?.cancel());
    _controller
      ..removeListener(_forgetTable)
      ..removeListener(_ensureTable)
      ..dispose();
    _store.close();
    _container.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return UncontrolledProviderScope(
      container: _container,
      child: PixelGrid(
        child: ListenableBuilder(
          listenable: _controller,
          builder: (context, _) {
            if (_controller.inLobby) {
              return LobbyScreen(controller: _controller);
            }
            return TableScreen(
              error: _controller.error,
              onLeave: _controller.phase == LobbyPhase.leaving
                  ? null
                  : _controller.leave,
            );
          },
        ),
      ),
    );
  }
}
