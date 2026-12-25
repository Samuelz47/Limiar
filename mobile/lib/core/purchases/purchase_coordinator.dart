/// Leva cada compra da loja até o servidor e só a finaliza quando ele manda (`docs/05` §4.10,
/// `docs/02` §8.5). Vive no app inteiro: uma compra pendente pode cair com a Loja fechada.
///
/// O app não calcula nada daqui: quantidade, permissão e saldo vêm do servidor. Recibo, token e
/// número de transação nunca vão para log.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import 'billing_gateway.dart';
import 'purchase_age_gate.dart';
import 'purchase_api.dart';

/// Esperas entre tentativas enquanto houver compra em conferência (`05` §4.10.5).
const List<Duration> kPurchaseRetries = <Duration>[
  Duration(seconds: 5),
  Duration(seconds: 15),
  Duration(seconds: 60),
  Duration(minutes: 5),
];

/// Depois de o app voltar ao primeiro plano, quanto esperar o desfecho da loja antes de liberar os
/// botões.
const Duration kBillingSheetGrace = Duration(seconds: 3);

/// Em que pé está um pacote.
enum SkuState {
  none,

  /// Recibo a caminho do servidor.
  sending,

  /// Sem resposta definitiva: o app confere de novo.
  confirming,

  /// Pagamento pendente.
  pending,

  /// O servidor não entregou e a loja ainda segura o pacote (P-620).
  rejected,

  /// Compra de outra conta que a loja ainda segura.
  foreign,
}

/// Desfecho a mostrar uma vez.
enum PurchaseNoticeKind {
  credited,
  alreadyCredited,
  pending,
  canceled,
  failed,
  refunded,
  otherAccount,
  rejected,
  ageRequired,
  seated,
  refused,
  network,
}

class PurchaseNotice {
  const PurchaseNotice(
    this.kind, {
    this.chips,
    this.debtPaid = 0,
    this.code,
    this.message,
    this.chipDebt,
    this.nextAvailableAt,
  });

  final PurchaseNoticeKind kind;
  final int? chips;
  final int debtPaid;

  /// Só em [PurchaseNoticeKind.refused].
  final String? code;
  final String? message;
  final int? chipDebt;
  final int? nextAvailableAt;
}

/// Compra entregue agora (ou já entregue) a [accountId], com o saldo que o servidor devolveu.
class PurchaseDelivery {
  const PurchaseDelivery({
    required this.accountId,
    required this.balance,
    required this.chips,
    required this.debtPaid,
    required this.isNew,
  });

  final String accountId;
  final int? balance;
  final int? chips;
  final int debtPaid;

  /// `credited` (creditada agora), não `already_credited`.
  final bool isNew;
}

class _Mark {
  _Mark(this.sku, this.state);

  final String sku;
  SkuState state;
}

class PurchaseCoordinator extends ChangeNotifier {
  PurchaseCoordinator({
    required PurchaseApi api,
    required this.store,
    required BillingGateway Function() billing,
    required String? Function() accountId,
    Listenable? session,
    PurchaseAgeGate ageGate = const ClosedPurchaseAgeGate(),
    List<Duration> retries = kPurchaseRetries,
  })  : _api = api,
        _createBilling = billing,
        _accountId = accountId,
        _session = session,
        _retries = retries,
        _ageGate = ageGate {
    _lastAccount = accountId();
    _session?.addListener(_onSession);
    _listenToGate();
  }

  final PurchaseApi _api;
  final PurchaseStoreKind store;
  final BillingGateway Function() _createBilling;
  final String? Function() _accountId;
  final Listenable? _session;
  final List<Duration> _retries;

  PurchaseAgeGate _ageGate;
  BillingGateway? _billing;
  StreamSubscription<List<StoreTransaction>>? _events;

  /// Sentado, na fila ou entrando: quem sabe é o lobby.
  bool Function() atTable = () => false;

  final StreamController<PurchaseDelivery> _deliveries =
      StreamController<PurchaseDelivery>.broadcast(sync: true);

  /// Chave: o recibo, ou o produto quando a loja não dá recibo (pendente na Apple).
  final Map<String, _Mark> _marks = <String, _Mark>{};

  /// Recusadas nesta abertura do app: não voltam ao servidor até a próxima.
  final Set<String> _rejected = <String>{};

  /// Servidor mandou finalizar e a loja não deixou: tenta de novo, sem perguntar ao servidor.
  final Set<String> _unfinished = <String>{};

  final Set<String> _queued = <String>{};
  Future<void> _queue = Future<void>.value();
  Future<void>? _recovering;

  String? _lastAccount;
  String? _launching;
  bool _sheetOpen = false;
  PurchaseNotice? _notice;
  int _attached = 0;
  int _retry = 0;
  Timer? _retryTimer;
  Timer? _graceTimer;
  bool _disposed = false;

