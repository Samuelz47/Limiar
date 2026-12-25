/// Telas cheias da conta (M4-T34, `docs/05` §4.8.3 e §4.8.4): conflito, excluir, conta excluída e
/// exclusão pedida pelo site. Mesmo desenho dos avisos de `auth_gate.dart`: só `PixelPanel`, texto e
/// tokens, sem asset novo. Mostram o que o servidor mandou e devolvem a intenção ao [AccountController].
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../pixel/pixel.dart';
import 'account_api.dart';
import 'account_controller.dart';
import 'auth_gate.dart';

const String kSavePromptTitle = 'Salvar a conta?';
const String kSavePromptSave = 'SALVAR';
const String kSavePromptLater = 'AGORA NÃO';

String savePromptText(String serviceName) =>
    'Salvar esta conta no perfil do $serviceName deste aparelho? Quem usar esse '
    'perfil poderá abrir a conta em outro aparelho, com as fichas e os itens. '
    'Não dá para trocar de perfil depois.';

const String kConflictTitle = 'Duas contas';
const String kConflictUseSaved = 'USAR A CONTA SALVA';
const String kConflictKeep = 'CONTINUAR NESTA';
const String kConflictSeated = 'Saia da mesa antes de trocar de conta.';
const String kConflictExpired =
    'A troca tinha vencido. Confira as contas e escolha de novo.';
const String kConflictNetwork = 'Sem resposta. Tente de novo.';
const String kConflictKeptOtherSaved =
    'A conta deste aparelho continua salva no outro perfil.';

const String kDeleteTitle = 'Excluir conta';
const String kDeleteText =
    'Suas fichas, inclusive as compradas, e seus itens são apagados para sempre. '
    'Excluir não é pedir reembolso: isso é com a loja. Se você estiver numa '
    'mesa, desiste da mão.';
const String kDeleteAcknowledge = 'Entendi que não há volta.';

/// Há compra de fichas ainda não entregue (M4-T40, `docs/05` §4.10.5).
const String kDeletePendingPurchase =
    'Há uma compra ainda não entregue. Conta excluída não recebe fichas: espere a entrega antes '
    'de excluir.';
/// Trocar e excluir esperam a cobrança abrir (M4-T40, SEC-R253-03).
const String kAccountWaitPurchase =
    'Uma compra está abrindo. Aguarde um instante.';
const String kDeleteAction = 'EXCLUIR CONTA';
const String kCancelAction = 'CANCELAR';
const String kRetryAction = 'TENTAR DE NOVO';
const String kDeletingTitle = 'Excluindo a conta';
const String kDeletingWait = 'Aguarde a resposta do servidor.';
const String kDeleteFailedText =
    'Sem resposta do servidor. Se a exclusão já tiver sido feita, o app avisa.';
const String kDeletedTitle = 'Conta excluída';
const String kDeletedText = 'Sua conta foi excluída.';
const String kDeletingAtTableText =
    'Você estava numa mesa. A exclusão termina sozinha quando as fichas saírem '
    'dela.';
const String kStartOverAction = 'COMEÇAR DE NOVO';

const String kScheduledTitle = 'Exclusão pedida';
const String kScheduledCancel = 'CANCELAR A EXCLUSÃO';
const String kScheduledNow = 'EXCLUIR AGORA';
const String kScheduledCancelFailed =
    'Não deu para cancelar agora. Tente de novo.';

const Key kSavePromptKey = Key('account-save-prompt');
const Key kSavePromptSaveKey = Key('account-save-prompt-save');
const Key kSavePromptLaterKey = Key('account-save-prompt-later');
const Key kConflictScreenKey = Key('account-conflict');
const Key kConflictUseKey = Key('account-conflict-use');
const Key kConflictKeepKey = Key('account-conflict-keep');
const Key kDeleteScreenKey = Key('account-delete');
const Key kDeleteAckKey = Key('account-delete-ack');
const Key kDeleteConfirmKey = Key('account-delete-confirm');
const Key kDeleteCancelKey = Key('account-delete-cancel');
const Key kDeletedScreenKey = Key('account-deleted');
const Key kStartOverKey = Key('account-start-over');
const Key kScheduledScreenKey = Key('account-scheduled');
const Key kScheduledCancelKey = Key('account-scheduled-cancel');
const Key kScheduledNowKey = Key('account-scheduled-now');

/// `dd/mm/aaaa` no fuso do aparelho, de um epoch ms do servidor.
String formatDay(int epochMs) {
  final d = DateTime.fromMillisecondsSinceEpoch(epochMs);
  String two(int v) => v.toString().padLeft(2, '0');
  return '${two(d.day)}/${two(d.month)}/${d.year}';
}

String conflictText(String serviceName) =>
    'Este perfil do $serviceName já tem uma conta salva. Escolha qual usar. '
    'Elas não são somadas.';

String conflictLeftBehindText(int balance) =>
    'Se usar a conta salva, a deste aparelho fica para trás com '
    '${formatChips(balance)} fichas. Ela não está salva: não há como voltar a '
    'ela.';

