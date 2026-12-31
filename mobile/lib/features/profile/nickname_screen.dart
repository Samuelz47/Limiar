/// Tela Meu nick (`docs/05` §4.2, S1-T15): escolher, trocar ou tirar o nick. O app só confere o
/// formato; aceitar, recusar e a espera entre trocas são do servidor (`03` §3.10.2).
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../../core/social/social_api.dart';
import '../../core/social/social_invites.dart';
import '../../core/social/social_store.dart';
import '../../core/time/server_clock.dart';
import '../friends/friends_parts.dart';
import '../friends/friends_texts.dart';
import '../lobby/clareira.dart';
import '../shop/clareira_kit.dart';
import 'nickname_texts.dart';

class NicknameScreen extends ConsumerStatefulWidget {
  const NicknameScreen({
    super.key,
    required this.generatedName,
    required this.nickname,
    required this.nextChangeAt,
    required this.clock,
    required this.onCancel,
    required this.onSaved,
    this.avatarSku,
    this.onClick,
    this.canHandleBack,
  });

  /// `displayName` do `/api/me`: o nome que a mesa pública mostra.
  final String generatedName;

  /// Nick atual; `null` sem nick.
  final String? nickname;

  /// Epoch ms do servidor; `null` se o jogador nunca escolheu um nick.
  final int? nextChangeAt;
  final ServerClock clock;
  final VoidCallback onCancel;

  /// O servidor confirmou o nick novo ou a volta ao nome gerado.
  final VoidCallback onSaved;
  final String? avatarSku;
  final VoidCallback? onClick;

  /// `false` enquanto houver algo por cima: o voltar do sistema não é desta tela.
  final bool Function()? canHandleBack;

  @override
  ConsumerState<NicknameScreen> createState() => _NicknameScreenState();
}

class _NicknameScreenState extends ConsumerState<NicknameScreen> {
  late final _NickController _input = _NickController(text: widget.nickname);
  final GlobalKey _rulesKey = GlobalKey();
  Timer? _tick;
  String? _error;
  late String _typed = _input.text;
  bool _accepted = false;
  bool _confirming = false;

  /// O servidor pediu o aceite (`RULES_REQUIRED`) quando o app achava que já havia um.
  bool _rulesAsked = false;

  bool get _needsRules =>
      _rulesAsked || (widget.nickname == null && widget.nextChangeAt == null);

  /// Quanto falta para poder trocar, sempre recalculado contra o relógio do servidor.
  Duration get _left {
    final at = widget.nextChangeAt;
    if (at == null) return Duration.zero;
    final ms = at - widget.clock.serverNowAcrossSuspendMs();
    return Duration(milliseconds: ms > 0 ? ms : 0);
  }

  @override
  void initState() {
    super.initState();
    _input.addListener(_onTyped);
    // só redesenha: o tempo que falta vem do relógio do servidor
    _tick = Timer.periodic(const Duration(seconds: 15), (_) {
      if (widget.nextChangeAt != null) setState(() {});
    });
  }

  @override
  void dispose() {
    _tick?.cancel();
    _input.dispose();
    super.dispose();
  }

  /// O erro é do texto que foi enviado: ao mudar o campo, ele sai e devolve a altura.
  void _onTyped() {
    if (_typed == _input.text) return;
    _typed = _input.text;
    if (_error != null) setState(() => _error = null);
  }

  VoidCallback _clicking(VoidCallback action) => () {
    widget.onClick?.call();
    action();
  };

  void _back() =>
      _confirming ? setState(() => _confirming = false) : widget.onCancel();

  void _save() {
    final nickname = _input.text.trim();
    if (!hasValidNicknameFormat(nickname)) {
      setState(() => _error = socialErrorText(SocialFailure.nicknameInvalid));
    } else if (_needsRules && !_accepted) {
      setState(() => _error = socialErrorText(SocialFailure.rulesRequired));
      _showRules();
    } else {
      unawaited(_send(nickname));
    }
  }

