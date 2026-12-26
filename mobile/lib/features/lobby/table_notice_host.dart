/// Painel do aviso de mesa (`docs/05` §4.3): véu que engole o toque e um único botão, `ENTENDI`.
/// Fica por cima da mesa ou do lobby; o voltar do sistema só o fecha.
library;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/tokens.dart';
import '../../app/theme/typography.dart';
import '../../core/pixel/pixel.dart';
import '../table/widgets/action_bar.dart';
import 'table_notices.dart';

/// Chaves, para os testes.
abstract final class TableNoticeKeys {
  static const Key panel = Key('table-notice');
  static const Key ok = Key('table-notice-ok');
}

/// Título e texto de cada aviso.
({String title, String body}) tableNoticeText(TableNotice notice) =>
    switch (notice) {
      TableNotice.suspended => (
        title: 'A MESA VAI ENCERRAR',
        body:
            'Houve uma falha no servidor. A mão em andamento não conta. '
            'Você recebe o último valor gravado, que pode ser diferente '
            'do que aparece na mesa.',
      ),
      TableNotice.draining => (
        title: 'MANUTENÇÃO',
        body:
            'A mesa encerra no fim desta mão e suas fichas voltam para a '
            'carteira.',
      ),
    };

class TableNoticeHost extends StatelessWidget {
  const TableNoticeHost({super.key, required this.notices});

  final TableNotices notices;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: notices,
      builder: (context, _) {
        final notice = notices.current;
        if (notice == null) return const SizedBox.shrink();
        return PopScope(
          canPop: false,
          onPopInvokedWithResult: (didPop, _) {
            if (!didPop) notices.dismiss();
          },
          child: _panel(context, tableNoticeText(notice)),
        );
      },
    );
  }

  Widget _panel(BuildContext context, ({String title, String body}) text) {
    final grid = PixelGrid.of(context);
    return Stack(
      children: <Widget>[
        const Positioned.fill(
          child: AbsorbPointer(child: ColoredBox(color: Color(0xB3000000))),
        ),
        Positioned.fill(
          child: SafeArea(
            child: Center(
              child: SingleChildScrollView(
                padding: EdgeInsets.all(grid.toDp(Spacing.s4)),
                child: ConstrainedBox(
                  constraints: const BoxConstraints(
                    maxWidth: kMaxContentWidthDp,
                  ),
                  child: Semantics(
                    container: true,
                    explicitChildNodes: true,
                    liveRegion: true,
                    label: text.title,
                    child: PixelPanel(
                      key: TableNoticeKeys.panel,
                      style: PixelPanelStyle.sheet,
                      paddingAp: Spacing.s2,
                      child: Column(
                        mainAxisSize: MainAxisSize.min,
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: <Widget>[
                          Text(
                            text.title,
                            textAlign: TextAlign.center,
                            style: LimiarText.title.copyWith(
                              color: LimiarColors.text100,
                            ),
                          ),
                          SizedBox(height: grid.toDp(Spacing.s2)),
                          Text(
                            text.body,
                            textAlign: TextAlign.center,
                            style: LimiarText.body.copyWith(
                              color: LimiarColors.text300,
                            ),
                          ),
                          SizedBox(height: grid.toDp(Spacing.s3)),
                          ActionButton(
                            key: TableNoticeKeys.ok,
                            label: 'ENTENDI',
                            style: PixelPanelStyle.primary,
                            onTap: notices.dismiss,
                          ),
                        ],
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ],
    );
  }
}