class SavePromptScreen extends StatelessWidget {
  const SavePromptScreen({super.key, required this.account, this.error});

  final AccountController account;

  /// Por que o `SALVAR` não deu certo.
  final String? error;

  @override
  Widget build(BuildContext context) {
    final busy = account.busy;
    return KeyedSubtree(
      key: kSavePromptKey,
      child: AuthNoticeScreen(
        title: kSavePromptTitle,
        text: savePromptText(account.provider.serviceName),
        body: <Widget>[if (error != null) _ErrorText(error!)],
        actions: <NoticeAction>[
          NoticeAction(
            kSavePromptSave,
            busy ? null : account.acceptSave,
            key: kSavePromptSaveKey,
          ),
          NoticeAction(
            kSavePromptLater,
            busy ? null : account.declineSave,
            key: kSavePromptLaterKey,
            style: PixelPanelStyle.button,
          ),
        ],
      ),
    );
  }
}

class ConflictScreen extends StatelessWidget {
  const ConflictScreen({
    super.key,
    required this.account,
    required this.conflict,
  });

  final AccountController account;
  final LinkConflict conflict;

  @override
  Widget build(BuildContext context) {
    final busy = account.busy;
    final error = switch (account.conflictNotice) {
      ConflictNotice.none => null,
      ConflictNotice.seated => kConflictSeated,
      ConflictNotice.expired => kConflictExpired,
      ConflictNotice.network => kConflictNetwork,
    };
    return KeyedSubtree(
      key: kConflictScreenKey,
      child: AuthNoticeScreen(
        title: kConflictTitle,
        text: conflictText(account.provider.serviceName),
        body: <Widget>[
          _AccountCard(
            label: 'CONTA SALVA',
            name: conflict.savedName,
            balance: conflict.savedBalance,
            detail: 'desde ${formatDay(conflict.savedCreatedAt)}',
          ),
          const SizedBox(height: 8),
          _AccountCard(
            label: 'CONTA DESTE APARELHO',
            name: conflict.currentName,
            balance: conflict.currentBalance,
          ),
          const SizedBox(height: 12),
          Text(
            conflict.currentLinked
                ? kConflictKeptOtherSaved
                : conflictLeftBehindText(conflict.currentBalance),
            textAlign: TextAlign.center,
            style: LimiarText.body,
          ),
          if (error != null) ...<Widget>[
            const SizedBox(height: 12),
            _ErrorText(error),
          ],
          if (account.purchaseOpening) ...<Widget>[
            const SizedBox(height: 12),
            const _ErrorText(kAccountWaitPurchase),
          ],
        ],
        actions: <NoticeAction>[
          NoticeAction(
            kConflictUseSaved,
            busy || account.purchaseOpening ? null : account.useSavedAccount,
            key: kConflictUseKey,
          ),
          NoticeAction(
            kConflictKeep,
            busy ? null : account.keepCurrentAccount,
            key: kConflictKeepKey,
            style: PixelPanelStyle.button,
          ),
        ],
      ),
    );
  }
}

class _AccountCard extends StatelessWidget {
  const _AccountCard({
    required this.label,
    required this.name,
    required this.balance,
    this.detail,
  });

  final String label;
  final String name;
  final int balance;
  final String? detail;

  @override
  Widget build(BuildContext context) {
    return MergeSemantics(
      child: PixelPanel(
        style: PixelPanelStyle.surface,
        paddingAp: Spacing.s3,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.center,
          children: <Widget>[
            Text(label, style: LimiarText.label),
            const SizedBox(height: 4),
            Text(name, textAlign: TextAlign.center, style: LimiarText.body),
            const SizedBox(height: 4),
            PixelDigits.chips(balance, scale: 2, color: LimiarColors.gold300),
            if (detail != null) ...<Widget>[
              const SizedBox(height: 4),
              Text(detail!, style: LimiarText.caption),
            ],
          ],
        ),
      ),
    );
  }
}

class _ErrorText extends StatelessWidget {
  const _ErrorText(this.text);

  final String text;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      liveRegion: true,
      child: PixelPanel(
        style: PixelPanelStyle.danger,
        paddingAp: Spacing.s2,
        child: Text(
          text,
          textAlign: TextAlign.center,
          style: LimiarText.body,
        ),
      ),
    );
  }
}

/// Confirmação, envio e falha da exclusão. O voltar do sistema cancela (menos durante o envio).
class DeleteAccountScreen extends StatefulWidget {
  const DeleteAccountScreen({super.key, required this.account});

  final AccountController account;

  @override
  State<DeleteAccountScreen> createState() => _DeleteAccountScreenState();
}

class _DeleteAccountScreenState extends State<DeleteAccountScreen> {
  bool _acknowledged = false;

