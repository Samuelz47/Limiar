/// Aba Fichas da Loja (M4-T40, `docs/05` §4.10): avisos, textos obrigatórios de `02` §8.8 e só
/// então os pacotes, com o preço que a loja devolveu.
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/purchases/purchase_api.dart';
import '../../core/purchases/purchase_coordinator.dart';
import 'chips_controller.dart';
import 'chips_texts.dart';
import 'clareira_kit.dart';
import 'coin_pile.dart';
import 'seller_info.dart';

class ChipsView extends StatefulWidget {
  const ChipsView({super.key, required this.controller, this.topSpace = 0});

  final ChipsController controller;

  /// Cenário livre acima do primeiro painel; some ao rolar.
  final double topSpace;

  @override
  State<ChipsView> createState() => _ChipsViewState();
}

class _ChipsViewState extends State<ChipsView> {
  @override
  void initState() {
    super.initState();
    unawaited(widget.controller.load());
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: widget.controller,
    builder: (context, _) => _body(widget.controller),
  );

  Widget _body(ChipsController c) {
    if (c.phase != ChipsPhase.ready) {
      final failed = c.phase == ChipsPhase.failed;
      return SingleChildScrollView(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            SizedBox(height: widget.topSpace + 16),
            Text(
              failed ? kChipsNetwork : kChipsLoading,
              key: const Key('chips-placeholder'),
              textAlign: TextAlign.center,
              style: LimiarText.body,
            ),
            if (failed) ...<Widget>[
              const SizedBox(height: 12),
              StoneButton(
                key: const Key('chips-retry'),
                label: 'Tentar de novo',
                onTap: () => unawaited(c.load()),
              ),
            ],
          ],
        ),
      );
    }
    final packs = c.offers?.packs ?? const <ChipPack>[];
    return SingleChildScrollView(
      key: const Key('chips-scroll'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          SizedBox(height: widget.topSpace),
          ..._banners(c),
          ..._terms(c),
          if (!c.hidesPacks)
            for (final (i, p) in packs.indexed) ...<Widget>[
              const SizedBox(height: 8),
              _Pack(pack: p, controller: c, index: i),
            ],
          const SizedBox(height: 12),
        ],
      ),
    );
  }

  /// Estado do que está em andamento, o impedimento e o último desfecho, sem repetir texto.
  List<Widget> _banners(ChipsController c) {
    final co = c.coordinator;
    final shown = <String>{};
    final out = <Widget>[];

    void add(
      String id,
      List<String> lines, {
      PixelPanelStyle style = Clareira.panel,
      Widget? action,
    }) {
      final fresh = lines.where((l) => !shown.contains(l)).toList();
      if (fresh.isEmpty) return;
      shown.addAll(lines);
      out
        ..add(_Banner(id: id, lines: fresh, style: style, action: action))
        ..add(const SizedBox(height: 8));
    }

    if (co.hasSending) add('sending', const <String>[kSendingNotice]);
    if (co.hasConfirming) {
      add(
        'confirming',
        <String>[kConfirmingNotice, if (co.needsSupport) kConfirmingSupport],
        action: StoneButton(
          key: const Key('chips-confirm-now'),
          label: 'Conferir agora',
          onTap: () => unawaited(c.confirmNow()),
        ),
      );
    }
    final reminded = co.hasPendingReminder;
    if (reminded || co.hasPending || (c.offers?.pending.isNotEmpty ?? false)) {
      add('pending', <String>[
        kPendingNotice,
        if (reminded) kPendingReminderNotice,
      ]);
    }
    final states = <SkuState>{
      for (final p in c.offers?.packs ?? const <ChipPack>[]) co.stateOf(p.sku),
    };
    // não depende dos pacotes: a venda pode estar desligada
    if (co.hasRejected) {
      add(
        'rejected',
        <String>[rejectedNotice(c.store)],
        style: PixelPanelStyle.danger,
        action: co.canAcknowledgeRejected
            ? StoneButton(
                key: const Key('chips-ack-rejected'),
                label: 'Entendi',
                onTap: () => unawaited(co.acknowledgeRejected()),
              )
            : null,
      );
    }
    if (states.contains(SkuState.foreign)) {
      add('foreign', const <String>[kOtherAccountNotice]);
    }

    final block = c.block;
    if (block != ChipsBlock.none) {
      final Widget? action = switch (block) {
        ChipsBlock.age => StoneButton(
          key: const Key('chips-recheck-age'),
          label: c.checkingAge ? 'Conferindo...' : 'Conferir de novo',
          onTap: c.checkingAge ? null : () => unawaited(c.recheckAge()),
        ),
        ChipsBlock.noStore || ChipsBlock.seated => StoneButton(
          key: const Key('chips-retry'),
          label: 'Tentar de novo',
          onTap: () => unawaited(c.load()),
        ),
        _ => null,
      };
      add(
        'block',
        <String>[
          ...c.blockLines(),
          if (block == ChipsBlock.age && c.checkingAge) kAgeChecking,
        ],
        style: PixelPanelStyle.danger,
        action: action,
      );
    }

    final notice = c.notice;
    if (notice != null) {
      final good =
          notice.kind == PurchaseNoticeKind.credited ||
          notice.kind == PurchaseNoticeKind.alreadyCredited;
      add('notice', <String>[
        noticeText(notice, c.store),
      ], style: good ? PixelPanelStyle.positive : Clareira.panel);
    }
    return out;
  }

  /// Vêm antes dos botões de compra (`02` §8.8).
  List<Widget> _terms(ChipsController c) {
    return <Widget>[
      PixelPanel(
        key: const Key('chips-terms'),
        style: Clareira.panel,
        paddingAp: Spacing.s3,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            Text(kVirtualNotice, style: LimiarText.body),
            const SizedBox(height: 4),
            Text(kAdultNotice, style: LimiarText.body),
            if (c.isGuest) ...<Widget>[
              const SizedBox(height: 8),
              Text(
                guestNotice(c.store),
                key: const Key('chips-guest'),
                style: LimiarText.body.copyWith(color: LimiarColors.gold300),
              ),
            ],
            const SizedBox(height: 8),
            Text(kRefundNotice, style: LimiarText.caption),
            const SizedBox(height: 4),
            Text(refundStoreNotice(c.store), style: LimiarText.caption),
            const SizedBox(height: 8),
            _TermsButton(controller: c),
            const SizedBox(height: 8),
            const _CopyLine(
              id: 'support',
              label: 'Suporte',
              value: kSupportEmail,
            ),
            const SizedBox(height: 8),
            Text('Vendedor: $kSellerName', style: LimiarText.caption),
          ],
        ),
      ),
    ];
  }
}