  /// A cobrança. Criada no primeiro uso: registrar a plataforma já conversa com a loja.
  BillingGateway get billing {
    final current = _billing;
    if (current != null) return current;
    final created = _billing = _createBilling();
    _events = created.transactions.listen(
      (list) {
        for (final t in list) {
          unawaited(_enqueue(t, fromStream: true));
        }
      },
      onError: (Object _) => _scheduleRetry(),
    );
    return created;
  }

  PurchaseAgeGate get ageGate => _ageGate;

  set ageGate(PurchaseAgeGate gate) {
    _unlistenGate();
    _ageGate = gate;
    _listenToGate();
    _notify();
  }

  Stream<PurchaseDelivery> get deliveries => _deliveries.stream;

  /// Pacote com cobrança em andamento; bloqueia os demais (sem toque duplo).
  String? get launchingSku => _launching;

  PurchaseNotice? get notice => _notice;

  void clearNotice() {
    if (_notice == null) return;
    _notice = null;
    _notify();
  }

  SkuState stateOf(String sku) {
    var found = SkuState.none;
    for (final m in _marks.values) {
      if (m.sku != sku) continue;
      if (_priority(m.state) > _priority(found)) found = m.state;
    }
    return found;
  }

  static int _priority(SkuState s) => switch (s) {
        SkuState.none => 0,
        SkuState.foreign => 1,
        SkuState.rejected => 2,
        SkuState.pending => 3,
        SkuState.confirming => 4,
        SkuState.sending => 5,
      };

  bool get hasConfirming =>
      _marks.values.any((m) => m.state == SkuState.confirming);
  bool get hasSending => _marks.values.any((m) => m.state == SkuState.sending);
  bool get hasPending => _marks.values.any((m) => m.state == SkuState.pending);

  /// Há compra que ainda pode virar ficha (recusada não conta).
  bool get hasKnownUndelivered => _marks.values.any(
        (m) =>
            m.state == SkuState.sending ||
            m.state == SkuState.confirming ||
            m.state == SkuState.pending,
      );

  /// Para o aviso de excluir a conta: o que o app sabe, o que a loja ainda segura e os pendentes
  /// do servidor. Falha de rede ou de loja conta como "não sei" (sem aviso extra).
  Future<bool> hasUndelivered() async {
    if (hasKnownUndelivered) return true;
    try {
      final open = await billing.unfinished();
      if (open.items.any((t) => !_rejected.contains(t.proof))) return true;
    } on Object {
      // sem loja: resta o servidor
    }
    try {
      return (await _api.offers()).pending.isNotEmpty;
    } on Object {
      return false;
    }
  }

  // ---- ciclo de vida -------------------------------------------------------------------------

  /// O lobby está na tela, com a checagem de idade já passada: pode retomar. Devolve quem solta.
  VoidCallback attach() {
    _attached++;
    unawaited(recover(manual: true));
    var done = false;
    return () {
      if (done) return;
      done = true;
      _attached--;
      if (_attached <= 0) {
        _retryTimer?.cancel();
        _retryTimer = null;
      }
    };
  }

  /// O app voltou ao primeiro plano.
  void onResume() {
    if (_attached <= 0) return;
    unawaited(recover(manual: true));
    if (_launching != null && _sheetOpen) {
      _graceTimer?.cancel();
      _graceTimer = Timer(kBillingSheetGrace, () {
        if (_launching != null && _sheetOpen) _endLaunch();
      });
    }
  }

  /// Lista o que a loja ainda não deu por entregue e manda ao servidor. [manual] zera a espera.
  /// Não depende do sinal de idade: compra paga é entregue.
  Future<void> recover({bool manual = false}) async {
    if (manual) {
      _retry = 0;
      _retryTimer?.cancel();
      _retryTimer = null;
    }
    // Sem conta, nada: a retomada nunca cria uma.
    if (_disposed || _accountId() == null) return;
    final running = _recovering;
    if (running != null) return running;
    final done = _recovering = _recover();
    try {
      await done;
    } finally {
      _recovering = null;
    }
  }