  void _showRules() {
    FocusManager.instance.primaryFocus?.unfocus();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      final rules = _rulesKey.currentContext;
      if (rules != null) unawaited(Scrollable.ensureVisible(rules));
    });
  }

  /// `null` volta ao nome gerado. Recusa ou falha de rede deixa o campo como está.
  Future<void> _send(String? nickname) async {
    final before = ref.read(socialStoreProvider);
    if (before.busy) return;
    setState(() {
      _confirming = false;
      _error = null;
    });
    if (!before.ready) {
      setState(
        () => _error = socialErrorText(SocialFailure.sessionUnavailable),
      );
      return;
    }
    final saved = await ref
        .read(socialStoreProvider.notifier)
        .setNickname(
          nickname,
          rulesAccepted: nickname != null && _needsRules ? true : null,
        );
    if (!mounted) return;
    if (saved) {
      widget.onSaved();
      return;
    }
    final failure = ref.read(socialStoreProvider).actionError?.failure;
    final askRules = failure == SocialFailure.rulesRequired;
    setState(() {
      _error = failure == null ? kActionFailed : socialErrorText(failure);
      if (askRules) {
        _rulesAsked = true;
        _accepted = false;
      }
    });
    if (askRules) _showRules();
  }

  @override
  Widget build(BuildContext context) {
    final busy = ref.watch(socialStoreProvider.select((s) => s.busy));
    final left = _left;
    final synced = widget.clock.isSynced;
    // sem relógio do servidor, o app não segura o botão: quem recusa é o servidor
    final waiting = left > Duration.zero && synced;
    final keyboard = MediaQuery.viewInsetsOf(context).bottom;
    final error = _error;
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && (widget.canHandleBack?.call() ?? true)) _back();
      },
      child: Stack(
        fit: StackFit.expand,
        children: <Widget>[
          const ColoredBox(color: Clareira.night),
          const Scenery(scene: 'forest'),
          Padding(
            padding: EdgeInsets.only(bottom: keyboard),
            child: SafeArea(
              child: ContentWidth(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: <Widget>[
                    ColoredBox(
                      color: Clareira.night.withAlpha(0xAE),
                      child: SceneBar(
                        title: 'Meu nick',
                        onBack: _clicking(_back),
                      ),
                    ),
                    Expanded(
                      child: SingleChildScrollView(
                        padding: const EdgeInsets.fromLTRB(16, 12, 16, 12),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: <Widget>[
                            // com o teclado aberto, a altura é do campo
                            if (keyboard == 0) ...<Widget>[
                              Center(
                                child: PixelImage(
                                  portraitAsset(widget.avatarSku),
                                  width: 80,
                                  height: 80,
                                ),
                              ),
                              const SizedBox(height: 12),
                            ],
                            _field(left, synced),
                            if (_needsRules) ...<Widget>[
                              const SizedBox(height: 12),
                              _rules(),
                            ],
                            if (widget.nickname != null) ...<Widget>[
                              const SizedBox(height: 12),
                              _button(
                                kUseGenerated,
                                busy
                                    ? null
                                    : () => setState(() => _confirming = true),
                                plain: true,
                              ),
                            ],
                          ],
                        ),
                      ),
                    ),
                    // fora da rolagem: o erro e os botões ficam sempre acima do teclado
                    ColoredBox(
                      color: Clareira.night.withAlpha(0xCC),
                      child: Padding(
                        padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: <Widget>[
                            if (error != null) ...<Widget>[
                              SceneNotice(
                                text: error,
                                textKey: const Key('nickname-error'),
                                style: PixelPanelStyle.danger,
                              ),
                              const SizedBox(height: 8),
                            ],
                            Row(
                              children: <Widget>[
                                Expanded(
                                  child: _button(
                                    'Cancelar',
                                    widget.onCancel,
                                    plain: true,
                                  ),
                                ),
                                const SizedBox(width: 8),
                                Expanded(
                                  child: _button(
                                    busy ? 'Salvando...' : 'Salvar nick',
                                    busy || waiting ? null : _save,
                                  ),
                                ),
                              ],
                            ),
                          ],
                        ),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
          if (_confirming)
            ClareiraPopup(
              title: '$kUseGenerated?',
              closeKey: const Key('nickname-popup-close'),
              closeOnVeil: true,
              onClose: _clicking(_back),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[
                  DigitText(
                    useGeneratedText(widget.generatedName),
                    style: _bodyStyle,
                  ),
                  const SizedBox(height: 10),
                  _button('Usar nome gerado', () => unawaited(_send(null))),
                  const SizedBox(height: 10),
                  _button('Manter o nick', _back, plain: true),
                ],
              ),
            ),
        ],
      ),
    );
  }

  Widget _field(Duration left, bool synced) => ClareiraFrame(
    padding: const EdgeInsets.all(12),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        Text(
          kNicknameQuestion,
          textAlign: TextAlign.center,
          style: _bodyStyle.copyWith(color: Clareira.title),
        ),
        const SizedBox(height: 8),
        CodeField(
          controller: _input,
          label: 'Novo nick',
          inputKey: const Key('nickname-input'),
          maxLength: 16,
          capitalization: TextCapitalization.none,
          action: TextInputAction.done,
          style: LimiarText.body.copyWith(fontSize: 20, color: Clareira.title),
        ),
        const SizedBox(height: 6),
        DigitText(kNicknameHint, style: _smallStyle),
        if (left > Duration.zero) ...<Widget>[
          const SizedBox(height: 8),
          DigitText(
            nicknameWaitText(widget.nextChangeAt!, synced ? left : null),
            key: const Key('nickname-wait'),
            style: _bodyStyle.copyWith(color: Clareira.gold),
          ),
        ],
        const SizedBox(height: 8),
        DigitText(
          nicknameScopeText(widget.generatedName),
          key: const Key('nickname-scope'),
          style: _bodyStyle,
        ),
      ],
    ),
  );

  Widget _rules() => ClareiraFrame(
    key: _rulesKey,
    padding: const EdgeInsets.fromLTRB(12, 12, 12, 4),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        Semantics(
          header: true,
          child: Text(
            kRulesTitle,
            style: _bodyStyle.copyWith(color: Clareira.title),
          ),
        ),
        for (final rule in kRulesSummary)
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: <Widget>[
                const Padding(
                  padding: EdgeInsets.only(top: 7, right: 8),
                  child: SizedBox.square(
                    dimension: 6,
                    child: ColoredBox(color: Clareira.gold),
                  ),
                ),
                Expanded(child: Text(rule, style: _bodyStyle)),
              ],
            ),
          ),
        const SizedBox(height: 4),
        _AcceptBox(
          value: _accepted,
          onTap: _clicking(
            () => setState(() {
              _accepted = !_accepted;
              _error = null;
            }),
          ),
        ),
      ],
    ),
  );

  static final TextStyle _bodyStyle = LimiarText.body.copyWith(
    color: Clareira.cream,
  );
  static final TextStyle _smallStyle = LimiarText.body.copyWith(
    fontSize: 14,
    color: Clareira.mist,
  );

  Widget _button(String label, VoidCallback? onTap, {bool plain = false}) =>
      StoneButton(
        label: label,
        kind: plain ? StoneKind.plain : StoneKind.primary,
        onTap: onTap == null ? null : _clicking(onTap),
      );
}

