/// Tela Lobby (`docs/05` §4.2): logo e leque de cartas sobre o portal, faixa de entrada em fichas e
/// `JOGAR`, que abre a escolha do valor. As faixas são as salas do servidor, sem o nome delas.
/// Com o REST ligado (M4-T10), mostra perfil, saldo do servidor (`PixelDigits`), Loja e
/// Recompensas; sem ele, só o fluxo de entrada.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../shop/chips_texts.dart' show fullChips;
import '../table/widgets/card_sprite.dart';
import '../profile/wallet_store.dart';
import 'buy_in_picker.dart';
import 'clareira.dart';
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
      onTap: onTap,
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
    this.displayName = '',
    this.avatarSku,
    this.onRewards,
    this.onShop,
    this.onProfile,
    this.onFriends,
    this.onSettings,
    this.onClick,
    this.onTutorial,
    this.canHandleBack,
    this.backSku = CardSprites.defaultBack,
  });

  final LobbyController controller;
  final List<RoomConfig> rooms;

  /// Saldo do servidor; sem ele, nada é mostrado.
  final WalletStore? wallet;

  /// Nome e avatar do botão de Perfil.
  final String displayName;
  final String? avatarSku;
  final VoidCallback? onRewards;
  final VoidCallback? onShop;
  final VoidCallback? onProfile;

  /// Abre Amigos; `null` com o social desligado, e o rodapé fica só com Loja e Recompensas.
  final VoidCallback? onFriends;

  /// Abre o sheet de ajustes.
  final VoidCallback? onSettings;

  /// `sfx_ui` (`docs/05` §6), uma vez por toque num botão habilitado.
  final VoidCallback? onClick;

  /// Abre o "Como jogar" (`docs/05` §4.11).
  final VoidCallback? onTutorial;

  /// `false` enquanto houver algo por cima: o voltar do sistema não é do popup de entrada.
  final bool Function()? canHandleBack;

  /// Verso equipado, no leque e na tela de procura de mesa.
  final String backSku;

  @override
  State<LobbyScreen> createState() => _LobbyScreenState();
}

class _LobbyScreenState extends State<LobbyScreen> {
  late RoomConfig _room = widget.rooms.first;
  late int _buyIn = _room.minBuyIn;

  /// O popup de entrada está aberto.
  bool _picking = false;

