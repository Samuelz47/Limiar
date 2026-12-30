/// Textos da compra de fichas (`docs/05` §4.10). Nenhum texto de venda: nada de pressa, desconto
/// ou promessa (`docs/02` §8.4).
library;

import '../../core/purchases/billing_gateway.dart';
import '../../core/purchases/purchase_coordinator.dart';

const String kChipsTabName = 'Fichas';

/// A seção §5 da página publicada, onde estão os dados do vendedor (D-265).
const String kTermsUrl =
    'https://limiar.mastsoft.tech/termos#5-compra-de-fichas';
const String kTermsButton = 'Termos e dados do vendedor';
const String kTermsOpenFailed =
    'Não foi possível abrir o navegador. Copie o endereço:';
const String kSupportEmail = 'mastsoftware.contato@gmail.com';

const String kChipsLoading = 'Abrindo a loja de fichas...';
const String kChipsNetwork = 'Sem conexão com o servidor. Tente de novo.';
const String kChipsDisabled =
    'A compra de fichas está indisponível no momento.';
const String kChipsNoStore = 'Não foi possível acessar a loja deste aparelho.';
const String kChipsUnavailableInStore = 'Indisponível na loja';

const String kVirtualNotice =
    'Fichas são virtuais: não valem dinheiro, não podem ser sacadas nem trocadas por prêmio.';
const String kAdultNotice = 'Somente para maiores de 18 anos.';

String guestNotice(PurchaseStoreKind store) =>
    'Esta conta não está salva. A compra fica só nela: sem salvar no '
    '${store == PurchaseStoreKind.google ? 'Google Play Games' : 'Game Center'}, '
    'perder a conta perde as fichas, e a loja não as devolve.';

const String kRefundNotice =
    'Você pode pedir o reembolso. Em até 7 dias da compra, é sempre aceito; depois, só se as '
    'fichas do pacote não foram gastas. As fichas são retiradas da conta, e o que já foi gasto '
    'vira dívida de fichas.';

String refundStoreNotice(PurchaseStoreKind store) =>
    store == PurchaseStoreKind.google
    ? 'No Google Play, até 48 horas depois da compra o caminho mais rápido é o Google. '
          'Depois, escreva para o suporte.'
    : 'Na App Store, o pedido é à Apple, em reportaproblem.apple.com. Se ela negar um pedido '
          'feito nos 7 dias, escreva para o suporte.';

const String kAgeNotice =
    'Não foi possível confirmar sua idade pela loja. A compra fica indisponível.';
const String kAgeNoticeAndroidExtra =
    'Se a Play Store pedir uma verificação, abra a Play Store, conclua e toque em CONFERIR DE NOVO.';
const String kAgeChecking = 'Conferindo sua idade com a loja…';

String ageNotice(PurchaseStoreKind store) => store == PurchaseStoreKind.google
    ? '$kAgeNotice $kAgeNoticeAndroidExtra'
    : kAgeNotice;

const String kSeatedNotice = 'Saia da mesa para comprar fichas.';

/// Sem dizer a origem: a dívida vem de reembolso ou de troca de conta (`02` §8.6.3).
const String kDebtNotice = 'Sua conta tem uma dívida de fichas.';
String debtRemaining(int chips) =>
    'Faltam ${fullChips(chips)} fichas. Até quitar, toda ficha que entrar abate a dívida.';
const String kSuspendedNotice =
    'Compras novas suspensas depois de reembolsos repetidos. Fale com o suporte.';
const String kLimitNotice = 'Limite de compras da primeira semana.';
const String kLimitPending = 'Libera quando uma compra pendente terminar.';

/// Data e hora do aparelho em que a trava libera. Sem contagem regressiva (`02` §8.4).
String limitRelease(int? epochMs) {
  if (epochMs == null) return kLimitPending;
  final t = DateTime.fromMillisecondsSinceEpoch(epochMs);
  String two(int v) => v.toString().padLeft(2, '0');
  return 'Libera em ${two(t.day)}/${two(t.month)} às ${two(t.hour)}:${two(t.minute)}.';
}

const String kSendingNotice = 'Conferindo a compra com o servidor...';
const String kConfirmingNotice =
    'Compra em conferência. Ela não se perde: o app confere de novo.';
