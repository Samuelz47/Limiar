/// Tela Amigos (`docs/05` §4.12, S1-T8): turma, pedidos, código próprio com QR e bloqueados. Só mostra
/// o que o `GET /api/friends` devolveu e manda intenções pelo [SocialStore]; quem decide é o servidor.
/// Presença só de amigo, e só se o servidor informar. Não mostra saldo nem ranking de amigo (`03` §3.10.4).
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../../core/share/share_sheet.dart';
import '../../core/social/invite_link_store.dart';
import '../../core/social/room_models.dart';
import '../../core/social/room_store.dart';
import '../../core/social/social_api.dart';
import '../../core/social/social_invites.dart';
import '../../core/social/social_models.dart';
import '../../core/social/social_store.dart';
import '../lobby/clareira.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../shop/clareira_kit.dart';
import '../private_room/private_room.dart';
import 'friends_parts.dart';
import 'friends_texts.dart';

enum _View { friends, add, requests, blocked }

/// Janela de opções ou de confirmação sobre a tela.
class _Dialog {
  const _Dialog(this.title, this.text, this.actions);

  final String title;
  final String? text;
  final List<(String, VoidCallback)> actions;
}

class FriendsScreen extends ConsumerStatefulWidget {
  const FriendsScreen({
    super.key,
    required this.onBack,
    required this.onProfile,
    this.nickname,
    this.avatarSku,
    this.onClick,
    this.canHandleBack,
    this.share = openShareSheet,
  });

  final VoidCallback onBack;

  /// Abre o mesmo Perfil do lobby.
  final VoidCallback onProfile;

  /// Nick próprio (do `/api/me` ou o que acabou de ser salvo); `null` sem nick.
  final String? nickname;
  final String? avatarSku;
  final VoidCallback? onClick;

  /// `false` enquanto houver algo por cima: o voltar do sistema não é desta tela.
  final bool Function()? canHandleBack;
  final ShareText share;

  @override
  ConsumerState<FriendsScreen> createState() => _FriendsScreenState();
}

class _FriendsScreenState extends ConsumerState<FriendsScreen> {
  final TextEditingController _input = TextEditingController();
  _View _view = _View.friends;
  _Dialog? _dialog;
  bool _room = false;

  /// Última lista lida: fica na tela enquanto o store relê ou se a releitura falhar.
  FriendsSnapshot? _last;

  /// Código recém-trocado: vale até a lista ser relida, para nunca mostrar o antigo.
  String? _newCode;

  /// Resultado da última ação.
  String? _notice;
  bool _noticeIsError = false;

  SocialStore get _store => ref.read(socialStoreProvider.notifier);

  @override
  void initState() {
    super.initState();
    unawaited(
      Future<void>.microtask(() async {
        await _reload();
        if (mounted) _syncPendingRoom(ref.read(roomStoreProvider));
      }),
    );
  }

  @override
  void dispose() {
    _input.dispose();
    super.dispose();
  }

  Future<void> _reload() async {
    if (mounted) await _store.refresh();
  }

  void _onState(SocialState? previous, SocialState next) {
    // sessão ou idade ficaram prontas depois de a tela abrir
    if (next.pendingInvite != null &&
        !identical(next.pendingInvite, previous?.pendingInvite)) {
      final inWaitingRoom = ref.read(roomStoreProvider).room?.value != null;
      // SEC-S1-137 e SEC-S1-145: segura só se já estiver numa sala de espera;
      // se estava só na confirmação de outro link, volta a Amigos e mostra "Pedir amizade?".
      if (_room && !inWaitingRoom) {
        setState(() {
          _room = false;
          _dialog = null;
        });
      } else if (!_room && _dialog != null) {
        setState(() => _dialog = null);
      }
      _say(null); // o aviso de antes não é da confirmação que se abre
    }
    if (next.ready && !next.busy && next.friends == null) {
      unawaited(Future<void>.microtask(_reload));
    }
  }