  @override
  void didUpdateWidget(LobbyScreen old) {
    super.didUpdateWidget(old);
    if (identical(old.rooms, widget.rooms)) return;
    // A lista do servidor chegou: mantém a faixa escolhida (e a entrada, se ainda couber).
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

  /// Faixa vizinha, dando a volta nas pontas.
  void _shiftRoom(int by) {
    final rooms = widget.rooms;
    final at = rooms.indexWhere((r) => r.tier == _room.tier);
    setState(() {
      _room = rooms[(at + by) % rooms.length];
      _buyIn = _room.minBuyIn;
    });
  }

  void _setPicking(bool open) => setState(() => _picking = open);

  void _enter() {
    _setPicking(false);
    unawaited(widget.controller.join(_room.tier, _buyIn));
  }

  Widget _queue(LobbyController c) {
    return QueueScreen(
      content: QueueContent(
        // o valor pedido, não o do seletor: `/api/rooms` pode responder com a fila aberta (SEC-2)
        buyIn: c.requestedBuyIn,
        backSku: widget.backSku,
        error: c.error,
        cancel: ClareiraButton(
          label: 'Sair da fila',
          onTap: _clicking(c.phase == LobbyPhase.queued ? c.cancel : null),
        ),
      ),
    );
  }

  Widget _home(LobbyController c, bool busy) {
    final media = MediaQuery.of(context);
    VoidCallback? tap(VoidCallback? action) => _clicking(busy ? null : action);
    final canShift = widget.rooms.length > 1;
    // tela alta: folga entre o "Como jogar" e o rodapé, para o leque ficar junto do portal
    final slack = ((media.size.height - 640) * 0.5).clamp(0.0, 340.0);
    return SafeArea(
      child: ContentWidth(
        child: LayoutBuilder(
          builder: (context, box) {
            final width = box.maxWidth;
            return Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: <Widget>[
                _Header(
                  wallet: widget.wallet,
                  displayName: widget.displayName,
                  avatarSku: widget.avatarSku,
                  onProfile: tap(widget.onProfile),
                  showProfile: widget.onProfile != null,
                  onSettings: tap(widget.onSettings),
                  showSettings: widget.onSettings != null,
                ),
                // esta parte encolhe e, em último caso, rola; o `JOGAR` e o rodapé ficam (P-443)
                Expanded(
                  child: LayoutBuilder(
                    builder: (context, area) => SingleChildScrollView(
                      key: const Key('lobby-scroll'),
                      child: SizedBox(
                        height: math.max(
                          area.maxHeight,
                          kMinTouchTargetDp + 48 + media.textScaler.scale(24),
                        ),
                        child: Column(
                          children: <Widget>[
                            Expanded(
                              child: _Hero(
                                width: width,
                                backSku: widget.backSku,
                              ),
                            ),
                            const SizedBox(height: 4),
                            _RangeSelector(
                              key: const Key('lobby-range'),
                              room: _room,
                              onPrevious: tap(
                                canShift ? () => _shiftRoom(-1) : null,
                              ),
                              onNext: tap(
                                canShift ? () => _shiftRoom(1) : null,
                              ),
                            ),
                          ],
                        ),
                      ),
                    ),
                  ),
                ),
                if (c.error != null)
                  Padding(
                    padding: const EdgeInsets.fromLTRB(16, 4, 16, 0),
                    child: _ErrorBanner(text: c.error!),
                  ),
                const SizedBox(height: 6),
                Padding(
                  padding: EdgeInsets.symmetric(horizontal: width * 0.15),
                  child: ClareiraButton(
                    label: 'JOGAR',
                    large: true,
                    onTap: tap(() => _setPicking(true)),
                  ),
                ),
                const SizedBox(height: 6),
                if (widget.onTutorial != null)
                  Center(
                    child: ClareiraTap(
                      key: const Key('lobby-help'),
                      label: 'Como jogar',
                      onTap: tap(widget.onTutorial),
                      child: Padding(
                        padding: const EdgeInsets.symmetric(horizontal: 12),
                        child: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: <Widget>[
                            const ClareiraIcon('ajuda', size: 20),
                            const SizedBox(width: 8),
                            Text(
                              'Como jogar',
                              style: LimiarText.body.copyWith(fontSize: 18),
                            ),
                          ],
                        ),
                      ),
                    ),
                  ),
                SizedBox(height: slack),
                if (widget.onShop != null || widget.onRewards != null)
                  _Footer(
                    onShop: tap(widget.onShop),
                    onRewards: tap(widget.onRewards),
                    onFriends: tap(widget.onFriends),
                    showFriends: widget.onFriends != null,
                  ),
              ],
            );
          },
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
        // na fila, a tela de procura toma o lugar do lobby (a faixa e a entrada escolhidas ficam)
        if (c.phase == LobbyPhase.queued || c.phase == LobbyPhase.cancelling) {
          return _queue(c);
        }
        return PopScope(
          canPop: !_picking,
          onPopInvokedWithResult: (didPop, _) {
            if (didPop || !_picking) return;
            if (widget.canHandleBack?.call() ?? true) _setPicking(false);
          },
          child: Stack(
            fit: StackFit.expand,
            children: <Widget>[
              const ColoredBox(color: LimiarColors.abyss),
              const Scenery(scene: 'forest'),
              _home(c, c.phase != LobbyPhase.idle),
              if (_picking)
                BuyInPicker(
                  room: _room,
                  value: _buyIn,
                  onChanged: (v) => setState(() => _buyIn = v),
                  onConfirm: _enter,
                  onClose: () => _setPicking(false),
                  onClick: widget.onClick,
                ),
            ],
          ),
        );
      },
    );
  }
}

/// Perfil à esquerda; saldo e ajustes à direita.
class _Header extends StatelessWidget {
  const _Header({
    required this.wallet,
    required this.displayName,
    required this.avatarSku,
    required this.onProfile,
    required this.showProfile,
    required this.onSettings,
    required this.showSettings,
  });

  final WalletStore? wallet;
  final String displayName;
  final String? avatarSku;
  final VoidCallback? onProfile;
  final bool showProfile;
  final VoidCallback? onSettings;
  final bool showSettings;

