/// Aviso em tela cheia quando a conta precisa de uma ação do jogador (M4-T4 e M4-T34, docs/05 §4.5 e
/// §4.8). Os avisos têm ordem: o da sessão vem antes dos da conta. Um aviso novo da abertura entra
/// como mais uma fonte nesta lista ([AuthGate._overlay]).
///
/// Mesmo desenho dos estados terminais do hub (`TerminalScreen`, §4.3): opaca, engole todo toque,
/// só texto e `PixelPanel`, região "viva" para leitor de tela. O conteúdo de baixo (lobby, mesa) fica
/// montado; só não recebe toque.
library;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../features/profile/account_panel.dart' show linkErrorText;
import '../pixel/pixel.dart';
import 'account_controller.dart';
import 'account_screens.dart';
import 'auth_session.dart';

/// Textos (docs/05 §4.5, PT-BR originais).
const String kSessionLostTitle = 'Sessão encerrada';
const String kSessionLostText =
    'Não deu para manter a sessão neste aparelho. Se a conta estiver salva no '
    'perfil da loja, ela volta. Senão, abrimos uma conta nova, sem as fichas da '
    'anterior.';
const String kSessionLostAction = 'CONTINUAR';
const String kAccountBannedTitle = 'Conta suspensa';
const String kAccountBannedText = 'Esta conta está suspensa e não pode jogar.';
const String kGuestLimitTitle = 'Muitas contas novas';
const String kGuestLimitText =
    'Esta rede abriu contas novas demais hoje. Tente de novo mais tarde ou em outra rede.';
const String kGuestLimitAction = 'TENTAR DE NOVO';

const Key kAuthNoticeKey = Key('auth-notice');
const Key kAuthNoticeActionKey = Key('auth-notice-action');

/// Põe o aviso por cima de [child] quando a [session] pede uma ação do jogador.
class AuthGate extends StatelessWidget {
  const AuthGate({
    super.key,
    required this.session,
    required this.child,
    this.onSessionRenewed,
    this.account,
  });

  final AuthSession session;
  final Widget child;

  /// Vínculo, conflito e exclusão (M4-T34); `null` sem servidor de conta.
  final AccountController? account;

  /// Chamado depois de o jogador confirmar o aviso e a conta nova existir (ou falhar): o app
  /// reconecta o hub sem esperar o backoff.
  final VoidCallback? onSessionRenewed;

  @override
  Widget build(BuildContext context) {
    final account = this.account;
    return ListenableBuilder(
      listenable: account == null
          ? session
          : Listenable.merge(<Listenable>[session, account]),
      builder: (context, _) {
        final overlay = _overlay();
        return Stack(
          children: <Widget>[
            Positioned.fill(child: child),
            if (overlay != null) Positioned.fill(child: overlay),
          ],
        );
      },
    );
  }

  Widget? _overlay() => _sessionOverlay() ?? _accountOverlay();

  Widget? _sessionOverlay() {
    final receipt = session.deletionReceipt;
    if (session.status == AuthStatus.deleted && receipt != null) {
      return DeletedScreen(
        receipt: receipt,
        onStartOver: () async {
          await session.startOver();
          onSessionRenewed?.call();
        },
      );
    }
    final notice = _noticeFor(session);
    if (notice == null) return null;
    return AuthNoticeScreen(
      title: notice.title,
      text: notice.text,
      action: notice.action,
      onAction: notice.action == null
          ? null
          : () async {
              await notice.run(session);
              onSessionRenewed?.call();
            },
    );
  }

  Widget? _accountOverlay() {
    final account = this.account;
    if (account == null) return null;
    if (account.deleteStage != DeleteStage.closed) {
      return DeleteAccountScreen(account: account);
    }
    final scheduled = account.scheduledDeletion;
    if (scheduled != null) {
      return ScheduledDeletionScreen(account: account, scheduledFor: scheduled);
    }
    final conflict = account.conflict;
    if (conflict != null) {
      return ConflictScreen(account: account, conflict: conflict);
    }
    if (account.savePrompt) {
      return SavePromptScreen(
        account: account,
        error: linkErrorText(account),
      );
    }
    return null;
  }

