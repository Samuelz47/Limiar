/// Popup do "Como jogar" (`docs/05` §4.11.1): uma ideia por página, com `Próximo` / `Entendi`,
/// `Pular` na primeira (`Voltar` nas outras) e o X, que pula de qualquer página. Só explica: não lê
/// estado de jogo nem calcula nada.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../lobby/clareira.dart';
import '../table/widgets/card_widget.dart';
import 'tutorial_pages.dart';

const Duration _turnPage = Duration(milliseconds: 200);

/// Maior fatia da área da página que um print ocupa, e o piso em dp.
const double _printShare = 0.62;
const double _printMinHeight = 200;

/// Altura do popup em tela alta; nas baixas, ocupa o que houver.
const double _popupHeight = 640;

class TutorialScreen extends StatefulWidget {
  const TutorialScreen({
    super.key,
    required this.onClose,
    this.onClick,
    this.canHandleBack,
  });

  /// Concluído (`Entendi`) ou pulado.
  final VoidCallback onClose;

  /// `sfx_ui`.
  final VoidCallback? onClick;

  /// `false` enquanto houver algo por cima: o voltar do sistema não é do tutorial.
  final bool Function()? canHandleBack;

  @override
  State<TutorialScreen> createState() => _TutorialScreenState();
}

class _TutorialScreenState extends State<TutorialScreen> {
  final PageController _pages = PageController();
  int _page = 0;

  @override
  void dispose() {
    _pages.dispose();
    super.dispose();
  }

  bool get _last => _page == kTutorialPages.length - 1;

  void _go(int page) {
    widget.onClick?.call();
    if (MediaQuery.maybeDisableAnimationsOf(context) ?? false) {
      _pages.jumpToPage(page);
    } else {
      unawaited(
        _pages.animateToPage(page, duration: _turnPage, curve: Curves.easeOut),
      );
    }
  }

  void _close() {
    widget.onClick?.call();
    widget.onClose();
  }

  @override
  Widget build(BuildContext context) {
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (didPop || !(widget.canHandleBack?.call() ?? true)) return;
        _page == 0 ? _close() : _go(_page - 1);
      },
      child: ClareiraPopup(
        key: const Key('tutorial'),
        title: 'Como jogar',
        showTitle: false,
        closeKey: const Key('tutorial-close'),
        onClose: _close,
        height: _popupHeight,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            Expanded(
              child: PageView(
                controller: _pages,
                onPageChanged: (p) => setState(() => _page = p),
                children: <Widget>[
                  for (var i = 0; i < kTutorialPages.length; i++)
                    _PageBody(index: i, page: kTutorialPages[i]),
                ],
              ),
            ),
            const SizedBox(height: 8),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 24),
              child: ClareiraButton(
                label: _last ? 'Entendi' : 'Próximo',
                onTap: _last ? _close : () => _go(_page + 1),
              ),
            ),
            const SizedBox(height: 4),
            Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: <Widget>[
                _TextButton(
                  label: _page == 0 ? 'Pular' : 'Voltar',
                  onTap: _page == 0 ? _close : () => _go(_page - 1),
                ),
                Semantics(
                  liveRegion: true,
                  container: true,
                  label: 'Página ${_page + 1} de ${kTutorialPages.length}',
                  excludeSemantics: true,
                  child: DigitText(
                    '${_page + 1} / ${kTutorialPages.length}',
                    key: const Key('tutorial-count'),
                    style: LimiarText.body.copyWith(
                      color: LimiarColors.text300,
                    ),
                  ),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class _TextButton extends StatelessWidget {
  const _TextButton({required this.label, required this.onTap});

  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => ClareiraTap(
    label: label,
    onTap: onTap,
    child: Align(
      alignment: Alignment.centerLeft,
      widthFactor: 1,
      heightFactor: 1,
      child: Text(label, style: LimiarText.body.copyWith(fontSize: 18)),
    ),
  );
}

class _PageBody extends StatefulWidget {
  const _PageBody({required this.index, required this.page});

  final int index;
  final TutorialPage page;

  @override
  State<_PageBody> createState() => _PageBodyState();
}

class _PageBodyState extends State<_PageBody> {
  final ScrollController _scroll = ScrollController();

  @override
  void dispose() {
    _scroll.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final page = widget.page;
    return LayoutBuilder(
      builder: (context, box) {
        final share = box.maxHeight * _printShare;
        final maxPrint = share < _printMinHeight ? _printMinHeight : share;
        // a barra só existe quando a página não cabe: avisa que há mais texto abaixo
        return RawScrollbar(
          controller: _scroll,
          thumbVisibility: true,
          // "Reduzir movimento": a barra aparece sem esmaecer
          fadeDuration: (MediaQuery.maybeDisableAnimationsOf(context) ?? false)
              ? Duration.zero
              : const Duration(milliseconds: 300),
          thickness: 4,
          thumbColor: LimiarColors.graphite400,
          child: SingleChildScrollView(
            key: Key('tutorial-page-${widget.index}'),
            controller: _scroll,
            padding: const EdgeInsets.symmetric(horizontal: 8),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: <Widget>[
                Semantics(
                  header: true,
                  child: Text(
                    page.title,
                    textAlign: TextAlign.center,
                    style: LimiarText.title.copyWith(
                      color: LimiarColors.gold300,
                    ),
                  ),
                ),
                for (final block in page.blocks) ...<Widget>[
                  const SizedBox(height: 8),
                  switch (block) {
                    TutorialText() => DigitText(
                      block.text,
                      style: LimiarText.body,
                    ),
                    TutorialPrint() => _Print(
                      print: block,
                      maxHeight: maxPrint,
                    ),
                    TutorialCards() => _Cards(block),
                    TutorialDeck() => _Deck(block),
                    TutorialHands() => _Hands(block),
                  },
                ],
              ],
            ),
          ),
        );
      },
    );
  }
}

/// Captura de tela do próprio app: inteira, sem passar da largura nem de [maxHeight].
class _Print extends StatelessWidget {
  const _Print({required this.print, required this.maxHeight});

  final TutorialPrint print;
  final double maxHeight;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      image: true,
      label: print.description,
      child: Center(
        child: ConstrainedBox(
          constraints: BoxConstraints(maxHeight: maxHeight),
          child: AspectRatio(
            aspectRatio: print.width / print.height,
            child: Image.asset(
              print.asset,
              fit: BoxFit.contain,
              // captura, não sprite (`docs/05` §4.11.3): reduzir sem filtro perderia linhas
              filterQuality: FilterQuality.medium,
              excludeFromSemantics: true,
              gaplessPlayback: true,
            ),
          ),
        ),
      ),
    );
  }
}