const String kPendingNotice =
    'Pagamento pendente. As fichas entram quando a loja confirmar, mesmo com o app fechado.';

/// Só no lembrete da Apple (`05` §4.10.6): negado, o app não fica sabendo.
const String kPendingReminderNotice =
    'Se o pedido for negado, a loja não avisa o app: este aviso sai sozinho em até 24 horas.';
const String kCanceledNotice = 'Compra cancelada. Nada foi cobrado.';
const String kFailedNotice =
    'A compra não foi concluída. Se a loja cobrou, as fichas entram quando ela confirmar.';
const String kAlreadyNotice = 'Essa compra já está na sua conta.';
const String kRefundedNotice = 'Essa compra foi cancelada ou reembolsada.';
const String kOtherAccountNotice =
    'Essa compra é de outra conta do Limiar. Fale com o suporte.';
const String kOtherAccountDeliveredNotice =
    'Essa compra é de outra conta do Limiar. As fichas entram na conta que comprou.';
const String kConfirmingSupport =
    'Se continuar assim, fale com o suporte: $kSupportEmail.';
const String kPurchaseOpeningNotice =
    'Uma compra está abrindo. Aguarde um instante.';
const String kRateNotice = 'Muitos pedidos. Tente de novo em instantes.';
const String kOpenFailedNotice =
    'Não foi possível abrir a compra. Tente de novo.';

String rejectedNotice(PurchaseStoreKind store) =>
    store == PurchaseStoreKind.google
    ? 'A compra não foi entregue e nada foi creditado. O Google devolve o dinheiro em até 3 '
          'dias; até lá, este pacote fica indisponível.'
    : 'A compra não foi entregue e nada foi creditado. Peça o reembolso à Apple '
          '(reportaproblem.apple.com) ou escreva para o suporte.';

/// Quantidade exata com ponto de milhar (`5.000`), como o pacote é vendido.
String fullChips(int value) {
  final digits = value.abs().toString();
  final out = StringBuffer(value < 0 ? '-' : '');
  for (var i = 0; i < digits.length; i++) {
    if (i > 0 && (digits.length - i) % 3 == 0) out.write('.');
    out.write(digits[i]);
  }
  return out.toString();
}

/// O texto de um desfecho.
String noticeText(
  PurchaseNotice n,
  PurchaseStoreKind store,
) => switch (n.kind) {
  PurchaseNoticeKind.credited =>
    'Compra confirmada: +${fullChips(n.chips ?? 0)} fichas.'
        '${n.debtPaid > 0 ? ' ${fullChips(n.debtPaid)} fichas abateram sua dívida de fichas.' : ''}',
  PurchaseNoticeKind.alreadyCredited => kAlreadyNotice,
  PurchaseNoticeKind.pending => kPendingNotice,
  PurchaseNoticeKind.canceled => kCanceledNotice,
  PurchaseNoticeKind.failed => kFailedNotice,
  PurchaseNoticeKind.refunded => kRefundedNotice,
  PurchaseNoticeKind.otherAccount => kOtherAccountNotice,
  PurchaseNoticeKind.otherAccountDelivered => kOtherAccountDeliveredNotice,
  PurchaseNoticeKind.rejected => rejectedNotice(store),
  PurchaseNoticeKind.ageRequired => ageNotice(store),
  PurchaseNoticeKind.seated => kSeatedNotice,
  PurchaseNoticeKind.network => kChipsNetwork,
  PurchaseNoticeKind.refused => refusalText(n),
};

/// Recusa ao abrir a compra: o texto é o do servidor (`05` §4.10.4).
String refusalText(PurchaseNotice n) {
  switch (n.code) {
    case 'PURCHASES_DISABLED':
      return n.message ?? kChipsDisabled;
    case 'AGE_NOT_CONFIRMED':
      return n.message ?? kAgeNotice;
    case 'SEATED':
      return n.message ?? kSeatedNotice;
    case 'CHIP_DEBT':
      // a `message` do servidor cita reembolso (P-784)
      return kDebtNotice;
    case 'PURCHASES_SUSPENDED':
      return n.message ?? kSuspendedNotice;
    case 'PURCHASE_LIMIT':
      return n.message ?? kLimitNotice;
    case 'RATE_LIMITED':
      return kRateNotice;
    default:
      return kOpenFailedNotice;
  }
}