/// Os algarismos do nick em Silkscreen, como no resto do app: no Pixelify, o 5 se lê "S".
class _NickController extends TextEditingController {
  _NickController({super.text});

  static final RegExp _runs = RegExp('[0-9]+|[^0-9]+');

  @override
  TextSpan buildTextSpan({
    required BuildContext context,
    TextStyle? style,
    required bool withComposing,
  }) => TextSpan(
    style: style,
    children: <TextSpan>[
      for (final m in _runs.allMatches(text))
        TextSpan(
          text: m[0],
          style: style != null && m[0]!.startsWith(RegExp('[0-9]'))
              ? LimiarText.digitsIn(style)
              : null,
        ),
    ],
  );
}

/// Caixa de aceite: a linha inteira é a área de toque.
class _AcceptBox extends StatelessWidget {
  const _AcceptBox({required this.value, required this.onTap});

  final bool value;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => Semantics(
    checked: value,
    label: kRulesAccept,
    onTap: onTap,
    excludeSemantics: true,
    child: GestureDetector(
      key: const Key('nickname-rules'),
      behavior: HitTestBehavior.opaque,
      onTap: onTap,
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
        child: Row(
          children: <Widget>[
            Container(
              width: 24,
              height: 24,
              padding: const EdgeInsets.all(4),
              decoration: BoxDecoration(
                color: const Color(0xFF031A14),
                border: Border.all(color: Clareira.gold, width: 2),
              ),
              child: value ? const ColoredBox(color: Clareira.gold) : null,
            ),
            const SizedBox(width: 10),
            Expanded(
              child: Text(
                kRulesAccept,
                style: LimiarText.body.copyWith(color: Clareira.title),
              ),
            ),
          ],
        ),
      ),
    ),
  );
}
