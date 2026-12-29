/// Tela Lobby (`docs/05` §4.2): cartões de sala, seletor de buy-in e `JOGAR` na zona do polegar.
/// Com o REST ligado (M4-T10), mostra o saldo do servidor (`PixelDigits`) e os atalhos Recompensas,
/// Loja e Perfil; sem ele, só o fluxo de entrada.
library;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../table/background/felt_background.dart';
import '../table/widgets/card_sprite.dart';
import '../profile/wallet_store.dart';
import 'lobby_controller.dart';
import 'queue_screen.dart';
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
              // rótulo longo em coluna estreita (grade da loja) encolhe em vez de quebrar a palavra
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: Text(
                  label,
                  maxLines: 1,
                  textAlign: TextAlign.center,
                  style: LimiarText.button.copyWith(color: panel.onFill),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class LobbyScreen extends StatefulWidget {
  const LobbyScreen({
    super.key,
    required this.controller,
    this.rooms = kRooms,
    this.wallet,
    this.onRewards,
    this.onShop,
    this.onProfile,
    this.onClick,
    this.onTutorial,
    this.backSku = CardSprites.defaultBack,
  });

  final LobbyController controller;
  final List<RoomConfig> rooms;

  /// Saldo do servidor; sem ele, nada é mostrado.
  final WalletStore? wallet;
  final VoidCallback? onRewards;
  final VoidCallback? onShop;
  final VoidCallback? onProfile;

  /// `sfx_ui` (`docs/05` §6), uma vez por toque num botão habilitado.
  final VoidCallback? onClick;

  /// Abre o "Como jogar" (`docs/05` §4.11), pelo `?` da linha do título.
  final VoidCallback? onTutorial;

  /// Verso equipado, mostrado na tela de procura de mesa.
  final String backSku;

  @override
  State<LobbyScreen> createState() => _LobbyScreenState();
}

class _LobbyScreenState extends State<LobbyScreen> {
  late RoomConfig _room = widget.rooms.first;
  late int _buyIn = _room.minBuyIn;

  @override
  void didUpdateWidget(LobbyScreen old) {
    super.didUpdateWidget(old);
    if (identical(old.rooms, widget.rooms)) return;
    // A lista do servidor chegou: mantém a sala escolhida (e o buy-in, se ainda couber).
    final same = widget.rooms.where((r) => r.tier == _room.tier);
    if (same.isEmpty) {
      _room = widget.rooms.first;
      _buyIn = _room.minBuyIn;
    } else {
      _room = same.first;
      _buyIn = _buyIn.clamp(_room.minBuyIn, _room.maxBuyIn);
    }
  }

  /// [action] precedida do clique; `null` (botão desabilitado) continua `null`.
  VoidCallback? _clicking(VoidCallback? action) => action == null
      ? null
      : () {
          widget.onClick?.call();
          action();
        };

  void _pickRoom(RoomConfig r) {
    setState(() {
      _room = r;
      _buyIn = r.minBuyIn;
    });
  }

  /// `RECOMPENSAS`, `LOJA` e `PERFIL` acima do `JOGAR`, na zona do polegar.
  Widget _shortcuts(bool busy) {
    Widget button(String label, VoidCallback? onTap) => Expanded(
      child: LobbyButton(label: label, onTap: _clicking(busy ? null : onTap)),
    );
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Row(
        children: <Widget>[
          button('PRÊMIOS', widget.onRewards),
          const SizedBox(width: 8),
          button('LOJA', widget.onShop),
          const SizedBox(width: 8),
          button('PERFIL', widget.onProfile),
        ],
      ),
    );
  }

  Widget _queue(LobbyController c) {
    return QueueScreen(
      content: QueueContent(
        roomName: _room.name,
        buyIn: _buyIn,
        backSku: widget.backSku,
        error: c.error,
        cancel: LobbyButton(
          label: 'CANCELAR',
          onTap: _clicking(c.phase == LobbyPhase.queued ? c.cancel : null),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: widget.controller,
      builder: (context, _) {
        final c = widget.controller;
        // na fila, a tela de procura toma o lugar do lobby (a sala e o buy-in escolhidos ficam)
        if (c.phase == LobbyPhase.queued || c.phase == LobbyPhase.cancelling) {
          return _queue(c);
        }
        final busy = c.phase != LobbyPhase.idle;
        final enlarged = MediaQuery.textScalerOf(context).scale(1) > 1;
        // tela baixa com texto ampliado: aperta o que não é toque, para o buy-in caber (P-462)
        final compact = enlarged && MediaQuery.sizeOf(context).height < 700;
        return FeltBackground(
          intensity: FeltBackground.lobbyIntensity,
          fallbackColor: LimiarColors.abyss,
          child: SafeArea(
            child: ContentWidth(
              child: Padding(
                padding: EdgeInsets.symmetric(
                  horizontal: 16,
                  vertical: compact ? 8 : 16,
                ),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: <Widget>[
                    // a parte de cima rola só quando não cabe (360×640 com texto grande, ou com
                    // o aviso de erro); o pé, com o `JOGAR`, fica sempre na tela (P-443)
                    Expanded(
                      child: SingleChildScrollView(
                        key: const Key('lobby-scroll'),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: <Widget>[
                            Row(
                              children: <Widget>[
                                Expanded(
                                  child: Text(
                                    'Limiar',
                                    style: LimiarText.title,
                                  ),
                                ),
                                if (widget.onTutorial != null) ...<Widget>[
                                  _HelpButton(
                                    onTap: _clicking(
                                      busy ? null : widget.onTutorial,
                                    ),
                                  ),
                                  const SizedBox(width: 12),
                                ],
                                if (widget.wallet != null)
                                  _Balance(wallet: widget.wallet!),
                              ],
                            ),
                            const SizedBox(height: 4),
                            Text('Escolha uma sala', style: LimiarText.caption),
                            SizedBox(height: compact ? 8 : 16),
                            for (final r in widget.rooms) ...<Widget>[
                              _RoomCard(
                                room: r,
                                selected: r.tier == _room.tier,
                                onTap: _clicking(
                                  busy ? null : () => _pickRoom(r),
                                ),
                              ),
                              SizedBox(height: compact ? 4 : 8),
                            ],
                            // folga só no texto 1,0: ampliado, ela faria a tela rolar (P-443)
                            if (!enlarged) const SizedBox(height: 8),
                            _BuyInSelector(
                              room: _room,
                              value: _buyIn,
                              enabled: !busy,
                              compact: compact,
                              onChanged: (v) => setState(() => _buyIn = v),
                              clicking: _clicking,
                            ),
                          ],
                        ),
                      ),
                    ),
                    if (c.error != null) _ErrorBanner(text: c.error!),
                    if (widget.onShop != null) _shortcuts(busy),
                    LobbyButton(
                      label: 'JOGAR',
                      style: PixelPanelStyle.primary,
                      onTap: _clicking(
                        busy ? null : () => c.join(_room.tier, _buyIn),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        );
      },
    );
  }
}

/// `?` quadrado, com alvo de 48 dp, que abre o "Como jogar".
class _HelpButton extends StatelessWidget {
  const _HelpButton({required this.onTap});

  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final style = onTap == null
        ? PixelPanelStyle.disabled
        : PixelPanelStyle.button;
    return Semantics(
      button: true,
      enabled: onTap != null,
      label: 'Como jogar',
      excludeSemantics: true,
      child: GestureDetector(
        key: const Key('lobby-help'),
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: SizedBox.square(
          dimension: kMinTouchTargetDp,
          child: PixelPanel(
            style: style,
            paddingAp: 0,
            child: Center(
              child: Text(
                '?',
                style: LimiarText.button.copyWith(color: style.onFill),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

/// Saldo do servidor no canto do lobby.
class _Balance extends StatelessWidget {
  const _Balance({required this.wallet});
  final WalletStore wallet;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: wallet,
      builder: (context, _) {
        final b = wallet.balance;
        if (b == null) return const SizedBox.shrink();
        return Semantics(
          label: 'Saldo ${formatChips(b)} fichas',
          child: ExcludeSemantics(
            child: PixelDigits.chips(
              b,
              key: const Key('lobby-balance'),
              scale: 3,
              color: LimiarColors.gold300,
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
    final ante = Text(
      'Ante ${formatChips(room.ante)}',
      style: LimiarText.label.copyWith(
        color: selected ? PixelPanelStyle.primary.onFill : LimiarColors.gold300,
      ),
    );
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
              ante,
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
    required this.clicking,
    required this.compact,
  });

  final RoomConfig room;
  final int value;
  final bool enabled;

  /// Rótulo e valor na mesma linha, com o valor menor (P-462).
  final bool compact;
  final ValueChanged<int> onChanged;
  final VoidCallback? Function(VoidCallback?) clicking;

  @override
  Widget build(BuildContext context) {
    final presets = room.buyInPresets;
    const names = <String>['MÍN', 'MEIO', 'MÁX'];
    final label = Text('Buy-in', style: LimiarText.caption);
    final chosen = Semantics(
      label: 'Buy-in escolhido ${formatChips(value)}',
      child: ExcludeSemantics(
        child: PixelDigits.chips(value, scale: compact ? 3 : 4),
      ),
    );
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        if (compact)
          Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: <Widget>[label, chosen],
          )
        else ...<Widget>[
          label,
          const SizedBox(height: 4),
          Center(child: chosen),
        ],
        SizedBox(height: compact ? 4 : 8),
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
                  onTap: clicking(enabled ? () => onChanged(presets[i]) : null),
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