class _Pack extends StatelessWidget {
  const _Pack({
    required this.pack,
    required this.controller,
    required this.index,
  });

  final ChipPack pack;
  final int index;
  final ChipsController controller;

  @override
  Widget build(BuildContext context) {
    final price = controller.priceOf(pack.sku);
    final state = controller.coordinator.stateOf(pack.sku);
    final launching = controller.coordinator.launchingSku;
    final canBuy =
        controller.block == ChipsBlock.none &&
        price != null &&
        state == SkuState.none &&
        launching == null;
    final String? status = switch (state) {
      SkuState.none =>
        price == null && controller.block != ChipsBlock.noStore
            ? kChipsUnavailableInStore
            : null,
      SkuState.sending => 'Conferindo...',
      SkuState.confirming => 'Em conferência',
      SkuState.pending => 'Pagamento pendente',
      SkuState.rejected || SkuState.foreign => 'Indisponível por enquanto',
    };
    final quantity = '${fullChips(pack.chips)} fichas';
    return PixelPanel(
      key: Key('chips-pack-${pack.sku}'),
      style: Clareira.panel,
      paddingAp: Spacing.s3,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Row(
            children: <Widget>[
              CoinPile(index, width: 56),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  quantity,
                  style: LimiarText.digitsIn(LimiarText.body)
                      .copyWith(color: Clareira.cream),
                ),
              ),
              if (price != null) ...<Widget>[
                const SizedBox(width: 8),
                Flexible(
                  child: Text(
                    price,
                    key: Key('chips-price-${pack.sku}'),
                    textAlign: TextAlign.right,
                    style: LimiarText.digitsIn(LimiarText.body)
                        .copyWith(color: Clareira.title),
                  ),
                ),
              ],
            ],
          ),
          if (status != null) ...<Widget>[
            const SizedBox(height: 4),
            Text(status, style: LimiarText.caption),
          ],
          const SizedBox(height: 8),
          Semantics(
            container: true,
            label: price == null ? quantity : '$quantity por $price',
            child: StoneButton(
              key: Key('chips-buy-${pack.sku}'),
              label: launching == pack.sku ? 'Abrindo...' : 'Comprar',
              kind: StoneKind.primary,
              onTap: canBuy ? () => unawaited(controller.buy(pack.sku)) : null,
            ),
          ),
        ],
      ),
    );
  }
}

/// Abre os Termos, com os dados do vendedor, no navegador (D-265). Se o aparelho não abrir, o
/// endereço aparece para copiar.
class _TermsButton extends StatefulWidget {
  const _TermsButton({required this.controller});

  final ChipsController controller;

  @override
  State<_TermsButton> createState() => _TermsButtonState();
}

class _TermsButtonState extends State<_TermsButton> {
  bool _failed = false;

  Future<void> _open() async {
    final opened = await widget.controller.openTerms();
    if (mounted) setState(() => _failed = !opened);
  }

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: <Widget>[
      StoneButton(
        key: const Key('chips-terms-open'),
        label: kTermsButton,
        onTap: () => unawaited(_open()),
      ),
      if (_failed) ...<Widget>[
        const SizedBox(height: 8),
        Semantics(
          liveRegion: true,
          child: Text(kTermsOpenFailed, style: LimiarText.caption),
        ),
        const _CopyLine(id: 'terms', label: 'Termos', value: kTermsUrl),
      ],
    ],
  );
}

/// Endereço por extenso, para ler e copiar.
class _CopyLine extends StatefulWidget {
  const _CopyLine({required this.id, required this.label, required this.value});

  final String id;
  final String label;
  final String value;

  @override
  State<_CopyLine> createState() => _CopyLineState();
}

class _CopyLineState extends State<_CopyLine> {
  bool _copied = false;

  Future<void> _copy() async {
    await Clipboard.setData(ClipboardData(text: widget.value));
    if (mounted) setState(() => _copied = true);
  }

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: <Widget>[
      Text('${widget.label}: ${widget.value}', style: LimiarText.caption),
      const SizedBox(height: 4),
      StoneButton(
        key: Key('chips-copy-${widget.id}'),
        label: _copied ? 'Copiado' : 'Copiar ${widget.label.toLowerCase()}',
        onTap: () => unawaited(_copy()),
      ),
    ],
  );
}

class _Banner extends StatelessWidget {
  const _Banner({
    required this.id,
    required this.lines,
    required this.style,
    this.action,
  });

  final String id;
  final List<String> lines;
  final PixelPanelStyle style;
  final Widget? action;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: PixelPanel(
      key: Key('chips-banner-$id'),
      style: style,
      paddingAp: Spacing.s3,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          for (final line in lines)
            Text(line, style: LimiarText.body.copyWith(color: style.onFill)),
          if (action != null) ...<Widget>[const SizedBox(height: 8), action!],
        ],
      ),
    ),
  );
}
