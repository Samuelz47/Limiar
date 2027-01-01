/// Peças da partida entre amigos (S1-T7): confirmar a entrada, esperar as confirmações, fim da
/// partida e aviso de encerramento. Só desenho: valores, prazo, motivo e erro chegam prontos, e a
/// moldura da tela (cenário, barra, rolagem e voltar do sistema) é de quem as usa.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../friends/friends_parts.dart';
import '../lobby/clareira.dart';
import '../shop/chips_texts.dart';
import '../shop/clareira_kit.dart';

/// Mesmo texto da sala de espera (`private_room.dart`).
const String kMatchBotsNotice =
    'A mesa será completada com bots, que usam apelidos comuns como os dos jogadores.';

String _chips(int n) => n == 1 ? '1 ficha' : '${fullChips(n)} fichas';

/// Ação de um botão. O `Future` dura o pedido inteiro: até ele terminar, nenhum botão da peça
/// aceita outro toque. Falha é de quem chama, que devolve o texto em `error`.
typedef MatchAction = Future<void> Function();

/// Confirmação da entrada: as fichas só saem com este toque.
class MatchEntryConfirm extends StatelessWidget {
  const MatchEntryConfirm({
    super.key,
    required this.buyIn,
    required this.balance,
    required this.withBots,
    required this.onConfirm,
    required this.onDecline,
    this.sending = false,
    this.error,
  });

  final int buyIn;

  /// Saldo atual, do servidor.
  final int balance;
  final bool withBots;
  final MatchAction onConfirm;
  final MatchAction onDecline;

  /// Há um pedido em andamento, mesmo que não tenha nascido num toque desta peça.
  final bool sending;
  final String? error;

  @override
  Widget build(BuildContext context) => _Once(
    sending: sending,
    builder: (busy, once) => _column([
      _panel([
        _text('${_chips(buyIn)} saem do seu saldo', big: true),
        _text('Seu saldo: ${_chips(balance)}'),
        if (withBots) _text(kMatchBotsNotice),
      ]),
      if (error != null) _live(error!),
      StoneButton(
        label: busy ? 'Enviando...' : 'Confirmar entrada',
        kind: StoneKind.hero,
        onTap: once(onConfirm),
      ),
      StoneButton(label: 'Desistir', onTap: once(onDecline)),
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
    this.error,
  });

  final List<MatchPerson> people;

  /// Prazo já em texto, calculado por quem chama com o relógio do servidor.
  final String deadline;
  final MatchAction onCancel;
  final bool sending;
  final String? error;

  @override
  Widget build(BuildContext context) => _Once(
    sending: sending,
    builder: (busy, once) => _column([
      _panel([
        _text('Esperando as confirmações', big: true),
        // Sem região viva: o prazo muda a cada segundo e o leitor de tela não pararia.
        _text(deadline),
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
      if (error != null) _live(error!),
      StoneButton(
        label: busy ? 'Enviando...' : 'Cancelar',
        onTap: once(onCancel),
      ),
    ]),
  );
}

/// Fim da partida: só o que voltou ao saldo e para onde ir.
class MatchEnded extends StatelessWidget {
  const MatchEnded({
    super.key,
    required this.returned,
    required this.onLobby,
    this.onRoom,
    this.sending = false,
    this.error,
  });

  /// Fichas devolvidas ao saldo, do servidor.
  final int returned;

  /// `null`: a sala não existe mais, e só o lobby aparece.
  final MatchAction? onRoom;
  final MatchAction onLobby;
  final bool sending;
  final String? error;

  @override
  Widget build(BuildContext context) => _Once(
    sending: sending,
    builder: (busy, once) => _column([
      _panel([
        Semantics(header: true, child: _text('Fim da partida', big: true)),
        const Center(child: PixelImage(Clareira.coin, width: 48, height: 48)),
        Semantics(
          liveRegion: true,
          child: _text(
            '${_chips(returned)} ${returned == 1 ? 'voltou' : 'voltaram'} '
            'ao seu saldo',
          ),
        ),
      ]),
      if (error != null) _live(error!),
      if (onRoom != null)
        StoneButton(
          label: 'Voltar para a sala',
          kind: StoneKind.hero,
          onTap: once(onRoom!),
        ),
      StoneButton(
        label: 'Ir para o lobby',
        kind: onRoom == null ? StoneKind.hero : StoneKind.plain,
        onTap: once(onLobby),
      ),
    ]),
  );
}

/// Aviso por cima da tela, quando a partida acaba sem ser pelo jogo. Ocupa a tela inteira: vai
/// num `Stack`, como os outros popups.
class MatchClosedNotice extends StatelessWidget {
  const MatchClosedNotice({
    super.key,
    required this.reason,
    required this.onClose,
  });

  /// Motivo já em texto (manutenção, falta de gente).
  final String reason;
  final VoidCallback onClose;

  static const String title = 'A partida acabou e suas fichas voltaram';

  @override
  Widget build(BuildContext context) => ClareiraPopup(
    title: title,
    onClose: onClose,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      spacing: 12,
      children: [
        Semantics(liveRegion: true, child: _text(reason)),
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

Widget _live(String value) =>
    _panel([Semantics(liveRegion: true, child: _text(value))]);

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