  void _syncPendingRoom(RoomState next) {
    ref.read(inviteLinkStoreProvider.notifier).expireIfStale();
    final entry = ref.read(roomStoreProvider).pendingEntry;
    if (entry == null) return;
    final invites = next.invites;
    if (invites == null) {
      if (next.ready) {
        unawaited(ref.read(roomStoreProvider.notifier).refreshInvites());
      }
      return;
    }
    if (invites is AsyncData<List<RoomInvite>?>) {
      if (invites.value == null) {
        ref.read(roomStoreProvider.notifier).dismissEntry(entry);
        return;
      }
      if (_room || ref.read(roomStoreProvider.notifier).waitForCurrentRoom()) {
        return;
      }
      if (mounted) {
        setState(() {
          _dialog = null;
          _room = true;
        });
      }
    }
  }

  VoidCallback _clicking(VoidCallback action) => () {
    widget.onClick?.call();
    action();
  };

  void _say(String? text, {bool error = false}) => setState(() {
    _notice = text;
    _noticeIsError = error;
  });

  void _open(_View view) => setState(() {
    _view = view;
    _notice = null;
  });

  void _ask(_Dialog dialog) => setState(() => _dialog = dialog);

  void _closeDialog() => setState(() => _dialog = null);

  void _back() {
    final invite = ref.read(socialStoreProvider).pendingInvite;
    if (_dialog != null) {
      _closeDialog();
    } else if (invite != null && _last != null) {
      _dismiss(invite);
    } else if (_view != _View.friends) {
      _open(_View.friends);
    } else {
      widget.onBack();
    }
  }

  void _dismiss(PendingFriendInvite invite) {
    _store.dismissInvite(invite);
    _say(null);
  }

  /// Uma ação por vez. Recusa do servidor vira o aviso; `404` numa relação relê a lista, que mudou.
  Future<bool> _act<T>(
    Future<T?> Function(SocialStore store) action,
    String Function(T result) done,
  ) async {
    if (ref.read(socialStoreProvider).busy) return false;
    setState(() {
      _dialog = null;
      _notice = null;
    });
    final result = await action(_store);
    if (!mounted) return false;
    if (result != null && result != false) {
      _say(done(result));
      return true;
    }
    final failure = ref.read(socialStoreProvider).actionError?.failure;
    _say(
      failure == null ? kActionFailed : socialErrorText(failure),
      error: true,
    );
    if (failure == SocialFailure.notFound) await _reload();
    return false;
  }

  static String _requestText(FriendRequestStatus status) =>
      status == FriendRequestStatus.friends ? kNowFriends : kRequestSent;

  Future<void> _sendCode() async {
    final text = _input.text.trim();
    // link inteiro colado: passa pela mesma confirmação de um link aberto
    if (_store.receiveLink(text)) {
      _input.clear();
      _say(null);
      return;
    }
    if (await _act((s) => s.request(text), _requestText)) _input.clear();
  }

  Future<void> _paste() async {
    final data = await Clipboard.getData(Clipboard.kTextPlain);
    final text = data?.text?.trim();
    if (mounted && text != null && text.isNotEmpty) _input.text = text;
  }

  Future<void> _copy(String text, String done) async {
    await Clipboard.setData(ClipboardData(text: text));
    if (mounted) _say(done);
  }

  Future<void> _share(String code, Uri link) async {
    if (await widget.share(inviteMessage(code, link))) return;
    await _copy('$link', kShareFailed);
  }

  // janelas ---------------------------------------------------------------------------------------

  void _confirmRotate() => _ask(
    _Dialog('$kRotateCode?', kRotateText, <(String, VoidCallback)>[
      (
        kRotateCode,
        () => _act((s) => s.rotateCode(), (code) {
          _newCode = code;
          return kRotated;
        }),
      ),
    ]),
  );

  void _friendOptions(Friend f) {
    final name = nameOf(f.nickname);
    final target = SocialBlockTarget.friend(f.friendId);
    _ask(
      _Dialog(name, null, <(String, VoidCallback)>[
        if (f.muted != null &&
            ref.read(roomStoreProvider).invites?.value != null)
          (
            f.muted! ? 'Reativar avisos' : 'Silenciar convites',
            () async {
              _closeDialog();
              final ok = await ref
                  .read(roomStoreProvider.notifier)
                  .setMuted(f.friendId, muted: !f.muted!);
              if (!mounted) return;
              if (ok) {
                await _reload();
              } else {
                _say(kActionFailed, error: true);
              }
            },
          ),
        ('Remover amigo', () => _confirmRemove(f)),
        ('Bloquear', () => _confirmBlock(name, target)),
        ('Denunciar', () => _askReason(name, target)),
      ]),
    );
  }

