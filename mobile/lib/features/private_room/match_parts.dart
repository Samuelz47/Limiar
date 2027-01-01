/// Peças da partida entre amigos (S1-T7): confirmar a entrada, esperar as confirmações, fim da
/// partida e aviso de encerramento. Só desenho: valores, prazo e motivo chegam prontos, e a
/// moldura da tela (cenário, barra, rolagem e voltar do sistema) é de quem as usa.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../friends/friends_parts.dart';
import '../lobby/clareira.dart';
import '../shop/chips_texts.dart' show fullChips;
import '../shop/clareira_kit.dart';
import 'match_texts.dart';

/// Ação de um botão. O `Future` dura o pedido inteiro: até ele terminar, nenhum botão da peça
/// aceita outro toque. Falha é de quem chama.
typedef MatchAction = Future<void> Function();

/// Confirmação da entrada: as fichas só saem com este toque.
class MatchEntryConfirm extends StatelessWidget {
  const MatchEntryConfirm({
    super.key,
    required this.buyIn,
    required this.balance,
    required this.players,
    required this.withBots,
    required this.onConfirm,
    required this.onDecline,
    this.deadline,
    this.sending = false,
  });

  final int buyIn;

  /// Último saldo que o servidor devolveu; `null` enquanto não houver.
  final int? balance;

  /// Quem joga, já em texto.
  final String players;

  /// Prazo já em texto; `null` antes de a rodada existir (o anfitrião vai abri-la).
  final String? deadline;
  final bool withBots;
  final MatchAction onConfirm;
  final MatchAction onDecline;

  /// Há um pedido em andamento, mesmo que não tenha nascido num toque desta peça.
  final bool sending;

  @override
  Widget build(BuildContext context) => _Once(
    sending: sending,
    builder: (busy, once) => _column([
      _panel([
        _text('${chipsText(buyIn)} saem do seu saldo', big: true),
        _text(
          balance == null
              ? 'Consultando seu saldo...'
              : 'Seu saldo: ${chipsText(balance!)}',
        ),
        _text('Quem joga: $players'),
        if (withBots) _text(kMatchBotsNotice),
        if (deadline != null) _text(deadline!),
      ]),
      StoneButton(
        label: busy ? 'Enviando...' : 'Entrar com ${fullChips(buyIn)}',
        kind: StoneKind.hero,
        onTap: once(onConfirm),
      ),
      StoneButton(label: 'Agora não', onTap: once(onDecline)),
    ]),
  );
}

/// Uma pessoa na espera pelas confirmações.
class MatchPerson {
  const MatchPerson({
    required this.name,
    required this.confirmed,
    this.avatarSku,
    this.isYou = false,
  });

  final String name;
  final bool confirmed;
  final String? avatarSku;
  final bool isYou;
}

/// Espera pelas confirmações: quem já confirmou e até quando.
class MatchConfirmationsWait extends StatelessWidget {
  const MatchConfirmationsWait({
    super.key,
    required this.people,
    required this.deadline,
    required this.onCancel,
    this.sending = false,
  });

  final List<MatchPerson> people;

  /// Prazo já em texto, calculado por quem chama com o relógio do servidor.
  final String deadline;

  /// Encerra a rodada para todos. `null`: todos confirmaram e a partida está começando.
  final MatchAction? onCancel;
  final bool sending;

  @override
  Widget build(BuildContext context) => _Once(
    sending: sending,
    builder: (busy, once) => _column([
      _panel([
        _text(
          onCancel == null
              ? 'Começando a partida...'
              : 'Esperando as confirmações',
          big: true,
        ),
        // Sem região viva: o prazo muda a cada segundo e o leitor de tela não pararia.
        if (onCancel != null) ...[
          _text(deadline),
          _text('Nenhuma ficha saiu do seu saldo ainda.'),
        ],
      ]),
      _panel([
        for (final p in people)
          PersonRow(
            name: p.name,
            avatarSku: p.avatarSku,
            detail:
                '${p.isYou ? 'Você · ' : ''}'
                '${p.confirmed ? 'Confirmou' : 'Aguardando'}',
            trailing: p.confirmed ? const _Check() : null,
          ),
      ]),
      if (onCancel != null)
        StoneButton(
          label: busy ? 'Enviando...' : 'Cancelar para todos',
          onTap: once(onCancel!),
        ),
    ]),
  );
}

/// Fim da partida, por cima da sala: o motivo e o que voltou ao saldo. Ocupa a tela inteira: vai
/// num `Stack`, como os outros popups.
class MatchEndedNotice extends StatelessWidget {
  const MatchEndedNotice({
    super.key,
    required this.reason,
    required this.onClose,
    this.returned,
  });

  final String reason;

  /// Fichas devolvidas ao saldo, do servidor; `null` para quem já tinha saído da mesa.
  final int? returned;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) => ClareiraPopup(
    title: 'Fim da partida',
    onClose: onClose,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      spacing: 12,
      children: [
        Semantics(liveRegion: true, child: _text(reason)),
        if (returned != null) ...[
          const Center(child: PixelImage(Clareira.coin, width: 48, height: 48)),
          _text(returnedText(returned!)),
        ],
        StoneButton(label: 'Entendi', kind: StoneKind.primary, onTap: onClose),
      ],
    ),
  );
}

/// Trava os botões de uma peça enquanto a ação tocada não termina. Vale já no mesmo quadro, antes
/// de quem chama redesenhar com `sending`.
class _Once extends StatefulWidget {
  const _Once({required this.sending, required this.builder});

  final bool sending;
  final Widget Function(
    bool busy,
    VoidCallback? Function(MatchAction action) once,
  )
  builder;

  @override
  State<_Once> createState() => _OnceState();
}

class _OnceState extends State<_Once> {
  bool _running = false;

  Future<void> _run(MatchAction action) async {
    if (_running || widget.sending) return;
    setState(() => _running = true);
    try {
      await action();
    } finally {
      if (mounted) setState(() => _running = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final busy = _running || widget.sending;
    return widget.builder(
      busy,
      (action) => busy ? null : () => unawaited(_run(action)),
    );
  }
}

Widget _column(List<Widget> children) => Column(
  crossAxisAlignment: CrossAxisAlignment.stretch,
  mainAxisSize: MainAxisSize.min,
  spacing: 10,
  children: children,
);

Widget _panel(List<Widget> children) => ClareiraFrame(
  padding: const EdgeInsets.all(12),
  child: Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    spacing: 8,
    children: children,
  ),
);

Widget _text(String value, {bool big = false}) => DigitText(
  value,
  style: LimiarText.body.copyWith(
    fontSize: big ? 22 : null,
    color: big ? Clareira.gold : Clareira.cream,
  ),
);

/// Marca de confirmado em pixels; o texto da linha já diz o mesmo.
class _Check extends StatelessWidget {
  const _Check();

  @override
  Widget build(BuildContext context) =>
      const CustomPaint(size: Size(21, 15), painter: _CheckPainter());
}

class _CheckPainter extends CustomPainter {
  const _CheckPainter();

  static const _rows = [2, 3, 4, 3, 2, 1, 0];

  @override
  void paint(Canvas canvas, Size size) {
    final unit = size.width / _rows.length;
    final paint = Paint()
      ..isAntiAlias = false
      ..color = Clareira.gold;
    for (var x = 0; x < _rows.length; x++) {
      canvas.drawRect(
        Rect.fromLTWH(x * unit, _rows[x] * unit, unit, unit),
        paint,
      );
    }
  }

  @override
  bool shouldRepaint(_CheckPainter old) => false;
}