  @override
  Widget build(BuildContext context) {
    final sku = avatarSku;
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
      child: Row(
        children: <Widget>[
          Expanded(
            child: !showProfile
                ? const SizedBox(height: kMinTouchTargetDp)
                : Align(
                    alignment: Alignment.centerLeft,
                    child: ClareiraTap(
                      key: const Key('lobby-profile'),
                      label: displayName.isEmpty
                          ? 'Perfil'
                          : 'Perfil de $displayName',
                      onTap: onProfile,
                      child: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: <Widget>[
                          if (sku != null)
                            Image.asset(
                              portraitAsset(sku),
                              width: 40,
                              height: 40,
                              filterQuality: FilterQuality.none,
                              gaplessPlayback: true,
                              excludeFromSemantics: true,
                            ),
                          const SizedBox(width: 8),
                          Flexible(
                            child: DigitText(
                              displayName.isEmpty ? 'Perfil' : displayName,
                              align: TextAlign.left,
                              maxLines: 1,
                              style: LimiarText.body,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ),
          ),
          if (wallet != null) _Balance(wallet: wallet!),
          if (showSettings)
            ClareiraTap(
              key: const Key('lobby-settings'),
              label: 'Ajustes',
              onTap: onSettings,
              child: const Center(
                widthFactor: 1,
                heightFactor: 1,
                child: ClareiraIcon('ajustes', size: 28),
              ),
            ),
        ],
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
            child: Row(
              mainAxisSize: MainAxisSize.min,
              children: <Widget>[
                const SizedBox(width: 8),
                const ClareiraIcon('ficha', size: 22),
                const SizedBox(width: 6),
                PixelDigits.chips(
                  b,
                  key: const Key('lobby-balance'),
                  scale: 1,
                  color: LimiarColors.gold300,
                ),
                const SizedBox(width: 8),
              ],
            ),
          ),
        );
      },
    );
  }
}

/// Logo no alto e leque de cartas embaixo, flutuando de leve. Encolhe quando falta altura.
class _Hero extends StatefulWidget {
  const _Hero({required this.width, required this.backSku});

  final double width;
  final String backSku;

  @override
  State<_Hero> createState() => _HeroState();
}

class _HeroState extends State<_Hero> with SingleTickerProviderStateMixin {
  late final AnimationController _float = AnimationController(
    vsync: this,
    duration: const Duration(seconds: 6),
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    // "Reduzir movimento" (`docs/05` §5.5): tudo parado.
    if (MediaQuery.disableAnimationsOf(context)) {
      _float
        ..stop()
        ..value = 0;
    } else if (!_float.isAnimating) {
      _float.repeat();
    }
  }

  @override
  void dispose() {
    _float.dispose();
    super.dispose();
  }