  void _confirmRemove(Friend f) => _ask(
    _Dialog(
      'Remover amigo?',
      '${nameOf(f.nickname)} sai da sua turma, e você da dele. Ninguém recebe '
          'aviso.',
      <(String, VoidCallback)>[
        (
          'Remover',
          () => _act((s) => s.remove(f.friendId), (_) => 'Amizade removida.'),
        ),
      ],
    ),
  );

  void _confirmBlock(String name, SocialBlockTarget target) => _ask(
    _Dialog(
      'Bloquear?',
      'A amizade e os pedidos entre você e $name são apagados, sem aviso.',
      <(String, VoidCallback)>[
        (
          'Bloquear',
          () => _act((s) => s.block(target), (_) => 'Pessoa bloqueada.'),
        ),
        (
          'Bloquear e denunciar',
          () => _askReason(name, target, alsoBlock: target),
        ),
      ],
    ),
  );

  void _askReason(
    String name,
    SocialTarget target, {
    SocialBlockTarget? alsoBlock,
  }) => _ask(
    _Dialog(
      'Por que denunciar?',
      '$name não fica sabendo da denúncia.',
      <(String, VoidCallback)>[
        for (final MapEntry(key: reason, value: label)
            in kReportReasons.entries)
          (
            label,
            alsoBlock == null
                ? () => _act(
                    (s) => s.report(target, reason),
                    (_) => 'Denúncia enviada.',
                  )
                : () => _act(
                    (s) => s.block(alsoBlock, report: reason),
                    (_) => 'Pessoa bloqueada e denunciada.',
                  ),
          ),
      ],
    ),
  );

  void _incomingOptions(IncomingFriendRequest r) {
    final name = nameOf(r.nickname);
    final target = SocialBlockTarget.incoming(r);
    _ask(
      _Dialog(name, null, <(String, VoidCallback)>[
        ('Bloquear', () => _confirmBlock(name, target)),
        ('Denunciar', () => _askReason(name, target)),
      ]),
    );
  }

  void _blockedOptions(BlockedFriend b) {
    final name = nameOf(b.nickname);
    _ask(
      _Dialog(
        name,
        'Desbloquear não refaz a amizade.',
        <(String, VoidCallback)>[
          (
            'Desbloquear',
            () => _act(
              (s) => s.unblock(b.blockId),
              (_) => 'Pessoa desbloqueada.',
            ),
          ),
          ('Denunciar', () => _askReason(name, SocialTarget.block(b.blockId))),
        ],
      ),
    );
  }

  // telas -----------------------------------------------------------------------------------------