/// Cartas de exemplo, paradas, com a conta escrita embaixo.
class _Cards extends StatelessWidget {
  const _Cards(this.cards);

  final TutorialCards cards;

  @override
  Widget build(BuildContext context) {
    final gap = PixelGrid.of(context).toDp(Spacing.s2);
    return Column(
      children: <Widget>[
        FittedBox(
          fit: BoxFit.scaleDown,
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: <Widget>[
              for (var i = 0; i < cards.values.length; i++) ...<Widget>[
                if (i > 0) SizedBox(width: gap),
                CardWidget(value: cards.values[i]),
              ],
            ],
          ),
        ),
        const SizedBox(height: 8),
        DigitText(
          cards.caption,
          style: LimiarText.body.copyWith(color: LimiarColors.gold300),
        ),
      ],
    );
  }
}

/// Os 8 valores do baralho em duas fileiras, cada um com a quantidade.
class _Deck extends StatelessWidget {
  const _Deck(this.deck);

  final TutorialDeck deck;

  @override
  Widget build(BuildContext context) {
    final gap = PixelGrid.of(context).toDp(Spacing.s2);
    Widget card((int, int) entry) {
      final (value, copies) = entry;
      final name = CardSprites.valueText(value);
      return Semantics(
        container: true,
        label: 'Carta $name: $copies no baralho',
        excludeSemantics: true,
        child: Padding(
          padding: EdgeInsets.symmetric(horizontal: gap / 2),
          child: Column(
            children: <Widget>[
              CardWidget(value: value),
              DigitText('×$copies', style: LimiarText.body),
            ],
          ),
        ),
      );
    }

    return FittedBox(
      fit: BoxFit.scaleDown,
      child: Column(
        children: <Widget>[
          for (var row = 0; row < deck.cards.length; row += 4) ...<Widget>[
            if (row > 0) SizedBox(height: gap),
            Row(
              mainAxisSize: MainAxisSize.min,
              children: <Widget>[
                for (final entry in deck.cards.skip(row).take(4)) card(entry),
              ],
            ),
          ],
        ],
      ),
    );
  }
}

/// Uma linha por mão: nome, cartas e a soma escrita.
class _Hands extends StatelessWidget {
  const _Hands(this.hands);

  final TutorialHands hands;

  /// Altura de cada linha, para as duas mãos caberem em 360×640.
  static const double _rowHeight = 60;

  @override
  Widget build(BuildContext context) {
    final gap = PixelGrid.of(context).toDp(Spacing.s1);
    return Column(
      children: <Widget>[
        for (final hand in hands.hands)
          Semantics(
            container: true,
            label:
                '${hand.name}: cartas ${hand.values.join(', ')}; '
                'soma ${hand.total}',
            excludeSemantics: true,
            child: Padding(
              padding: EdgeInsets.only(bottom: gap),
              child: Row(
                children: <Widget>[
                  Expanded(
                    child: Text(
                      hand.name,
                      textAlign: TextAlign.right,
                      style: LimiarText.body,
                    ),
                  ),
                  SizedBox(width: gap * 2),
                  SizedBox(
                    height: _rowHeight,
                    child: FittedBox(
                      child: Row(
                        children: <Widget>[
                          for (
                            var i = 0;
                            i < hand.values.length;
                            i++
                          ) ...<Widget>[
                            if (i > 0) SizedBox(width: gap),
                            CardWidget(value: hand.values[i]),
                          ],
                        ],
                      ),
                    ),
                  ),
                  SizedBox(width: gap * 2),
                  Expanded(
                    child: DigitText(
                      '= ${hand.total}',
                      style: LimiarText.title.copyWith(
                        color: LimiarColors.gold300,
                      ),
                      align: TextAlign.left,
                    ),
                  ),
                ],
              ),
            ),
          ),
      ],
    );
  }
}
