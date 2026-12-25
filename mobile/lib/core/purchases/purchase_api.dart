/// Contrato de compra de fichas do servidor (`docs/03` §3.9). O app só pergunta e mostra.
library;

import '../auth/authed_rest_client.dart';
import '../auth/rest_client.dart';
import 'billing_gateway.dart';

class ChipPack {
  const ChipPack({required this.sku, required this.chips});

  final String sku;
  final int chips;
}

/// `GET /api/purchases/offers`. Sem preço: o preço é o da loja.
class PurchaseOffers {
  const PurchaseOffers({
    required this.available,
    required this.reason,
    required this.nextAvailableAt,
    required this.chipDebt,
    required this.packs,
    required this.pending,
  });

  final bool available;

  /// Código do impedimento (`SEATED`, `CHIP_DEBT`...), ou `null`.
  final String? reason;

  /// Epoch ms, na trava do comprador novo.
  final int? nextAvailableAt;

  final int chipDebt;
  final List<ChipPack> packs;

  /// Pagamentos pendentes que o servidor já conhece.
  final List<ChipPack> pending;
}

sealed class IntentReply {
  const IntentReply();
}

class IntentOpened extends IntentReply {
  const IntentOpened({required this.intentId, required this.sku});

  /// Vai para a loja junto da cobrança. Não é o `userId`.
  final String intentId;
  final String sku;
}

class IntentRefused extends IntentReply {
  const IntentRefused({
    required this.status,
    this.code,
    this.message,
    this.chipDebt,
    this.nextAvailableAt,
  });

  final int status;
  final String? code;

  /// Texto do servidor (`docs/05` §4.10.4).
  final String? message;
  final int? chipDebt;
  final int? nextAvailableAt;
}

enum ConfirmStatus {
  credited,
  alreadyCredited,
  pending,
  refunded,
  otherAccount,
  rejected,

  /// Sem resposta definitiva: a compra fica aberta na loja e volta depois.
  unresolved,
}

class ConfirmReply {
  const ConfirmReply(
    this.status, {
    this.finish = false,
    this.chips,
    this.debtPaid = 0,
    this.balance,
    this.invalidReceipt = false,
  });

  final ConfirmStatus status;

  /// O servidor não reconheceu o recibo (`400 INVALID_RECEIPT`): sem resposta definitiva, mas,
  /// repetido, é caso de suporte.
  final bool invalidReceipt;

  /// O servidor mandou finalizar na loja.
  final bool finish;
  final int? chips;
  final int debtPaid;
  final int? balance;
}

class PurchaseFormatException implements Exception {
  const PurchaseFormatException(this.what);

  final String what;

  @override
  String toString() => 'PurchaseFormatException($what)';
}

class PurchaseApi {
  PurchaseApi(this._client);

  static final RegExp _uuid = RegExp(
    r'^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$',
  );

  final AuthedRestClient _client;

  /// Lança [RestNetworkException], [PurchaseFormatException] ou o erro da sessão.
  Future<PurchaseOffers> offers() async {
    final r = await _client.send('GET', '/api/purchases/offers');
    final body = r.json;
    if (!r.ok || body is! Map<String, dynamic>) {
      throw const PurchaseFormatException('offers');
    }
    final available = body['available'];
    final reason = body['reason'];
    final next = body['nextAvailableAt'];
    final debt = body['chipDebt'];
    if (available is! bool ||
        (reason != null && reason is! String) ||
        (next != null && next is! int) ||
        debt is! int) {
      throw const PurchaseFormatException('offers');
    }
    return PurchaseOffers(
      available: available,
      reason: reason as String?,
      nextAvailableAt: next as int?,
      chipDebt: debt,
      packs: _packs(body['packs']),
      pending: _packs(body['pending']),
    );
  }

  static List<ChipPack> _packs(Object? json) {
    if (json is! List) throw const PurchaseFormatException('packs');
    return <ChipPack>[
      for (final e in json)
        if (e
            case <String, dynamic>{
              'sku': final String sku,
              'chips': final int chips,
            })
          ChipPack(sku: sku, chips: chips)
        else
          throw const PurchaseFormatException('pack'),
    ];
  }

  /// `POST /api/purchases/intents`: uma abertura logo antes de cada cobrança.
  Future<IntentReply> openIntent({
    required PurchaseStoreKind store,
    required String sku,
    required bool ageCleared,
  }) async {
    final r = await _client.send(
      'POST',
      '/api/purchases/intents',
      body: <String, Object>{
        'store': store.wire,
        'sku': sku,
        'ageCleared': ageCleared,
      },
    );
    final body = r.json;
    if (r.status == 200 && body is Map<String, dynamic>) {
      final id = body['intentId'];
      final got = body['sku'];
      // Só um uuid vai para a loja: no iOS o plugin descarta calado o que não for, e a cobrança
      // sairia sem dono (SEC-R253-06).
      if (id is String && _uuid.hasMatch(id) && got == sku) {
        return IntentOpened(intentId: id, sku: sku);
      }
      throw const PurchaseFormatException('intent');
    }
    String? message;
    int? debt;
    int? next;
    if (body is Map<String, dynamic>) {
      final error = body['error'];
      if (error is Map<String, dynamic> && error['message'] is String) {
        message = error['message'] as String;
      }
      if (body['chipDebt'] case final int d) debt = d;
      if (body['nextAvailableAt'] case final int n) next = n;
    }
    return IntentRefused(
      status: r.status,
      code: r.errorCode,
      message: message,
      chipDebt: debt,
      nextAvailableAt: next,
    );
  }

  /// `POST /api/purchases/confirm`: o recibo da loja. Qualquer coisa que não seja um `200`
  /// entendido volta como [ConfirmStatus.unresolved], sem finalizar.
  Future<ConfirmReply> confirm({
    required PurchaseStoreKind store,
    required String proof,
  }) async {
    final r = await _client.send(
      'POST',
      '/api/purchases/confirm',
      body: <String, Object>{
        'store': store.wire,
        store == PurchaseStoreKind.google ? 'purchaseToken' : 'transactionId':
            proof,
      },
    );
    final body = r.json;
    if (r.status != 200 || body is! Map<String, dynamic>) {
      return ConfirmReply(
        ConfirmStatus.unresolved,
        invalidReceipt: r.status == 400 && r.errorCode == 'INVALID_RECEIPT',
      );
    }
    final status = switch (body['status']) {
      'credited' => ConfirmStatus.credited,
      'already_credited' => ConfirmStatus.alreadyCredited,
      'pending' => ConfirmStatus.pending,
      'refunded' => ConfirmStatus.refunded,
      'other_account' => ConfirmStatus.otherAccount,
      'rejected' => ConfirmStatus.rejected,
      _ => ConfirmStatus.unresolved,
    };
    // Pendente e resposta desconhecida nunca finalizam, diga o que disser o `finish`. Recusada,
    // só na Apple: no Google quem resolve a recusada é a loja, devolvendo o dinheiro.
    final mayFinish = status == ConfirmStatus.credited ||
        status == ConfirmStatus.alreadyCredited ||
        status == ConfirmStatus.refunded ||
        status == ConfirmStatus.otherAccount ||
        (status == ConfirmStatus.rejected && store == PurchaseStoreKind.apple);
    return ConfirmReply(
      status,
      finish: mayFinish && body['finish'] == true,
      chips: body['chips'] is int ? body['chips'] as int : null,
      debtPaid: body['debtPaid'] is int ? body['debtPaid'] as int : 0,
      balance: body['balance'] is int ? body['balance'] as int : null,
    );
  }
}
