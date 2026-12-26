/// Telas da idade na abertura (M4-T43, `docs/05` §4.9.1 e §4.9.2). Enquanto a checagem não libera, o
/// jogo **não é montado**: a espera ou o bloqueio ficam no lugar dele. Só `PixelPanel`, texto e tokens.
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../auth/auth_gate.dart';
import '../pixel/pixel.dart';
import 'age_controller.dart';

/// Textos (PT-BR originais).
const String kAgeWaitText = 'Conferindo sua idade com a loja…';
const String kAgeSkipAction = 'ENTRAR SEM CONFIRMAR';
const String kAgeBackAction = 'VOLTAR';
const String kAgeBlockTitle = 'Só para maiores de 18 anos';
const String kAgeBlockText =
    'A loja deste aparelho informou que quem usa esta conta tem menos de 18 '
    'anos. Por isso o Limiar não abre aqui.';
const String kAgeApplePathText =
    'Ajustes > seu nome > Informações Pessoais > Faixa etária para Apps';
const String kAgeRecheckAction = 'CONFERIR DE NOVO';
const String kAgeSupportEmail = 'mastsoftware.contato@gmail.com';
const String kAgeCopyEmailAction = 'COPIAR E-MAIL';
const String kAgeCodeLabel = 'Código da conta';
const String kAgeGuardianText =
    'Um responsável pode pedir a exclusão desta conta por esse e-mail.';
const String kAgeCopyCodeAction = 'COPIAR CÓDIGO';
const String kAgeCopiedAction = 'COPIADO';

String ageContestText({required bool isApple}) =>
    'Se a idade estiver errada, corrija na sua conta '
    '${isApple ? 'Apple' : 'Google'} e toque em $kAgeRecheckAction. Só a loja '
    'muda essa informação. Para ajuda ou para excluir a conta, escreva para '
    '$kAgeSupportEmail.';

const Key kAgeWaitKey = Key('age-wait');
const Key kAgeSkipKey = Key('age-skip');
const Key kAgeBlockKey = Key('age-block');
const Key kAgeRecheckKey = Key('age-recheck');
const Key kAgeCopyEmailKey = Key('age-copy-email');
const Key kAgeCopyCodeKey = Key('age-copy-code');

class AgeGate extends StatefulWidget {
  const AgeGate({
    super.key,
    required this.age,
    required this.isApple,
    required this.child,
    this.accountCode,
    this.accountChanges,
  });

  final AgeController age;

  /// Muda o nome da conta e o caminho dos Ajustes na tela de bloqueio.
  final bool isApple;

  /// Código da conta guardada **no aparelho**, sem falar com o servidor.
  final Future<String?> Function()? accountCode;

  /// Avisa quando a conta do aparelho muda: um pedido já em voo pode gravá-la com o bloqueio na tela.
  final Listenable? accountChanges;

  final Widget child;

  @override
  State<AgeGate> createState() => _AgeGateState();
}

class _AgeGateState extends State<AgeGate> {
  @override
  void initState() {
    super.initState();
    // Depois do 1º quadro: a loja pode precisar da janela do app para abrir a tela dela.
    WidgetsBinding.instance.addPostFrameCallback((_) => widget.age.start());
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: widget.age,
      builder: (context, _) {
        final age = widget.age;
        if (age.entered) return widget.child;
        final blocked = age.stage == AgeStage.blocked;
        final wait = age.wait;
        if (blocked && wait == null) {
          return AgeBlockScreen(
            isApple: widget.isApple,
            accountCode: widget.accountCode,
            accountChanges: widget.accountChanges,
            onRecheck: age.recheck,
          );
        }
        return AgeWaitScreen(
          wait: wait ?? AgeWait.silent,
          action: blocked ? kAgeBackAction : kAgeSkipAction,
          onAction: age.skipWait,
        );
      },
    );
  }
}

