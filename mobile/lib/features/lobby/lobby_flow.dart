/// Raiz do fluxo Lobby ↔ mesa: mostra o lobby ou a mesa conforme o [LobbyController].
///
/// Cria o `TableStore` (Riverpod) já ligado a `HubClient.events` e ao `HubClient.clock`, para o
/// store ouvir o `TableSnapshot` do assento antes de a mesa aparecer; ao voltar ao lobby, o store
/// esquece a mesa.
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/lifecycle/command_outbox.dart';
import '../../core/net/hub_client.dart';
import '../../core/pixel/pixel.dart';
import '../table/layout/table_clock.dart';
import '../table/layout/table_screen.dart';
import '../table/state/table_commands.dart';
import '../table/state/table_state.dart';
import '../table/state/sync_probe.dart';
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

  /// Sonda de sincronia do playtest (M3-T15): só com `--dart-define=SYNC_PROBE=true`, nunca em `prod`.
  SyncProbe? _probe;
  ProviderSubscription<TableState?>? _probeSub;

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
    if (kSyncProbeEnabled) {
      final probe = _probe = SyncProbe(fetch: widget.hub.peekSnapshot);
      _probeSub = _container.listen(tableStoreProvider, probe.onState);
    }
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
    _probeSub?.close();
    _probe?.dispose();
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
            final table = TableScreen(
              error: _controller.error,
              onLeave: _controller.phase == LobbyPhase.leaving
                  ? null
                  : _controller.leave,
            );
            final probe = _probe;
            if (probe == null) return table;
            return Stack(
              fit: StackFit.expand,
              children: [table, SyncProbeBadge(probe: probe)],
            );
          },
        ),
      ),
    );
  }
}

/// Selo da sonda de sincronia (só em build de playtest): `SYNC ✓n ✗n ~n` no canto esquerdo, abaixo
/// da barra do topo. Tocar copia o relatório (`SyncProbe.report`) para colar no
/// `docs/qa/m3-playtest.md`. Não é UI do produto: nunca aparece sem `SYNC_PROBE=true`.
class SyncProbeBadge extends StatelessWidget {
  const SyncProbeBadge({super.key, required this.probe});

  final SyncProbe probe;

  @override
  Widget build(BuildContext context) {
    return Align(
      alignment: const Alignment(-1, -0.78),
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: () => Clipboard.setData(ClipboardData(text: probe.report())),
        child: ListenableBuilder(
          listenable: probe,
          builder: (context, _) => ColoredBox(
            color: probe.desync > 0
                ? const Color(0xCCB0182B)
                : const Color(0x99000000),
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 2),
              child: Text(
                'SYNC ✓${probe.ok} ✗${probe.desync} ~${probe.skipped}',
                style: const TextStyle(
                  fontSize: 10,
                  color: Color(0xFFFFFFFF),
                  decoration: TextDecoration.none,
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