  Future<void> _recover() async {
    // só o que já existia antes de listar pode ser dado como sumido: um evento da loja que chegue
    // no meio não entra na lista, e não pode ser apagado por ela
    final before = _marks.keys.toSet();
    final heldBefore = _unfinished.toSet();
    final UnfinishedPurchases open;
    try {
      open = await billing.unfinished();
    } on Object {
      _scheduleRetry();
      return;
    }
    if (_disposed) return;
    final listed = <String>{
      for (final t in open.items)
        if (t.proof != null) t.proof!,
    };
    await Future.wait(<Future<void>>[
      for (final t in open.items) _enqueue(t, fromStream: false),
    ]);
    if (open.complete) {
      // o que a loja não lista mais já saiu (consumido pelo servidor ou anulado)
      _marks.removeWhere(
        (key, m) =>
            before.contains(key) &&
            !listed.contains(key) &&
            key != m.sku &&
            m.state != SkuState.sending,
      );
      _unfinished.removeWhere(
        (p) => heldBefore.contains(p) && !listed.contains(p),
      );
      _notify();
    } else {
      _scheduleRetry();
    }
  }

  void _onSession() {
    final account = _accountId();
    if (account == _lastAccount) return;
    _lastAccount = account;
    _marks.removeWhere((_, m) => m.state != SkuState.rejected);
    _notice = null;
    _launching = null;
    _sheetOpen = false;
    _notify();
    if (account != null && _attached > 0) unawaited(recover(manual: true));
  }

  // ---- comprar -------------------------------------------------------------------------------

  /// Abre a compra de [sku]: liberação, mesa, abertura no servidor, de novo liberação, mesa e
  /// conta, e só então a loja.
  Future<void> buy(String sku) async {
    if (_launching != null || stateOf(sku) != SkuState.none) return;
    _notice = null;
    if (!_ageGate.cleared) return _refuse(PurchaseNoticeKind.ageRequired);
    if (atTable()) return _refuse(PurchaseNoticeKind.seated);
    final owner = _accountId();
    if (owner == null) return _refuse(PurchaseNoticeKind.failed);

    _launching = sku;
    _sheetOpen = false;
    _notify();

    final IntentReply reply;
    try {
      reply = await _api.openIntent(store: store, sku: sku, ageCleared: true);
    } on PurchaseFormatException {
      return _endLaunch(const PurchaseNotice(PurchaseNoticeKind.failed));
    } on Object {
      return _endLaunch(const PurchaseNotice(PurchaseNoticeKind.network));
    }
    if (_disposed || _launching != sku) return;
    switch (reply) {
      case IntentRefused():
        return _endLaunch(
          PurchaseNotice(
            PurchaseNoticeKind.refused,
            code: reply.code,
            message: reply.message,
            chipDebt: reply.chipDebt,
            nextAvailableAt: reply.nextAvailableAt,
          ),
        );
      case IntentOpened():
        break;
    }
    // A tela de pagamento só abre se nada mudou enquanto o servidor respondia.
    if (!_ageGate.cleared) {
      return _endLaunch(const PurchaseNotice(PurchaseNoticeKind.ageRequired));
    }
    if (atTable()) {
      return _endLaunch(const PurchaseNotice(PurchaseNoticeKind.seated));
    }
    if (_accountId() != owner) return _endLaunch();

    var launch = BillingLaunch.failed;
    _sheetOpen = true;
    try {
      launch = await billing.buy(sku, intentId: reply.intentId);
    } on Object {
      launch = BillingLaunch.failed;
    }
    if (launch == BillingLaunch.failed && _launching == sku) {
      _endLaunch(const PurchaseNotice(PurchaseNoticeKind.failed));
      // pode haver uma compra anterior segurando o pacote
      unawaited(recover(manual: true));
    }
  }

  void _refuse(PurchaseNoticeKind kind) {
    _notice = PurchaseNotice(kind);
    _notify();
  }

  void _endLaunch([PurchaseNotice? notice]) {
    _launching = null;
    _sheetOpen = false;
    _graceTimer?.cancel();
    if (notice != null) _notice = notice;
    _notify();
  }

  // ---- entregar ------------------------------------------------------------------------------

  /// Uma de cada vez, sem a mesma compra duas vezes na fila.
  Future<void> _enqueue(StoreTransaction t, {required bool fromStream}) {
    final key = '${t.proof ?? t.sku}|${t.state.name}';
    if (fromStream) _onLaunchEvent(t);
    if (!_queued.add(key)) return Future<void>.value();
    return _queue = _queue.then((_) async {
      try {
        await _deliver(t);
      } finally {
        _queued.remove(key);
      }
    }).catchError((Object _) {});
  }

  /// O desfecho da cobrança aberta por este toque.
  void _onLaunchEvent(StoreTransaction t) {
    final sku = _launching;
    final mine = sku != null && (t.sku == sku || t.sku.isEmpty);
    switch (t.state) {
      case TransactionState.canceled:
        if (mine) {
          _endLaunch(const PurchaseNotice(PurchaseNoticeKind.canceled));
        }
      case TransactionState.error:
        if (mine) {
          _endLaunch(const PurchaseNotice(PurchaseNoticeKind.failed));
          unawaited(recover(manual: true));
        }
      case TransactionState.pending:
        if (mine) {
          _endLaunch(const PurchaseNotice(PurchaseNoticeKind.pending));
        }
      case TransactionState.purchased:
        if (mine) _endLaunch();
    }
  }