class AgeWaitScreen extends StatelessWidget {
  const AgeWaitScreen({
    super.key,
    required this.wait,
    required this.action,
    required this.onAction,
  });

  final AgeWait wait;
  final String action;
  final VoidCallback onAction;

  @override
  Widget build(BuildContext context) {
    return ColoredBox(
      key: kAgeWaitKey,
      color: LimiarColors.felt900,
      child: wait == AgeWait.silent
          ? const SizedBox.expand()
          : SafeArea(
              child: Center(
                child: SingleChildScrollView(
                  padding: const EdgeInsets.all(24),
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(
                      maxWidth: kMaxContentWidthDp,
                    ),
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: <Widget>[
                        Semantics(
                          liveRegion: true,
                          child: Text(
                            kAgeWaitText,
                            textAlign: TextAlign.center,
                            style: LimiarText.body,
                          ),
                        ),
                        if (wait == AgeWait.skippable) ...<Widget>[
                          const SizedBox(height: 24),
                          NoticeButton(
                            action: NoticeAction(
                              action,
                              onAction,
                              key: kAgeSkipKey,
                              style: PixelPanelStyle.button,
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                ),
              ),
            ),
    );
  }
}

class AgeBlockScreen extends StatefulWidget {
  const AgeBlockScreen({
    super.key,
    required this.isApple,
    required this.onRecheck,
    this.accountCode,
    this.accountChanges,
  });

  final bool isApple;
  final VoidCallback onRecheck;
  final Future<String?> Function()? accountCode;

  /// Avisa quando a conta do aparelho muda: um pedido já em voo pode gravá-la com o bloqueio na tela.
  final Listenable? accountChanges;

  @override
  State<AgeBlockScreen> createState() => _AgeBlockScreenState();
}

class _AgeBlockScreenState extends State<AgeBlockScreen> {
  String? _code;
  String? _copied;

  @override
  void initState() {
    super.initState();
    widget.accountChanges?.addListener(_readCode);
    unawaited(_readCode());
  }

  @override
  void dispose() {
    widget.accountChanges?.removeListener(_readCode);
    super.dispose();
  }

  Future<void> _readCode() async {
    final code = await widget.accountCode?.call();
    if (mounted && code != _code) setState(() => _code = code);
  }

  void _copy(String text) {
    unawaited(Clipboard.setData(ClipboardData(text: text)));
    setState(() => _copied = text);
  }

  Widget _text(String text, TextStyle style) => Padding(
    padding: const EdgeInsets.only(bottom: 12),
    child: Text(text, textAlign: TextAlign.center, style: style),
  );

  @override
  Widget build(BuildContext context) {
    final code = _code;
    return KeyedSubtree(
      key: kAgeBlockKey,
      child: AuthNoticeScreen(
        title: kAgeBlockTitle,
        text: kAgeBlockText,
        body: <Widget>[
          _text(ageContestText(isApple: widget.isApple), LimiarText.body),
          if (widget.isApple) _text(kAgeApplePathText, LimiarText.body),
          if (code != null) ...<Widget>[
            _text(kAgeCodeLabel, LimiarText.label),
            _text(code, LimiarText.caption),
            _text(kAgeGuardianText, LimiarText.body),
            NoticeButton(
              action: NoticeAction(
                _copied == code ? kAgeCopiedAction : kAgeCopyCodeAction,
                () => _copy(code),
                key: kAgeCopyCodeKey,
                style: PixelPanelStyle.button,
              ),
            ),
          ],
        ],
        actions: <NoticeAction>[
          NoticeAction(
            kAgeRecheckAction,
            widget.onRecheck,
            key: kAgeRecheckKey,
          ),
          NoticeAction(
            _copied == kAgeSupportEmail
                ? kAgeCopiedAction
                : kAgeCopyEmailAction,
            () => _copy(kAgeSupportEmail),
            key: kAgeCopyEmailKey,
            style: PixelPanelStyle.button,
          ),
        ],
      ),
    );
  }
}
