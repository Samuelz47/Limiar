/// Leva cada compra da loja até o servidor e só a finaliza quando ele manda (`docs/05` §4.10,
/// `docs/02` §8.5). Vive no app inteiro: uma compra pendente pode cair com a Loja fechada.
///
/// O app não calcula nada daqui: quantidade, permissão e saldo vêm do servidor. Recibo, token e
/// número de transação nunca vão para log.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import 'billing_gateway.dart';
import 'pending_reminders.dart';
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

/// Quanto uma cobrança sem desfecho segura as salas, a conta e os botões (SEC-R253-03). Passado o
/// prazo, só a tela é liberada: a cobrança não é dada como falha, e o que chegar depois vale.
const Duration kLaunchHold = Duration(seconds: 60);

/// Depois de quantos `INVALID_RECEIPT` o recado passa a indicar o suporte.
const int kInvalidReceiptTries = 3;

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

  /// De outra conta, e ela recebeu.
  otherAccountDelivered,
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
    Duration storeTimeout = kStoreCallLimit,
    Duration launchHold = kLaunchHold,
    Future<String?> Function()? readReminders,
    Future<void> Function(String?)? writeReminders,
    bool Function()? accountDeleted,
    DateTime Function()? now,
  })  : _api = api,
        _accountDeleted = accountDeleted,
        _reminders = PendingReminders(
          // no Google a pendência tem recibo: o que sobra aqui vale só até fechar o app
          life: store == PurchaseStoreKind.apple ? kPendingReminderLife : null,
          read: store == PurchaseStoreKind.apple ? readReminders : null,
          write: store == PurchaseStoreKind.apple ? writeReminders : null,
          now: now,
        ),
        _storeTimeout = storeTimeout,
        _launchHold = launchHold,
        _createBilling = billing,
        _accountId = accountId,
        _session = session,
        _retries = retries,
        _ageGate = ageGate {
    _lastAccount = accountId();
    _session?.addListener(_onSession);
    _listenToGate();
    unawaited(_reminders.ready().then((_) => _notify()));
  }

  final PurchaseApi _api;
  final PurchaseStoreKind store;
  final BillingGateway Function() _createBilling;
  final String? Function() _accountId;
  final Listenable? _session;
  final List<Duration> _retries;
  final Duration _storeTimeout;
  final Duration _launchHold;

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

  /// Recusadas que o servidor mandou finalizar (Apple): esperam o jogador tocar em `ENTENDI`.
  final Map<String, StoreTransaction> _awaitingAck =
      <String, StoreTransaction>{};

  /// Recusadas já lidas: se a loja ainda as listar, só se finaliza, sem perguntar de novo.
  final Set<String> _acknowledged = <String>{};

  /// Recibos cujo crédito já foi avisado nesta abertura do app.
  final Set<String> _announced = <String>{};

  /// Quantas vezes cada recibo voltou como `INVALID_RECEIPT`.
  final Map<String, int> _invalid = <String, int>{};

  /// Servidor mandou finalizar e a loja não deixou: tenta de novo, sem perguntar ao servidor.
  final Set<String> _unfinished = <String>{};

  final Set<String> _queued = <String>{};
  Future<void> _queue = Future<void>.value();
  Future<void>? _recovering;

  String? _lastAccount;
  String? _launching;

  /// Cobrança cuja espera venceu: o desfecho dela ainda é mostrado.
  String? _expired;

  /// Produto de cada cobrança aberta na loja e solta sem desfecho (vencida ou de antes de uma troca
  /// de conta), uma entrada por cobrança. A aberta agora não entra (SEC-R253-09 e 14).
  final List<String> _unanswered = <String>[];

  /// O que já esteve pendente sem recibo, por conta. Só avisa (na aba e na exclusão): a tela libera
  /// o pacote, mas a aprovação ainda pode chegar (SEC-R253-10, P-657).
  final PendingReminders _reminders;
  final bool Function()? _accountDeleted;
  final Set<String> _deletedAccounts = <String>{};

  /// Conta que abriu a última cobrança de cada produto: a resposta pode vir depois de uma troca.
  final Map<String, String> _launchOwner = <String, String>{};

  int _launchSeq = 0;
  bool _sheetOpen = false;
  Timer? _holdTimer;
  final ValueNotifier<bool> _opening = ValueNotifier<bool>(false);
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
    final created = _billing = TimedBillingGateway(
      _createBilling(),
      limit: _storeTimeout,
    );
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

  /// Há cobrança abrindo: não entrar em sala nem trocar ou excluir a conta.
  ValueListenable<bool> get opening => _opening;

  /// Há recusada que já pode ser finalizada: falta o `ENTENDI`.
  bool get canAcknowledgeRejected => _awaitingAck.isNotEmpty;

  bool get hasRejected =>
      _marks.values.any((m) => m.state == SkuState.rejected);

  /// Algum recibo em conferência já voltou como inválido vezes demais.
  bool get needsSupport => _marks.entries.any(
        (e) =>
            e.value.state == SkuState.confirming &&
            (_invalid[e.key] ?? 0) >= kInvalidReceiptTries,
      );

  /// O jogador leu o recado da recusada: finaliza na loja e libera o pacote.
  Future<void> acknowledgeRejected() {
    final held = Map<String, StoreTransaction>.of(_awaitingAck);
    if (held.isEmpty) return Future<void>.value();
    _awaitingAck.clear();
    _acknowledged.addAll(held.keys);
    if (_notice?.kind == PurchaseNoticeKind.rejected) _notice = null;
    _notify();
    return _queue = _queue.then((_) async {
      for (final e in held.entries) {
        await _finish(e.value, e.key);
      }
    }).catchError((Object _) {});
  }

  /// Pendências sem recibo (Apple: "Pedir para comprar" ou verificação do banco). Se for negada, a
  /// loja não avisa nada: reabrir a aba libera o pacote, e a aprovação chega como compra normal.
  /// O lembrete ([hasPendingReminder]) continua.
  void forgetUnproven() {
    // abrir a aba também relê o cofre (se a 1ª leitura falhou) e apaga o que venceu
    _remind(_reminders.ready());
    final before = _marks.length;
    _marks.removeWhere(
      (key, m) => key == m.sku && m.state == SkuState.pending,
    );
    if (_marks.length == before) return;
    if (_notice?.kind == PurchaseNoticeKind.pending) _notice = null;
    _notify();
  }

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

  /// Há lembrete de pagamento pendente na Apple a mostrar para a conta atual (`05` §4.10.6). Some
  /// enquanto o recibo daquele produto está em conferência: o aviso é o dela.
  bool get hasPendingReminder {
    final account = _accountId();
    if (store != PurchaseStoreKind.apple || account == null) return false;
    return _reminders.skusOf(account).any(
          (sku) => !_marks.values.any(
            (m) => m.sku == sku && m.state != SkuState.pending,
          ),
        );
  }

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
    await _reminders.ready();
    final account = _accountId();
    if (account != null && _reminders.skusOf(account).isNotEmpty) return true;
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
        if (_launching != null && _sheetOpen) _release();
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
      _awaitingAck.removeWhere((p, _) => !_marks.containsKey(p));
      _notify();
    } else {
      _scheduleRetry();
    }
  }

  void _onSession() {
    final account = _accountId();
    if (account == _lastAccount) return;
    final gone = _lastAccount;
    if (gone != null && (_accountDeleted?.call() ?? false)) {
      _deletedAccounts.add(gone);
      _remind(_reminders.forgetAccount(gone));
    }
    _lastAccount = account;
    _marks.removeWhere((_, m) => m.state != SkuState.rejected);
    _notice = null;
    // a cobrança que a conta anterior deixou na loja ainda vai responder (SEC-R253-14)
    final open = _launching;
    if (open != null && _sheetOpen) _unanswered.add(open);
    _launching = null;
    _expired = null;
    _sheetOpen = false;
    _holdTimer?.cancel();
    _graceTimer?.cancel();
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
    _expired = null;
    final seq = ++_launchSeq;
    _sheetOpen = false;
    _notify();

    final IntentReply reply;
    try {
      reply = await _api.openIntent(store: store, sku: sku, ageCleared: true);
    } on PurchaseFormatException {
      // nada foi cobrado: "não foi possível abrir"
      return _endLaunch(const PurchaseNotice(PurchaseNoticeKind.refused));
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
    _launchOwner[sku] = owner;
    _sheetOpen = true;
    _holdTimer?.cancel();
    _holdTimer = Timer(_launchHold, () {
      if (seq == _launchSeq && _launching != null) _release();
    });
    try {
      launch = await billing.buy(sku, intentId: reply.intentId);
    } on Object {
      launch = BillingLaunch.failed;
    }
    if (launch == BillingLaunch.failed) _onLaunchFailed(sku, seq);
  }

  /// A própria chamada da cobrança [seq] voltou dizendo que não abriu.
  void _onLaunchFailed(String sku, int seq) {
    final latest = seq == _launchSeq;
    if (!latest || _launching != sku) {
      // já solta: a marca dela sai, e só a última cobrança desta conta ainda é contada
      if (latest && _expired != sku) return;
      if (!_unanswered.remove(sku) || !latest) return;
    }
    _expired = null;
    _endLaunch(const PurchaseNotice(PurchaseNoticeKind.failed));
    // pode haver uma compra anterior segurando o pacote
    unawaited(recover(manual: true));
  }

  void _refuse(PurchaseNoticeKind kind) {
    _notice = PurchaseNotice(kind);
    _notify();
  }

  /// Libera a tela sem concluir nada sobre a cobrança.
  void _release() {
    final open = _launching;
    if (open != null) _unanswered.add(open);
    _expired = open;
    _endLaunch();
  }

  void _endLaunch([PurchaseNotice? notice]) {
    _launching = null;
    _sheetOpen = false;
    _holdTimer?.cancel();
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

  /// O desfecho de uma cobrança: a aberta por este toque ou uma já solta.
  void _onLaunchEvent(StoreTransaction t) {
    bool fits(String? sku) =>
        sku != null && (t.sku.isEmpty || t.sku == sku);
    final open = _launching;
    final old = _unanswered.indexWhere(fits);
    final failed = t.state == TransactionState.canceled ||
        t.state == TransactionState.error;
    if (fits(open)) {
      // Cancelamento ou erro que também pode ser de uma solta: não se sabe de qual é. A tela é
      // solta sem afirmar que nada foi cobrado, e segue uma por responder (SEC-R253-09 e 14).
      if (failed && old >= 0) {
        _unanswered.removeAt(old);
        _release();
        unawaited(recover(manual: true));
        return;
      }
      _expired = null;
    } else {
      if (old < 0) return;
      // Só é dito o desfecho que com certeza é da última cobrança solta desta conta.
      final sure = _unanswered.length == 1 && fits(_expired);
      _unanswered.removeAt(old);
      if (open != null || !sure) {
        if (failed) unawaited(recover(manual: true));
        return;
      }
      _expired = null;
    }
    switch (t.state) {
      case TransactionState.canceled:
        _endLaunch(const PurchaseNotice(PurchaseNoticeKind.canceled));
      case TransactionState.error:
        _endLaunch(const PurchaseNotice(PurchaseNoticeKind.failed));
        unawaited(recover(manual: true));
      case TransactionState.pending:
        _endLaunch(const PurchaseNotice(PurchaseNoticeKind.pending));
      case TransactionState.purchased:
        _endLaunch();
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
        final current = _accountId();
        final owner = _launchOwner[t.sku] ?? current;
        // a de outra conta não aparece nesta tela
        if (owner == current) _mark(t.sku, t.sku, SkuState.pending);
        if (owner != null && !_deletedAccounts.contains(owner)) {
          _remind(_reminders.add(owner, t.sku));
        }
      }
      return;
    }
    _marks.remove(t.sku); // a pendência sem recibo virou compra
    if (_unfinished.contains(proof)) return _finish(t, proof);
    if (_rejected.contains(proof)) return _mark(proof, t.sku, SkuState.rejected);
    if (_acknowledged.contains(proof)) return _finish(t, proof);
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
    if (reply.invalidReceipt) {
      _invalid[proof] = (_invalid[proof] ?? 0) + 1;
    } else if (reply.status != ConfirmStatus.unresolved) {
      _invalid.remove(proof);
    }
    _remind(_settleReminder(t.sku, owner, reply.status));
    switch (reply.status) {
      case ConfirmStatus.credited:
      case ConfirmStatus.alreadyCredited:
        _marks.remove(proof);
        if (sameAccount) {
          final isNew = reply.status == ConfirmStatus.credited;
          // a retomada que reencontra o mesmo recibo não troca o aviso de creditada
          if (_announced.add(proof) || isNew) {
            _notice = PurchaseNotice(
              isNew
                  ? PurchaseNoticeKind.credited
                  : PurchaseNoticeKind.alreadyCredited,
              chips: reply.chips,
              debtPaid: reply.debtPaid,
            );
          }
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
          // no Google, `finish` diz que a dona recebeu; na Apple ele não diz
          _notice = PurchaseNotice(
            reply.finish && store == PurchaseStoreKind.google
                ? PurchaseNoticeKind.otherAccountDelivered
                : PurchaseNoticeKind.otherAccount,
          );
          // ainda presa na loja: o pacote fica apagado para esta conta
          if (!reply.finish) _mark(proof, t.sku, SkuState.foreign);
        }
      case ConfirmStatus.pending:
        _mark(proof, t.sku, SkuState.pending);
      case ConfirmStatus.rejected:
        _rejected.add(proof);
        _mark(proof, t.sku, SkuState.rejected);
        // só finaliza depois do `ENTENDI`; se o app fechar antes, o recado volta
        if (reply.finish) _awaitingAck[proof] = t;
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
    if (reply.finish && reply.status != ConfirmStatus.rejected) {
      await _finish(t, proof);
    }
  }

  /// O lembrete mudou: a tela relê quando a gravação acabar, sem a entrega esperar por ela.
  void _remind(Future<void> change) =>
      unawaited(change.then((_) => _notify()));

  /// A resposta definitiva de uma compra tira o lembrete dela; pendente e sem resposta, não.
  Future<void> _settleReminder(
    String sku,
    String owner,
    ConfirmStatus status,
  ) =>
      switch (status) {
        ConfirmStatus.credited ||
        ConfirmStatus.alreadyCredited ||
        ConfirmStatus.refunded ||
        ConfirmStatus.rejected =>
          _reminders.settle(sku, account: owner),
        ConfirmStatus.otherAccount =>
          _reminders.settleElsewhere(sku, notAccount: owner),
        ConfirmStatus.pending || ConfirmStatus.unresolved => Future<void>.value(),
      };

  Future<void> _finish(StoreTransaction t, String proof) async {
    try {
      await billing.finish(t);
      _unfinished.remove(proof);
      if (_rejected.remove(proof)) {
        _marks.remove(proof);
        _notify();
      }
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
    if (_disposed) return;
    _opening.value = _launching != null;
    notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    _retryTimer?.cancel();
    _graceTimer?.cancel();
    _holdTimer?.cancel();
    _unlistenGate();
    _session?.removeListener(_onSession);
    unawaited(_events?.cancel());
    unawaited(_deliveries.close());
    super.dispose();
  }
}