  @override
  Widget build(BuildContext context) {
    ref.listen(socialStoreProvider, _onState);
    ref.listen(roomStoreProvider, (previous, next) {
      if (previous?.room?.value != null && next.confirmedOutside) {
        ref.read(inviteLinkStoreProvider.notifier).expireIfStale();
        if (_room && ref.read(socialStoreProvider).pendingInvite != null) {
          setState(() {
            _room = false;
            _dialog = null;
          });
          return;
        }
      }
      _syncPendingRoom(next);
    });
    final state = ref.watch(socialStoreProvider);
    final friends = state.friends;
    if (friends is AsyncData<FriendsSnapshot?>) {
      _last = friends.value;
      _newCode = null;
    } else if (friends == null) {
      _last = null; // antes da 1ª leitura, ou outra conta
    }
    final data = _last;
    if (_room && data != null) {
      return PrivateRoomScreen(
        friends: data.friends,
        share: widget.share,
        onBack: () {
          ref.read(inviteLinkStoreProvider.notifier).expireIfStale();
          setState(() => _room = false);
        },
        canHandleBack: widget.canHandleBack,
        onClick: widget.onClick,
      );
    }
    final dialog = _dialog;
    final invite = data == null ? null : state.pendingInvite;
    final notice = _notice;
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
            // o teclado não cobre o campo do código
            padding: EdgeInsets.only(
              bottom: MediaQuery.viewInsetsOf(context).bottom,
            ),
            child: SafeArea(
              child: ContentWidth(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: <Widget>[
                    ColoredBox(
                      color: Clareira.night.withAlpha(0xAE),
                      child: SceneBar(
                        title: switch (_view) {
                          _View.friends => 'Amigos',
                          _View.add => 'Adicionar',
                          _View.requests => 'Pedidos',
                          _View.blocked => 'Bloqueados',
                        },
                        onBack: _clicking(_back),
                      ),
                    ),
                    if (notice != null && invite == null)
                      Padding(
                        padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
                        child: SceneNotice(
                          text: notice,
                          textKey: const Key('friends-notice'),
                          style: _noticeIsError
                              ? PixelPanelStyle.danger
                              : PixelPanelStyle.positive,
                        ),
                      ),
                    Expanded(
                      child: SingleChildScrollView(
                        key: ValueKey<_View>(_view),
                        padding: const EdgeInsets.fromLTRB(16, 12, 16, 16),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: data == null
                              ? _withoutData(state)
                              : <Widget>[
                                  if (friends is AsyncError) ..._stale(state),
                                  ...switch (_view) {
                                    _View.friends => _friends(data, state),
                                    _View.add => _add(data, state),
                                    _View.requests => _requests(data, state),
                                    _View.blocked => _blocked(data, state),
                                  },
                                ],
                        ),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
          if (dialog != null)
            _popup(
              title: dialog.title,
              text: dialog.text,
              onClose: _closeDialog,
              actions: <Widget>[
                for (final (label, action) in dialog.actions)
                  _button(label, state.busy ? null : action),
              ],
            )
          else if (invite != null)
            _popup(
              title: 'Pedir amizade?',
              text:
                  'Enviar um pedido para quem tem o código '
                  '${formatFriendCode(invite.code)}?',
              error: _noticeIsError ? notice : null,
              onClose: () => _dismiss(invite),
              actions: <Widget>[
                _button(
                  'Enviar pedido',
                  state.canConfirmInvite
                      ? () => _act((s) => s.confirmInvite(invite), _requestText)
                      : null,
                ),
                _button('Agora não', () => _dismiss(invite), plain: true),
              ],
            ),
        ],
      ),
    );
  }

  /// Carregando, erro na primeira leitura ou recurso desligado no servidor.
  List<Widget> _withoutData(SocialState state) {
    final error = state.friends?.error;
    if (state.unavailable) return <Widget>[_message(kFriendsUnavailable)];
    if (error == null || state.busy) return <Widget>[_message('Carregando...')];
    return <Widget>[
      _message(
        socialErrorText(
          error is SocialException ? error.failure : SocialFailure.server,
        ),
      ),
      const SizedBox(height: 12),
      _button('Tentar de novo', _reload),
    ];
  }

  List<Widget> _stale(SocialState state) => <Widget>[
    _message(kStaleList),
    const SizedBox(height: 8),
    _button('Atualizar', state.busy ? null : _reload),
    const SizedBox(height: 12),
  ];

  /// Sem nick, o servidor recusa pedir e aceitar: explica e leva ao Perfil.
  List<Widget> _nicknameCall() => widget.nickname != null
      ? const <Widget>[]
      : <Widget>[
          _message(kNicknameNeeded),
          const SizedBox(height: 8),
          _button('Ir para o Perfil', widget.onProfile),
          const SizedBox(height: 16),
        ];

  List<Widget> _friends(FriendsSnapshot data, SocialState state) {
    final nickname = widget.nickname;
    return <Widget>[
      ClareiraTap(
        key: const Key('friends-me'),
        label: '${nameOf(nickname)}. Ver meu perfil',
        onTap: _clicking(widget.onProfile),
        child: ClareiraFrame(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
          child: PersonRow(
            name: nameOf(nickname),
            detail: 'Ver meu perfil',
            avatarSku: widget.avatarSku,
            trailing: const ClareiraIcon('seta', size: 20),
          ),
        ),
      ),
      const SizedBox(height: 16),
      ..._nicknameCall(),
      if (nickname != null)
        RoomEntrance(onOpen: _clicking(() => setState(() => _room = true))),
      _pair(
        _button('Adicionar', () => _open(_View.add)),
        _button(
          data.incoming.isEmpty
              ? 'Pedidos'
              : 'Pedidos (${data.incoming.length})',
          () => _open(_View.requests),
        ),
      ),
      _heading('Minha turma'),
      _list(<Widget>[
        if (data.friends.isEmpty) _empty(kFriendsEmpty),
        for (final f in data.friends)
          PersonRow(
            name: nameOf(f.nickname),
            online: f.online,
            detail: f.previousNickname != null
                ? 'Antes: ${f.previousNickname}'
                : f.online == null
                ? 'Amigos desde ${dayText(f.since)}'
                : null,
            avatarSku: f.avatarSku,
            trailing: OptionsButton(
              name: nameOf(f.nickname),
              onTap: state.busy ? null : _clicking(() => _friendOptions(f)),
            ),
          ),
      ]),
      if (data.blocked.isNotEmpty) ...<Widget>[
        const SizedBox(height: 16),
        _button(
          'Bloqueados (${data.blocked.length})',
          () => _open(_View.blocked),
          plain: true,
        ),
      ],
    ];
  }

  List<Widget> _add(FriendsSnapshot data, SocialState state) {
    final raw = _newCode ?? data.code;
    final code = formatFriendCode(raw)!;
    final link = ref.read(socialServicesProvider)?.links.build(raw);
    return <Widget>[
      ClareiraFrame(
        padding: const EdgeInsets.all(12),
        child: Column(
          children: <Widget>[
            Text('Meu código', style: _bodyStyle),
            const SizedBox(height: 8),
            if (link != null) FriendQr(data: '$link', size: 190),
            const SizedBox(height: 8),
            FittedBox(
              fit: BoxFit.scaleDown,
              child: Text(
                code,
                key: const Key('friends-my-code'),
                maxLines: 1,
                style: LimiarText.button.copyWith(
                  fontSize: 22,
                  color: Clareira.title,
                ),
              ),
            ),
          ],
        ),
      ),
      if (link != null) ...<Widget>[
        const SizedBox(height: 12),
        LobbyButton(
          label: 'COMPARTILHAR',
          style: PixelPanelStyle.primary,
          onTap: _clicking(() => unawaited(_share(code, link))),
        ),
      ],
      const SizedBox(height: 8),
      _pair(
        _button(
          'Copiar código',
          () => unawaited(_copy(code, 'Código copiado.')),
        ),
        _button(
          'Copiar link',
          link == null
              ? null
              : () => unawaited(_copy('$link', 'Link copiado.')),
        ),
      ),
      const SizedBox(height: 8),
      _button(kRotateCode, state.busy ? null : _confirmRotate, plain: true),
      _heading('Tenho um código'),
      ..._nicknameCall(),
      CodeField(
        controller: _input,
        onSubmit: () {
          if (!state.busy) unawaited(_sendCode());
        },
      ),
      const SizedBox(height: 8),
      _pair(
        _button('Colar', () => unawaited(_paste()), plain: true),
        _button(
          'Enviar pedido',
          state.busy ? null : () => unawaited(_sendCode()),
        ),
      ),
    ];
  }

  List<Widget> _requests(FriendsSnapshot data, SocialState state) => <Widget>[
    ..._nicknameCall(),
    _heading('Recebidos', first: true),
    _list(<Widget>[
      if (data.incoming.isEmpty) _empty(kNoIncoming),
      for (final r in data.incoming)
        Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: <Widget>[
              PersonRow(
                name: nameOf(r.nickname),
                detail: r.similarToFriend
                    ? kSimilarNickname
                    : 'Quer ser seu amigo',
                avatarSku: r.avatarSku,
                trailing: OptionsButton(
                  name: nameOf(r.nickname),
                  onTap: state.busy
                      ? null
                      : _clicking(() => _incomingOptions(r)),
                ),
              ),
              _pair(
                _button(
                  'Recusar',
                  state.busy
                      ? null
                      : () => _act(
                          (s) => s.decline(r.requestId),
                          (_) => 'Pedido recusado.',
                        ),
                  plain: true,
                ),
                _button(
                  'Aceitar',
                  state.busy
                      ? null
                      : () => _act(
                          (s) => s.accept(r.requestId),
                          (_) => kNowFriends,
                        ),
                ),
              ),
            ],
          ),
        ),
    ]),
    _heading('Enviados'),
    _list(<Widget>[
      if (data.outgoing.isEmpty) _empty(kNoOutgoing),
      for (final r in data.outgoing)
        // sem nome nem retrato: ter o código não dá o perfil antes do aceite
        PersonRow(
          showAvatar: false,
          name: 'Aguardando',
          detail:
              'Enviado em ${dayText(r.createdAt)}, vence em '
              '${dayText(r.expiresAt)}',
          trailing: SizedBox(
            width: 112,
            child: _button(
              'Cancelar',
              state.busy
                  ? null
                  : () => _act(
                      (s) => s.cancel(r.requestId),
                      (_) => 'Pedido cancelado.',
                    ),
              plain: true,
            ),
          ),
        ),
    ]),
  ];

  List<Widget> _blocked(FriendsSnapshot data, SocialState state) => <Widget>[
    _list(<Widget>[
      if (data.blocked.isEmpty) _empty(kNoBlocked),
      for (final b in data.blocked)
        PersonRow(
          showAvatar: false,
          name: nameOf(b.nickname),
          detail: 'Desde ${dayText(b.since)}',
          trailing: OptionsButton(
            name: nameOf(b.nickname),
            onTap: state.busy ? null : _clicking(() => _blockedOptions(b)),
          ),
        ),
    ]),
  ];

  // peças -----------------------------------------------------------------------------------------

  static final TextStyle _bodyStyle = LimiarText.body.copyWith(
    color: Clareira.cream,
  );

  Widget _button(String label, VoidCallback? onTap, {bool plain = false}) =>
      StoneButton(
        label: label,
        kind: plain ? StoneKind.plain : StoneKind.primary,
        onTap: onTap == null ? null : _clicking(onTap),
      );

  Widget _pair(Widget a, Widget b) => Row(
    children: <Widget>[
      Expanded(child: a),
      const SizedBox(width: 8),
      Expanded(child: b),
    ],
  );

  Widget _heading(String text, {bool first = false}) => Padding(
    padding: EdgeInsets.only(top: first ? 0 : 20, bottom: 8),
    child: Semantics(
      header: true,
      child: Align(
        alignment: Alignment.centerLeft,
        // o título cai sobre a cachoeira do cenário: o fundo escuro garante a leitura
        child: ColoredBox(
          color: Clareira.night.withAlpha(0xCC),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
            child: Text(
              text.toUpperCase(),
              style: LimiarText.button.copyWith(color: Clareira.gold),
            ),
          ),
        ),
      ),
    ),
  );

  Widget _list(List<Widget> rows) => ClareiraFrame(
    padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        for (final (i, row) in rows.indexed) ...<Widget>[
          if (i > 0) const SizedBox(height: 1, child: _Line()),
          row,
        ],
      ],
    ),
  );

  Widget _empty(String text) => Padding(
    padding: const EdgeInsets.symmetric(vertical: 12),
    child: Text(text, textAlign: TextAlign.center, style: _bodyStyle),
  );

  Widget _message(String text) => ClareiraFrame(
    padding: const EdgeInsets.all(12),
    child: Semantics(liveRegion: true, child: _empty(text)),
  );

  Widget _popup({
    required String title,
    required String? text,
    required VoidCallback onClose,
    required List<Widget> actions,
    String? error,
  }) => ClareiraPopup(
    title: title,
    closeKey: const Key('friends-popup-close'),
    closeOnVeil: true,
    onClose: _clicking(onClose),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        if (text != null) DigitText(text, style: _bodyStyle),
        if (error != null) ...<Widget>[
          const SizedBox(height: 8),
          SceneNotice(
            text: error,
            textKey: const Key('friends-notice'),
            style: PixelPanelStyle.danger,
          ),
        ],
        for (final a in actions) ...<Widget>[const SizedBox(height: 10), a],
      ],
    ),
  );
}

class _Line extends StatelessWidget {
  const _Line();

  @override
  Widget build(BuildContext context) =>
      const ColoredBox(color: Color(0xFF58705B));
}
