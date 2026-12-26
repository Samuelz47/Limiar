/// Lembrete de pagamento pendente (P-657, `docs/05` §4.10.6). Na Apple, a compra que espera o
/// responsável ou o banco chega sem número de transação e a loja não a lista: fechado o app, só isto
/// a lembra.
///
/// É só aviso: não credita, não decide nada da compra e não apaga pacote. Guarda o mínimo (conta,
/// produto e hora), e nada disso vai ao servidor.
library;

import 'dart:convert';

/// Prazo do "Pedir para comprar": sem aprovação em 24 h, o pedido tem de ser feito de novo
/// (https://support.apple.com/en-us/105055). Negado, o app não é avisado.
const Duration kPendingReminderLife = Duration(hours: 24);

/// Nota local (no armazenamento protegido) com os lembretes de todas as contas.
const String kPendingPurchasesNote = 'purchase_waiting';

/// Quanto o relógio do aparelho pode ser atrasado sem o lembrete ser dado como inválido.
const Duration _kClockSlack = Duration(minutes: 5);

/// Teto de entradas guardadas; passando dele, saem as mais antigas.
const int _kMaxReminders = 20;

class _Reminder {
  const _Reminder(this.account, this.sku, this.at);

  final String account;
  final String sku;

  /// Epoch ms em que o app recebeu a pendência.
  final int at;

  Map<String, Object> toJson() =>
      <String, Object>{'a': account, 's': sku, 't': at};

  /// `null` se não for uma entrada válida.
  static _Reminder? tryParse(Object? json) {
    if (json is! Map) return null;
    final a = json['a'];
    final s = json['s'];
    final t = json['t'];
    if (a is! String || a.isEmpty || s is! String || s.isEmpty || t is! int) {
      return null;
    }
    return _Reminder(a, s, t);
  }
}

class PendingReminders {
  /// Sem [read] e [write], vale só enquanto o app está aberto. [life] nulo: não vence.
  PendingReminders({
    this.life,
    Future<String?> Function()? read,
    Future<void> Function(String?)? write,
    DateTime Function()? now,
  })  : _read = read,
        _write = write,
        _now = now ?? DateTime.now,
        _loaded = read == null;

  final Duration? life;
  final Future<String?> Function()? _read;
  final Future<void> Function(String?)? _write;
  final DateTime Function() _now;

  final List<_Reminder> _items = <_Reminder>[];

  /// O que está gravado, para só regravar quando mudar.
  String? _stored;
  bool _loaded;
  Future<void> _tail = Future<void>.value();

  /// Produtos com lembrete em dia para [account]. Só vale depois de [ready].
  Set<String> skusOf(String account) => <String>{
        for (final r in _items)
          if (r.account == account && _alive(r)) r.sku,
      };

  /// Terminada a leitura do aparelho (e apagado o que venceu).
  Future<void> ready() => _change(() {});

  Future<void> add(String account, String sku) => _change(() {
        _items.add(_Reminder(account, sku, _now().millisecondsSinceEpoch));
        if (_items.length > _kMaxReminders) _items.removeAt(0);
      });

  /// Uma compra de [sku] de [account] teve resposta definitiva: sai o lembrete mais antigo.
  Future<void> settle(String sku, {required String account}) =>
      _removeOne((r) => r.sku == sku && r.account == account);

  /// A compra de [sku] é de outra conta que não [notAccount].
  Future<void> settleElsewhere(String sku, {required String notAccount}) =>
      _removeOne((r) => r.sku == sku && r.account != notAccount);

  /// Conta excluída: nada dela fica no aparelho.
  Future<void> forgetAccount(String account) =>
      _change(() => _items.removeWhere((r) => r.account == account));

  Future<void> _removeOne(bool Function(_Reminder) matches) => _change(() {
        final i = _items.indexWhere(matches);
        if (i >= 0) _items.removeAt(i);
      });

  bool _alive(_Reminder r) {
    final limit = life;
    if (limit == null) return true;
    final age = _now().millisecondsSinceEpoch - r.at;
    return age < limit.inMilliseconds && age >= -_kClockSlack.inMilliseconds;
  }

  /// Uma mudança por vez, sempre depois da leitura.
  Future<void> _change(void Function() change) => _tail = _tail.then((_) async {
        await _load();
        change();
        _items.removeWhere((r) => !_alive(r));
        await _save();
      }).catchError((Object _) {});

  /// Armazenamento que falha é lido de novo na próxima vez.
  Future<void> _load() async {
    final read = _read;
    if (_loaded || read == null) return;
    final String? raw;
    try {
      raw = await read();
    } on Object {
      return;
    }
    _loaded = true;
    _stored = raw;
    _items.insertAll(0, _decode(raw));
  }

  static List<_Reminder> _decode(String? raw) {
    if (raw == null) return const <_Reminder>[];
    Object? json;
    try {
      json = jsonDecode(raw);
    } on Object {
      return const <_Reminder>[];
    }
    if (json is! List) return const <_Reminder>[];
    return <_Reminder>[
      for (final e in json.take(_kMaxReminders))
        if (_Reminder.tryParse(e) case final r?) r,
    ];
  }

  Future<void> _save() async {
    final write = _write;
    // sem ter lido, gravar apagaria o que está lá
    if (write == null || !_loaded) return;
    final next = _items.isEmpty
        ? null
        : jsonEncode(<Object>[for (final r in _items) r.toJson()]);
    if (next == _stored) return;
    await write(next);
    _stored = next;
  }
}