  Future<void> _deliver(StoreTransaction t) async {
    if (_disposed) return;
    if (t.state == TransactionState.canceled ||
        t.state == TransactionState.error) {
      return;
    }
    final proof = t.proof;
    if (proof == null) {
      // Apple, aprovação pendente: ainda não há o que conferir
      if (t.state == TransactionState.pending && t.sku.isNotEmpty) {
        _mark(t.sku, t.sku, SkuState.pending);
      }
      return;
    }
    _marks.remove(t.sku); // a pendência sem recibo virou compra
    if (_rejected.contains(proof)) return _mark(proof, t.sku, SkuState.rejected);
    if (_unfinished.contains(proof)) return _finish(t, proof);
    final owner = _accountId();
    if (owner == null) return _mark(proof, t.sku, SkuState.confirming);

    final pendingInStore = t.state == TransactionState.pending;
    _mark(proof, t.sku, SkuState.sending);
    ConfirmReply reply;
    try {
      reply = await _api.confirm(store: store, proof: proof);
    } on Object {
      reply = const ConfirmReply(ConfirmStatus.unresolved);
    }
    if (_disposed) return;
    final sameAccount = _accountId() == owner;
    switch (reply.status) {
      case ConfirmStatus.credited:
      case ConfirmStatus.alreadyCredited:
        _marks.remove(proof);
        if (sameAccount) {
          final isNew = reply.status == ConfirmStatus.credited;
          _notice = PurchaseNotice(
            isNew
                ? PurchaseNoticeKind.credited
                : PurchaseNoticeKind.alreadyCredited,
            chips: reply.chips,
            debtPaid: reply.debtPaid,
          );
          _deliveries.add(
            PurchaseDelivery(
              accountId: owner,
              balance: reply.balance,
              chips: reply.chips,
              debtPaid: reply.debtPaid,
              isNew: isNew,
            ),
          );
        }
      case ConfirmStatus.refunded:
        _marks.remove(proof);
        if (sameAccount) {
          _notice = const PurchaseNotice(PurchaseNoticeKind.refunded);
        }
      case ConfirmStatus.otherAccount:
        _marks.remove(proof);
        if (sameAccount) {
          _notice = const PurchaseNotice(PurchaseNoticeKind.otherAccount);
          // ainda presa na loja: o pacote fica apagado para esta conta
          if (!reply.finish) _mark(proof, t.sku, SkuState.foreign);
        }
      case ConfirmStatus.pending:
        _mark(proof, t.sku, SkuState.pending);
      case ConfirmStatus.rejected:
        _rejected.add(proof);
        _mark(proof, t.sku, SkuState.rejected);
        if (sameAccount) {
          _notice = const PurchaseNotice(PurchaseNoticeKind.rejected);
        }
      case ConfirmStatus.unresolved:
        if (sameAccount) {
          // pendente na loja e servidor mudo: continua pendente para o jogador
          _mark(
            proof,
            t.sku,
            pendingInStore ? SkuState.pending : SkuState.confirming,
          );
          _scheduleRetry();
        } else {
          _marks.remove(proof);
        }
    }
    _notify();
    if (reply.finish) await _finish(t, proof);
  }

  Future<void> _finish(StoreTransaction t, String proof) async {
    try {
      await billing.finish(t);
      _unfinished.remove(proof);
    } on Object {
      _unfinished.add(proof);
      _scheduleRetry();
    }
  }

  void _mark(String key, String sku, SkuState state) {
    final mark = _marks[key];
    if (mark == null) {
      _marks[key] = _Mark(sku, state);
    } else {
      mark.state = state;
    }
    _notify();
  }

  void _scheduleRetry() {
    if (_disposed || _attached <= 0 || _retryTimer != null) return;
    if (_retry >= _retries.length) return;
    _retryTimer = Timer(_retries[_retry++], () {
      _retryTimer = null;
      unawaited(recover());
    });
  }

  // ---------------------------------------------------------------------------------------------

  void _listenToGate() {
    final gate = _ageGate;
    if (gate is Listenable) (gate as Listenable).addListener(_notify);
  }

  void _unlistenGate() {
    final gate = _ageGate;
    if (gate is Listenable) (gate as Listenable).removeListener(_notify);
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    _retryTimer?.cancel();
    _graceTimer?.cancel();
    _unlistenGate();
    _session?.removeListener(_onSession);
    unawaited(_events?.cancel());
    unawaited(_deliveries.close());
    super.dispose();
  }
}