  @override
  Widget build(BuildContext context) {
    final account = widget.account;
    final Widget screen = switch (account.deleteStage) {
      DeleteStage.sending => const AuthNoticeScreen(
          title: kDeletingTitle,
          text: kDeletingWait,
        ),
      DeleteStage.failed => AuthNoticeScreen(
          title: kDeleteTitle,
          text: kDeleteFailedText,
          body: <Widget>[
            if (account.purchaseOpening)
              const _ErrorText(kAccountWaitPurchase),
          ],
          actions: <NoticeAction>[
            NoticeAction(
              kRetryAction,
              account.purchaseOpening ? null : account.confirmDelete,
              key: kDeleteConfirmKey,
              style: PixelPanelStyle.danger,
            ),
            NoticeAction(
              kCancelAction,
              account.closeDelete,
              key: kDeleteCancelKey,
              style: PixelPanelStyle.button,
            ),
          ],
        ),
      DeleteStage.confirm || DeleteStage.closed => AuthNoticeScreen(
          title: kDeleteTitle,
          text: kDeleteText,
          body: <Widget>[
            if (account.undeliveredPurchase)
              Text(
                kDeletePendingPurchase,
                key: const Key('delete-pending-purchase'),
                textAlign: TextAlign.center,
                style: LimiarText.body.copyWith(color: LimiarColors.gold300),
              ),
            if (account.purchaseOpening)
              const _ErrorText(kAccountWaitPurchase),
            _Acknowledge(
              value: _acknowledged,
              onChanged: (v) => setState(() => _acknowledged = v),
            ),
          ],
          actions: <NoticeAction>[
            NoticeAction(
              kDeleteAction,
              _acknowledged && !account.purchaseOpening
                  ? account.confirmDelete
                  : null,
              key: kDeleteConfirmKey,
              style: PixelPanelStyle.danger,
            ),
            NoticeAction(
              kCancelAction,
              account.closeDelete,
              key: kDeleteCancelKey,
              style: PixelPanelStyle.button,
            ),
          ],
        ),
    };
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) account.closeDelete();
      },
      child: KeyedSubtree(key: kDeleteScreenKey, child: screen),
    );
  }
}

class _Acknowledge extends StatelessWidget {
  const _Acknowledge({required this.value, required this.onChanged});

  final bool value;
  final ValueChanged<bool> onChanged;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      checked: value,
      label: kDeleteAcknowledge,
      excludeSemantics: true,
      onTap: () => onChanged(!value),
      child: GestureDetector(
        key: kDeleteAckKey,
        behavior: HitTestBehavior.opaque,
        onTap: () => onChanged(!value),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: Row(
            children: <Widget>[
              SizedBox(
                width: 32,
                height: 32,
                child: PixelPanel(
                  style: value
                      ? PixelPanelStyle.primary
                      : PixelPanelStyle.surface,
                  paddingAp: Spacing.s1,
                  child: Center(
                    child: Text(
                      value ? 'X' : '',
                      style: LimiarText.button.copyWith(
                        color: PixelPanelStyle.primary.onFill,
                      ),
                    ),
                  ),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Text(kDeleteAcknowledge, style: LimiarText.body),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class DeletedScreen extends StatelessWidget {
  const DeletedScreen({
    super.key,
    required this.receipt,
    required this.onStartOver,
  });

  final DeletionReceipt receipt;
  final VoidCallback onStartOver;

  @override
  Widget build(BuildContext context) {
    final until = receipt.backupUntil;
    return KeyedSubtree(
      key: kDeletedScreenKey,
      child: AuthNoticeScreen(
        title: receipt.finished ? kDeletedTitle : kDeletingTitle,
        text: !receipt.finished
            ? kDeletingAtTableText
            : until == null
                ? kDeletedText
                : '$kDeletedText Cópias de segurança podem guardar dados até '
                    '${formatDay(until)}.',
        actions: <NoticeAction>[
          NoticeAction(kStartOverAction, onStartOver, key: kStartOverKey),
        ],
      ),
    );
  }
}

String scheduledText(int scheduledFor) =>
    'Pediram a exclusão desta conta pelo site. Ela será excluída em '
    '${formatDay(scheduledFor)}.';

class ScheduledDeletionScreen extends StatelessWidget {
  const ScheduledDeletionScreen({
    super.key,
    required this.account,
    required this.scheduledFor,
  });

  final AccountController account;
  final int scheduledFor;

  @override
  Widget build(BuildContext context) {
    final busy = account.busy;
    return KeyedSubtree(
      key: kScheduledScreenKey,
      child: AuthNoticeScreen(
        title: kScheduledTitle,
        text: scheduledText(scheduledFor),
        body: <Widget>[
          if (account.cancelFailed) const _ErrorText(kScheduledCancelFailed),
        ],
        actions: <NoticeAction>[
          NoticeAction(
            kScheduledCancel,
            busy ? null : account.cancelScheduledDeletion,
            key: kScheduledCancelKey,
          ),
          NoticeAction(
            kScheduledNow,
            busy ? null : account.openDelete,
            key: kScheduledNowKey,
            style: PixelPanelStyle.danger,
          ),
        ],
      ),
    );
  }
}
