/// Aviso em tela cheia quando a sessão guest precisa de uma ação do jogador (M4-T4, docs/05 §4.5).
///
/// Mesmo desenho dos estados terminais do hub (`TerminalScreen`, §4.3): opaca, engole todo toque,
/// só texto e `PixelPanel`, região "viva" para leitor de tela. O conteúdo de baixo (lobby, mesa) fica
/// montado; só não recebe toque.
library;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../pixel/pixel.dart';
import 'auth_session.dart';

/// Textos (docs/05 §4.5, PT-BR originais).
const String kSessionLostTitle = 'Sessão encerrada';
const String kSessionLostText =
    'Não deu para manter sua conta neste aparelho. Vamos abrir uma conta nova. '
    'As fichas da conta anterior não passam para ela.';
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
  });

  final AuthSession session;
  final Widget child;

  /// Chamado depois de o jogador confirmar o aviso e a conta nova existir (ou falhar): o app
  /// reconecta o hub sem esperar o backoff.
  final VoidCallback? onSessionRenewed;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: session,
      builder: (context, _) {
        final notice = _noticeFor(session);
        return Stack(
          children: <Widget>[
            Positioned.fill(child: child),
            if (notice != null)
              Positioned.fill(
                child: AuthNoticeScreen(
                  title: notice.title,
                  text: notice.text,
                  action: notice.action,
                  onAction: notice.action == null
                      ? null
                      : () async {
                          await notice.run(session);
                          onSessionRenewed?.call();
                        },
                ),
              ),
          ],
        );
      },
    );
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

class AuthNoticeScreen extends StatelessWidget {
  const AuthNoticeScreen({
    super.key,
    required this.title,
    required this.text,
    this.action,
    this.onAction,
  });

  final String title;
  final String text;
  final String? action;
  final VoidCallback? onAction;

  @override
  Widget build(BuildContext context) {
    final hasAction = action != null && onAction != null;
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
                  excludeSemantics: !hasAction,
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
                        if (hasAction) ...<Widget>[
                          const SizedBox(height: 24),
                          _ActionButton(label: action!, onTap: onAction!),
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

class _ActionButton extends StatelessWidget {
  const _ActionButton({required this.label, required this.onTap});

  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    const style = PixelPanelStyle.primary;
    return Semantics(
      button: true,
      label: label,
      excludeSemantics: true,
      child: GestureDetector(
        key: kAuthNoticeActionKey,
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: PixelPanel(
            style: style,
            paddingAp: Spacing.s3,
            child: Center(
              widthFactor: 1,
              heightFactor: 1,
              child: Text(
                label,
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
