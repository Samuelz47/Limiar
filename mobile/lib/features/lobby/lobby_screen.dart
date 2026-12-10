/// Tela Lobby (`docs/05` §4.2): cartões de sala, seletor de buy-in e `JOGAR` na zona do polegar.
/// O saldo (`PixelDigits`) e o botão Recompensas entram com a M4; aqui só o fluxo de entrada.
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../table/background/felt_background.dart';
import 'lobby_controller.dart';
import 'rooms.dart';

/// Botão de pixel art com alvo de toque mínimo de 48 dp.
class LobbyButton extends StatelessWidget {
  const LobbyButton({
    super.key,
    required this.label,
    required this.onTap,
    this.style = PixelPanelStyle.button,
  });

  final String label;
  final VoidCallback? onTap;
  final PixelPanelStyle style;

  @override
  Widget build(BuildContext context) {
    final enabled = onTap != null;
    final panel = enabled ? style : PixelPanelStyle.disabled;
    return Semantics(
      button: true,
      enabled: enabled,
      label: label,
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: PixelPanel(
            style: panel,
            paddingAp: Spacing.s3,
            child: Center(
              widthFactor: 1,
              heightFactor: 1,
              child: Text(
                label,
                textAlign: TextAlign.center,
                style: LimiarText.button.copyWith(color: panel.onFill),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class LobbyScreen extends StatefulWidget {
  const LobbyScreen({super.key, required this.controller, this.rooms = kRooms});

  final LobbyController controller;
  final List<RoomConfig> rooms;

  @override
  State<LobbyScreen> createState() => _LobbyScreenState();
}

class _LobbyScreenState extends State<LobbyScreen> {
  late RoomConfig _room = widget.rooms.first;
  late int _buyIn = _room.minBuyIn;

  void _pickRoom(RoomConfig r) {
    setState(() {
      _room = r;
      _buyIn = r.minBuyIn;
    });
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: widget.controller,
      builder: (context, _) {
        final c = widget.controller;
        final busy = c.phase != LobbyPhase.idle;
        return FeltBackground(
          intensity: FeltBackground.lobbyIntensity,
          fallbackColor: LimiarColors.abyss,
          child: SafeArea(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[
                  Text('Limiar', style: LimiarText.title),
                  const SizedBox(height: 4),
                  Text('Escolha uma sala', style: LimiarText.caption),
                  const SizedBox(height: 16),
                  for (final r in widget.rooms) ...<Widget>[
                    _RoomCard(
                      room: r,
                      selected: r.tier == _room.tier,
                      onTap: busy ? null : () => _pickRoom(r),
                    ),
                    const SizedBox(height: 8),
                  ],
                  const SizedBox(height: 8),
                  _BuyInSelector(
                    room: _room,
                    value: _buyIn,
                    enabled: !busy,
                    onChanged: (v) => setState(() => _buyIn = v),
                  ),
                  const Spacer(),
                  if (c.error != null) _ErrorBanner(text: c.error!),
                  if (c.phase == LobbyPhase.queued ||
                      c.phase == LobbyPhase.cancelling) ...<Widget>[
                    Text(
                      'Procurando mesa...',
                      textAlign: TextAlign.center,
                      style: LimiarText.body,
                    ),
                    const SizedBox(height: 8),
                    LobbyButton(
                      label: 'CANCELAR',
                      onTap: c.phase == LobbyPhase.queued ? c.cancel : null,
                    ),
                  ] else
                    LobbyButton(
                      label: 'JOGAR',
                      style: PixelPanelStyle.primary,
                      onTap: busy ? null : () => c.join(_room.tier, _buyIn),
                    ),
                ],
              ),
            ),
          ),
        );
      },
    );
  }
}

class _RoomCard extends StatelessWidget {
  const _RoomCard({
    required this.room,
    required this.selected,
    required this.onTap,
  });

  final RoomConfig room;
  final bool selected;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      button: true,
      selected: selected,
      label:
          'Sala ${room.name}, ante ${room.ante}, '
          'buy-in de ${room.minBuyIn} a ${room.maxBuyIn}',
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: PixelPanel(
          style: selected ? PixelPanelStyle.primary : PixelPanelStyle.surface,
          paddingAp: Spacing.s3,
          child: Row(
            children: <Widget>[
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: <Widget>[
                    Text(
                      room.name,
                      style: LimiarText.body.copyWith(
                        color: selected
                            ? PixelPanelStyle.primary.onFill
                            : LimiarColors.text100,
                      ),
                    ),
                    Text(
                      'Buy-in ${formatChips(room.minBuyIn)} a '
                      '${formatChips(room.maxBuyIn)}',
                      style: LimiarText.caption.copyWith(
                        color: selected
                            ? PixelPanelStyle.primary.onFill
                            : LimiarColors.text300,
                      ),
                    ),
                  ],
                ),
              ),
              Text(
                'Ante ${formatChips(room.ante)}',
                style: LimiarText.label.copyWith(
                  color: selected
                      ? PixelPanelStyle.primary.onFill
                      : LimiarColors.gold300,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _BuyInSelector extends StatelessWidget {
  const _BuyInSelector({
    required this.room,
    required this.value,
    required this.enabled,
    required this.onChanged,
  });

  final RoomConfig room;
  final int value;
  final bool enabled;
  final ValueChanged<int> onChanged;

  @override
  Widget build(BuildContext context) {
    final presets = room.buyInPresets;
    const names = <String>['MÍN', 'MEIO', 'MÁX'];
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        Text('Buy-in', style: LimiarText.caption),
        const SizedBox(height: 4),
        Center(
          child: Semantics(
            label: 'Buy-in escolhido ${formatChips(value)}',
            child: ExcludeSemantics(child: PixelDigits.chips(value, scale: 4)),
          ),
        ),
        const SizedBox(height: 8),
        Row(
          children: <Widget>[
            for (var i = 0; i < presets.length; i++) ...<Widget>[
              if (i > 0) const SizedBox(width: 8),
              Expanded(
                child: LobbyButton(
                  label: names[i],
                  style: presets[i] == value
                      ? PixelPanelStyle.primary
                      : PixelPanelStyle.button,
                  onTap: enabled ? () => onChanged(presets[i]) : null,
                ),
              ),
            ],
          ],
        ),
      ],
    );
  }
}

class _ErrorBanner extends StatelessWidget {
  const _ErrorBanner({required this.text});
  final String text;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Semantics(
        liveRegion: true,
        child: PixelPanel(
          style: PixelPanelStyle.danger,
          paddingAp: Spacing.s3,
          child: Text(
            text,
            key: const Key('lobby-error'),
            style: LimiarText.body.copyWith(
              color: PixelPanelStyle.danger.onFill,
            ),
          ),
        ),
      ),
    );
  }
}