  _Notice? _noticeFor(AuthSession session) {
    switch (session.status) {
      case AuthStatus.sessionLost:
        return _Notice(
          kSessionLostTitle,
          kSessionLostText,
          kSessionLostAction,
          (s) => s.acknowledgeSessionLost(),
        );
      case AuthStatus.blocked:
        if (session.block == AuthBlock.banned) {
          return const _Notice(kAccountBannedTitle, kAccountBannedText);
        }
        return _Notice(
          kGuestLimitTitle,
          kGuestLimitText,
          kGuestLimitAction,
          (s) => s.retryBlocked(),
        );
      case AuthStatus.starting:
      case AuthStatus.signedIn:
      case AuthStatus.signedOut:
      case AuthStatus.deleted:
        return null;
    }
  }
}

class _Notice {
  const _Notice(this.title, this.text, [this.action, this._run]);

  final String title;
  final String text;
  final String? action;
  final Future<void> Function(AuthSession)? _run;

  Future<void> run(AuthSession session) =>
      _run?.call(session) ?? Future.value();
}

/// Um botão de um aviso de tela cheia.
class NoticeAction {
  const NoticeAction(
    this.label,
    this.onTap, {
    this.key,
    this.style = PixelPanelStyle.primary,
  });

  final String label;

  /// `null` desliga o botão.
  final VoidCallback? onTap;
  final Key? key;
  final PixelPanelStyle style;
}

class AuthNoticeScreen extends StatelessWidget {
  const AuthNoticeScreen({
    super.key,
    required this.title,
    required this.text,
    this.action,
    this.onAction,
    this.body = const <Widget>[],
    this.actions = const <NoticeAction>[],
  });

  final String title;
  final String text;

  /// Atalho para um único botão principal.
  final String? action;
  final VoidCallback? onAction;

  /// Entre o texto e os botões.
  final List<Widget> body;
  final List<NoticeAction> actions;

  @override
  Widget build(BuildContext context) {
    final buttons = <NoticeAction>[
      if (action != null && onAction != null)
        NoticeAction(action!, onAction, key: kAuthNoticeActionKey),
      ...actions,
    ];
    final interactive = buttons.isNotEmpty || body.isNotEmpty;
    // `Listener` opaco: o toque fora do botão para aqui.
    return Listener(
      behavior: HitTestBehavior.opaque,
      child: ColoredBox(
        key: kAuthNoticeKey,
        color: LimiarColors.felt900,
        child: SafeArea(
          child: Center(
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(24),
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: kMaxContentWidthDp),
                child: Semantics(
                  liveRegion: true,
                  container: true,
                  label: '$title. $text',
                  excludeSemantics: !interactive,
                  child: PixelPanel(
                    style: PixelPanelStyle.sheet,
                    paddingAp: Spacing.s4,
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: <Widget>[
                        Text(
                          title,
                          textAlign: TextAlign.center,
                          style: LimiarText.title,
                        ),
                        const SizedBox(height: 16),
                        Text(
                          text,
                          textAlign: TextAlign.center,
                          style: LimiarText.body,
                        ),
                        if (body.isNotEmpty) ...<Widget>[
                          const SizedBox(height: 16),
                          ...body,
                        ],
                        for (var i = 0; i < buttons.length; i++) ...<Widget>[
                          SizedBox(height: i == 0 ? 24 : 12),
                          NoticeButton(action: buttons[i]),
                        ],
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class NoticeButton extends StatelessWidget {
  const NoticeButton({super.key, required this.action});

  final NoticeAction action;

  @override
  Widget build(BuildContext context) {
    final enabled = action.onTap != null;
    final style = enabled ? action.style : PixelPanelStyle.disabled;
    return Semantics(
      button: true,
      enabled: enabled,
      label: action.label,
      excludeSemantics: true,
      child: GestureDetector(
        key: action.key,
        behavior: HitTestBehavior.opaque,
        onTap: action.onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: PixelPanel(
            style: style,
            paddingAp: Spacing.s3,
            child: Center(
              widthFactor: 1,
              heightFactor: 1,
              child: Text(
                action.label,
                textAlign: TextAlign.center,
                style: LimiarText.button.copyWith(color: style.onFill),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