  Widget _card(int? value, double width, double turn) {
    final size = CardSize.normal.sizeDp(PixelGrid.of(context));
    return Transform.rotate(
      angle: turn * math.pi / 180,
      alignment: Alignment.bottomCenter,
      child: SizedBox(
        width: width,
        height: width * size.height / size.width,
        child: FittedBox(
          child: CardSprite(
            size: CardSize.normal,
            value: value,
            backSku: widget.backSku,
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(
      builder: (context, box) {
        const sway = 6.0;
        final logo = widget.width * 0.67;
        final card = widget.width * 0.19;
        // 1,43 é a proporção da carta; o resto é a sobra das duas inclinadas
        final need = logo / 4 + card * 1.6 + 4 * sway;
        final k = (box.maxHeight / need).clamp(0.0, 1.0);
        final fanWidth = card * k * 3.2;
        return ClipRect(
          clipBehavior: k < 0.4 ? Clip.hardEdge : Clip.none,
          child: AnimatedBuilder(
            animation: _float,
            builder: (context, child) {
              final t = _float.value * 2 * math.pi;
              return Stack(
                clipBehavior: Clip.none,
                alignment: Alignment.topCenter,
                children: <Widget>[
                  Positioned(
                    top: k * sway * (1 - math.sin(t)),
                    child: LimiarLogo(width: logo * k),
                  ),
                  Positioned(
                    bottom: k * sway * (1 + math.sin(t + 1.9)),
                    child: child!,
                  ),
                ],
              );
            },
            child: ExcludeSemantics(
              child: SizedBox(
                key: const Key('lobby-fan'),
                width: fanWidth,
                height: card * k * 1.6,
                child: Stack(
                  alignment: Alignment.bottomCenter,
                  children: <Widget>[
                    Align(
                      alignment: const Alignment(-0.35, 1),
                      child: _card(2, card * k, -23),
                    ),
                    Align(
                      alignment: const Alignment(0.35, 1),
                      child: _card(5, card * k, 23),
                    ),
                    Padding(
                      padding: EdgeInsets.only(bottom: card * k * 0.17),
                      child: _card(null, card * k, 0),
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

/// `◀ 200 – 1.000 ▶`: a faixa de entrada da sala, sem o nome dela.
class _RangeSelector extends StatelessWidget {
  const _RangeSelector({
    super.key,
    required this.room,
    required this.onPrevious,
    required this.onNext,
  });

  final RoomConfig room;
  final VoidCallback? onPrevious;
  final VoidCallback? onNext;

  Widget _arrow(Key key, String label, VoidCallback? onTap, bool flip) =>
      ClareiraTap(
        key: key,
        label: label,
        onTap: onTap,
        child: Center(
          widthFactor: 1,
          heightFactor: 1,
          child: Transform.flip(
            flipX: flip,
            child: const ClareiraIcon('seta', size: 24),
          ),
        ),
      );

  @override
  Widget build(BuildContext context) {
    final low = fullChips(room.minBuyIn);
    final high = fullChips(room.maxBuyIn);
    return Column(
      mainAxisSize: MainAxisSize.min,
      children: <Widget>[
        ExcludeSemantics(
          child: Text(
            'Entrada em fichas',
            style: LimiarText.body.copyWith(fontSize: 18),
          ),
        ),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 24),
          child: Row(
            children: <Widget>[
              _arrow(
                const Key('lobby-range-previous'),
                'Faixa anterior',
                onPrevious,
                true,
              ),
              Expanded(
                child: Semantics(
                  liveRegion: true,
                  label: 'Entrada de $low a $high fichas',
                  excludeSemantics: true,
                  child: FittedBox(
                    fit: BoxFit.scaleDown,
                    child: DigitText(
                      '$low – $high',
                      style: LimiarText.title.copyWith(
                        fontSize: 22,
                        color: LimiarColors.gold300,
                      ),
                    ),
                  ),
                ),
              ),
              _arrow(
                const Key('lobby-range-next'),
                'Próxima faixa',
                onNext,
                false,
              ),
            ],
          ),
        ),
      ],
    );
  }
}

/// Loja, Recompensas e, com o social ligado, Amigos: na zona do polegar.
class _Footer extends StatelessWidget {
  const _Footer({
    required this.onShop,
    required this.onRewards,
    required this.onFriends,
    required this.showFriends,
  });

  final VoidCallback? onShop;
  final VoidCallback? onRewards;
  final VoidCallback? onFriends;
  final bool showFriends;

  Widget _item(String icon, String label, VoidCallback? onTap) => Expanded(
    child: ClareiraTap(
      label: label,
      onTap: onTap,
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          ClareiraIcon(icon, size: 36),
          const SizedBox(height: 2),
          FittedBox(
            fit: BoxFit.scaleDown,
            child: Text(label, style: LimiarText.body),
          ),
        ],
      ),
    ),
  );

  @override
  Widget build(BuildContext context) {
    final line = LimiarColors.gold700.withAlpha(0xAA);
    return Container(
      margin: const EdgeInsets.fromLTRB(24, 0, 24, 6),
      padding: const EdgeInsets.only(top: 6),
      decoration: BoxDecoration(
        border: Border(top: BorderSide(color: line, width: 2)),
      ),
      child: Row(
        children: <Widget>[
          _item('loja', 'Loja', onShop),
          Container(width: 2, height: 48, color: line),
          _item('bau', 'Recompensas', onRewards),
          if (showFriends) ...<Widget>[
            Container(width: 2, height: 48, color: line),
            _item('amigos', 'Amigos', onFriends),
          ],
        ],
      ),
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
