import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/push/push_api.dart';
import '../../core/push/push_platform.dart';
import '../../core/push/push_store.dart';
import '../../core/scenery.dart';
import '../../core/share/share_sheet.dart';
import '../../core/social/invite_link_store.dart';
import '../../core/social/room_api.dart';
import '../../core/social/room_models.dart';
import '../../core/social/room_store.dart';
import '../../core/social/social_api.dart';
import '../../core/social/social_invites.dart';
import '../../core/social/social_models.dart';
import '../../core/social/social_store.dart';
import '../friends/friends_parts.dart';
import '../friends/friends_texts.dart';
import '../lobby/clareira.dart';
import '../lobby/rooms.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../shop/clareira_kit.dart';

part 'options.dart';

const _privacy =
    'Qualquer pessoa com o link pode entrar. Todos na sala veem seu nick e avatar.';
const _bots =
    'A mesa será completada com bots, que usam apelidos comuns como os dos jogadores.';

String _error(Object? error) {
  if (error is! RoomException) return kActionFailed;
  return switch (error.failure) {
    RoomFailure.suspended => socialErrorText(SocialFailure.suspended),
    RoomFailure.alreadyInRoom => 'Você já está em uma sala.',
    RoomFailure.seated => 'Saia da mesa para entrar na sala.',
    RoomFailure.notHost => 'Só o anfitrião pode fazer isso.',
    RoomFailure.disabled => 'As salas estão indisponíveis.',
    RoomFailure.roomBusy => 'Sala ocupada. Tente de novo.',
    RoomFailure.roomsFull => 'Todas as salas estão ocupadas. Tente mais tarde.',
    RoomFailure.roomFull => 'A sala está cheia.',
    RoomFailure.nicknameRequired => kNicknameNeeded,
    RoomFailure.rulesRequired => socialErrorText(SocialFailure.rulesRequired),
    RoomFailure.sameDevice => 'Outra conta deste aparelho já está na sala.',
    RoomFailure.blockedPresent =>
      'Há alguém que você bloqueou na sala. Quer entrar mesmo assim?',
    RoomFailure.notFound => 'Este convite acabou.',
    RoomFailure.rateLimited => socialErrorText(SocialFailure.rateLimited),
    RoomFailure.network => socialErrorText(SocialFailure.network),
    RoomFailure.sessionUnavailable => socialErrorText(
      SocialFailure.sessionUnavailable,
    ),
    RoomFailure.invalidRequest || RoomFailure.server => kActionFailed,
  };
}

/// GET /invites distingue uma lista vazia de salas desligadas (404).
class RoomEntrance extends ConsumerStatefulWidget {
  const RoomEntrance({super.key, required this.onOpen});
  final VoidCallback onOpen;
  @override
  ConsumerState<RoomEntrance> createState() => _EntranceState();
}

class _EntranceState extends ConsumerState<RoomEntrance> {
  late final AppLifecycleListener lifecycle;
  @override
  void initState() {
    super.initState();
    lifecycle = AppLifecycleListener(onResume: load);
    scheduleMicrotask(load);
  }

  void load() {
    if (!mounted) return;
    if (ref.read(pushServicesProvider) != null) {
      final active = ref.read(pushStoreProvider).permission != null;
      final push = ref.read(pushStoreProvider.notifier);
      if (active) unawaited(push.refresh());
    } else {
      unawaited(ref.read(roomStoreProvider.notifier).refreshInvites());
    }
  }

  @override
  void dispose() {
    lifecycle.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final s = ref.watch(roomStoreProvider);
    ref.listen(roomStoreProvider.select((s) => s.ready), (_, ready) {
      if (ready) scheduleMicrotask(load);
    });
    if (!s.ready) return const SizedBox.shrink();
    final invites = s.invites;
    if (invites == null || invites is AsyncData && invites.value == null) {
      return const SizedBox.shrink();
    }
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: invites.hasError
          ? Column(
              children: [
                _textPanel(_error(invites.error)),
                StoneButton(label: 'Atualizar convites', onTap: load),
              ],
            )
          : Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                LobbyButton(
                  label: 'Jogar com amigos',
                  style: PixelPanelStyle.primary,
                  onTap: widget.onOpen,
                ),
                if (invites.value!.isNotEmpty)
                  StoneButton(
                    label: 'Convites (${invites.value!.length})',
                    onTap: widget.onOpen,
                  ),
              ],
            ),
    );
  }
}

Widget _text(String value, {bool gold = false}) => Text(
  value,
  textAlign: TextAlign.center,
  style: (gold ? LimiarText.button : LimiarText.body).copyWith(
    color: gold ? Clareira.gold : Clareira.cream,
  ),
);
Widget _panel(List<Widget> children) => ClareiraFrame(
  padding: const EdgeInsets.all(12),
  child: Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    spacing: 8,
    children: children,
  ),
);
Widget _textPanel(String value) =>
    _panel([Semantics(liveRegion: true, child: _text(value))]);

Widget _check(String label, bool checked, VoidCallback? toggle) => Semantics(
  checked: checked,
  child: ClareiraTap(
    label: label,
    onTap: toggle,
    child: ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 48),
      child: Row(
        children: [
          Container(
            width: 24,
            height: 24,
            decoration: BoxDecoration(
              border: Border.all(color: Clareira.gold, width: 2),
              color: Clareira.night,
            ),
            padding: const EdgeInsets.all(4),
            child: checked ? const ColoredBox(color: Clareira.gold) : null,
          ),
          const SizedBox(width: 10),
          Flexible(child: _text(label)),
        ],
      ),
    ),
  ),
);

enum _Page { home, code, link, options, people }

class PrivateRoomScreen extends ConsumerStatefulWidget {
  const PrivateRoomScreen({
    super.key,
    required this.friends,
    required this.share,
    required this.onBack,
    this.canHandleBack,
    this.onClick,
  });
  final List<Friend> friends;
  final ShareText share;
  final VoidCallback onBack;
  final bool Function()? canHandleBack;
  final VoidCallback? onClick;
  @override
  ConsumerState<PrivateRoomScreen> createState() => _RoomScreenState();
}

class _RoomScreenState extends ConsumerState<PrivateRoomScreen> {
  final input = TextEditingController();
  late final AppLifecycleListener lifecycle;
  final scroll = ScrollController();
  bool bots = false;
  _Page page = _Page.home;
  String? notice;
  Widget? popup;
  RoomLinkEntry? _previewRequested;
  Timer? _poll;

  bool get _foreground {
    final status = WidgetsBinding.instance.lifecycleState;
    return status == null || status == AppLifecycleState.resumed;
  }

  void _scheduleRefresh(RoomState next, {bool retry = false}) {
    _poll?.cancel();
    final room = next.room?.value;
    if (!_foreground ||
        !next.ready ||
        !next.idle ||
        next.autoRefreshPaused ||
        room == null ||
        next.invites is AsyncData && next.invites?.value == null) {
      return;
    }
    if (retry && (widget.canHandleBack?.call() ?? true)) {
      unawaited(store.refresh());
      return;
    }
    _poll = Timer(Duration(milliseconds: room.refreshAfterMs), () {
      if (!mounted || !_foreground) return;
      if (!(widget.canHandleBack?.call() ?? true)) {
        _scheduleRefresh(state);
        return;
      }
      unawaited(store.refresh());
    });
  }

  RoomStore get store => ref.read(roomStoreProvider.notifier);
  RoomState get state => ref.read(roomStoreProvider);
  @override
  void initState() {
    super.initState();
    lifecycle = AppLifecycleListener(
      onStateChange: (status) {
        _poll?.cancel();
        if (status == AppLifecycleState.resumed && !state.autoRefreshPaused) {
          reload();
        }
      },
    );
    scheduleMicrotask(() async {
      if (!mounted || !_foreground) return;
      if (!state.autoRefreshPaused &&
          (state.pendingEntry == null || !state.confirmedOutside)) {
        await store.refresh();
      }
      if (!mounted) return;
      final entry = state.pendingEntry;
      // SEC-S1-134: link vindo do sistema só consulta /preview depois do toque em "Ver sala".
      if (entry is RoomLinkEntry &&
          !entry.fromSystemLink &&
          state.preview == null) {
        await _ensurePreview(entry);
      }
      if (!mounted || ref.read(pushServicesProvider) == null) return;
      final push = ref.read(pushStoreProvider);
      final id = push.openedInviteId;
      if (id != null &&
          state.invites?.value != null &&
          state.pendingEntry == null) {
        ref.read(pushStoreProvider.notifier).clearOpenedInvite(id);
        final invite = state.invites!.value!
            .where((i) => i.inviteId == id)
            .firstOrNull;
        if (invite == null) {
          say('Este convite acabou.');
        } else {
          store.prepareInvite(invite);
        }
      }
    });
  }

  void reload() {
    if (!mounted) return;
    unawaited(store.refreshInvites());
    unawaited(store.refresh());
  }

  @override
  void dispose() {
    _poll?.cancel();
    lifecycle.dispose();
    input.dispose();
    scroll.dispose();
    super.dispose();
  }

  void top() {
    if (scroll.hasClients) scroll.jumpTo(0);
  }

  void say(String message) {
    if (mounted) {
      setState(() => notice = message);
      top();
    }
  }

  void go(_Page p) {
    setState(() {
      page = p;
      notice = null;
    });
    top();
  }

  bool _shouldShowEntry(RoomEntry? entry) =>
      entry != null && !state.deferSystemLink;

  void back() {
    final entry = state.pendingEntry;
    final showingEntry = _shouldShowEntry(entry);
    if (popup != null) {
      setState(() => popup = null);
    } else if (showingEntry) {
      store.dismissEntry(entry!);
      go(_Page.home);
    } else if (page != _Page.home) {
      go(_Page.home);
    } else {
      widget.onBack();
    }
  }

  Widget button(String label, VoidCallback? action, {bool gold = false}) {
    final tap = action == null || state.busy
        ? null
        : () {
            widget.onClick?.call();
            action();
          };
    return gold
        ? LobbyButton(label: label, style: PixelPanelStyle.primary, onTap: tap)
        : StoneButton(label: label, kind: StoneKind.primary, onTap: tap);
  }

  void ask(String title, String? message, Map<String, VoidCallback> actions) {
    setState(
      () => popup = ClareiraPopup(
        title: title,
        onClose: back,
        closeOnVeil: true,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          spacing: 10,
          children: [
            if (message != null) _text(message),
            for (final a in actions.entries)
              button(a.key, () {
                setState(() => popup = null);
                a.value();
              }),
            button('Cancelar', back),
          ],
        ),
      ),
    );
  }

  Future<bool> run(Future<bool> Function() work, [String? success]) async {
    setState(() => notice = null);
    final ok = await work();
    if (!mounted) return false;
    if (!ok) {
      say(_error(state.actionError));
    } else if (success != null) {
      say(success);
    } else {
      top();
    }
    return ok;
  }

  /// A prévia do QR espera a leitura iniciada ao voltar da câmera.
  Future<void> idle() async {
    if (state.idle) return;
    final done = Completer<void>();
    final watch = ref.listenManual(roomStoreProvider, (_, next) {
      if (next.idle && !done.isCompleted) done.complete();
    });
    await done.future;
    watch.close();
  }

  /// Carrega a prévia de [entry] uma única vez, esperando qualquer ação anterior da sala.
  Future<void> _ensurePreview(RoomLinkEntry entry, {bool force = false}) async {
    if (!force && identical(_previewRequested, entry)) return;
    _previewRequested = entry;
    await idle();
    if (!mounted || !identical(state.pendingEntry, entry)) return;
    if (!force && state.preview != null) return;
    await run(() async => await store.loadPreview(entry) != null);
  }

  Future<void> preview() async {
    FocusScope.of(context).unfocus();
    final text = input.text.trim();
    if (!store.receiveLink(text) && !store.receiveCode(text)) {
      say('Confira o link ou o código de 10 caracteres.');
      return;
    }
    input.clear();
    go(_Page.home);
    final entry = state.pendingEntry! as RoomLinkEntry;
    // O leitor de QR devolve o app ao primeiro plano, e a sala pode estar relendo.
    await _ensurePreview(entry);
  }

  Future<void> createLink() async {
    if (await run(() async => await store.createLink() != null)) go(_Page.link);
  }

  Future<void> copy(String text, String message) async {
    try {
      await Clipboard.setData(ClipboardData(text: text));
      say(message);
    } on PlatformException {
      say(kActionFailed);
    }
  }

  void invite(Friend f) {
    ask(
      'Convidar ${nameOf(f.nickname)}?',
      (state.room?.value?.fillWithBots ?? bots)
          ? 'Mesa privada com bots'
          : 'Mesa privada sem bots',
      {
        'Enviar convite': () async {
          if (state.room?.value == null &&
              !await run(() => store.create(fillWithBots: bots))) {
            return;
          }
          await run(() => store.inviteFriend(f.friendId), 'Convite enviado.');
        },
      },
    );
  }

  void actions(RoomMember m, {required bool kick}) {
    final name = nameOf(m.nickname);
    ask(name, null, {
      if (kick)
        'Tirar da sala': () =>
            ask('Tirar $name?', 'Essa pessoa não poderá voltar a esta sala.', {
              'Tirar': () =>
                  run(() => store.kick(m.memberId), 'Pessoa retirada.'),
            }),
      'Bloquear': () => ask(
        'Bloquear $name?',
        'Você poderá sair da sala depois de bloquear.',
        {
          'Bloquear': () async {
            if (await run(
              () => store.blockMember(m.memberId),
              'Pessoa bloqueada.',
            )) {
              unawaited(ref.read(socialStoreProvider.notifier).refresh());
              ask('Pessoa bloqueada', 'Quer sair da sala?', {
                'Sair da sala': () => run(store.leave),
                'Ficar': () {},
              });
            }
          },
        },
      ),
      'Denunciar': () => ask('Qual é o motivo?', name, {
        for (final r in kReportReasons.entries)
          r.value: () => run(
            () => store.reportMember(m.memberId, r.key),
            'Denúncia enviada.',
          ),
      }),
    });
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(roomStoreProvider, (previous, next) {
      _scheduleRefresh(
        next,
        retry:
            previous?.retryPending == true &&
            !next.retryPending &&
            next.readError != null,
      );
      final before = previous?.room?.value;
      final after = next.room?.value;
      if (before != null &&
          (after?.roomId != before.roomId ||
              before.youAreHost && after?.youAreHost != true ||
              page == _Page.link && next.link == null)) {
        setState(() {
          popup = null;
          notice = null;
          page = _Page.home;
        });
      }
      if (before != null && next.confirmedOutside) {
        ref.read(inviteLinkStoreProvider.notifier).expireIfStale();
      }
      final entry = next.pendingEntry;
      if (entry is RoomLinkEntry && !identical(entry, previous?.pendingEntry)) {
        // SEC-S1-144: link de outra sala vindo do sistema não cobre a sala de espera; espera sair.
        if (next.deferSystemLink) return;
        if (popup != null || notice != null) {
          setState(() {
            popup = null;
            notice = null;
          });
        }
        if (!entry.fromSystemLink) {
          unawaited(_ensurePreview(entry));
        }
      }
    });
    final s = ref.watch(roomStoreProvider);
    final room = s.room?.value;
    final entry = s.pendingEntry;
    final showEntry = _shouldShowEntry(entry);
    final title = showEntry
        ? 'Confirmar entrada'
        : switch (page) {
            _Page.code => 'Entrar com código',
            _Page.options => 'Opções',
            _Page.people => 'Convidar amigos',
            _Page.link => 'Convidar',
            _Page.home => room == null ? 'Mesa privada' : 'Sala de espera',
          };
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && (widget.canHandleBack?.call() ?? true)) back();
      },
      child: Stack(
        fit: StackFit.expand,
        children: [
          const ColoredBox(color: Clareira.night),
          const Scenery(scene: 'forest'),
          Padding(
            padding: EdgeInsets.only(
              bottom: MediaQuery.viewInsetsOf(context).bottom,
            ),
            child: SafeArea(
              child: ContentWidth(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    ColoredBox(
                      color: Clareira.night.withAlpha(0xAE),
                      child: SceneBar(title: title, onBack: back),
                    ),
                    Expanded(
                      child: SingleChildScrollView(
                        controller: scroll,
                        padding: const EdgeInsets.all(16),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          spacing: 10,
                          children: [
                            if (notice != null) _textPanel(notice!),
                            if (room != null && s.readError != null)
                              _textPanel(_error(s.readError)),
                            if (!s.ready ||
                                s.invites is AsyncData &&
                                    s.invites?.value == null)
                              _textPanel(kFriendsUnavailable)
                            else if (showEntry)
                              ...confirm(entry!)
                            else if (page == _Page.options)
                              const _Options()
                            else if (s.room == null)
                              _textPanel('Carregando...')
                            else if (s.room!.hasError) ...[
                              _textPanel(_error(s.room!.error)),
                              button('Tentar de novo', reload),
                            ] else if (page == _Page.code) ...[
                              _panel([
                                _text('Código ou link da sala'),
                                CodeField(
                                  controller: input,
                                  label: 'Código da sala',
                                  inputKey: const Key('room-code'),
                                  onSubmit: preview,
                                ),
                              ]),
                              button('Ver sala', preview, gold: true),
                              button('Colar', () async {
                                final data = await Clipboard.getData(
                                  Clipboard.kTextPlain,
                                );
                                if (mounted) input.text = data?.text ?? '';
                              }),
                            ] else if (page == _Page.link &&
                                room?.youAreHost == true &&
                                s.link != null)
                              ...linkView(s.link!)
                            else if (page == _Page.people &&
                                room?.youAreHost == true)
                              ...friends()
                            else
                              ...home(room),
                          ],
                        ),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
          ?popup,
        ],
      ),
    );
  }

  List<Widget> confirm(RoomEntry entry) {
    final invite = entry is RoomInviteEntry ? entry.invite : null;
    final preview = state.preview;
    final fill = invite?.fillWithBots ?? preview?.fillWithBots;
    return [
      if (fill != null) ...[
        _panel([
          if (invite != null)
            PersonRow(
              name: nameOf(invite.hostNickname),
              avatarSku: invite.avatarSku,
              detail: 'Anfitrião',
            ),
          if (preview != null) _text('Pessoas na sala: ${preview.members}'),
          _text('Novato · Entrada de 200', gold: true),
          _text(fill ? _bots : 'Sem bots'),
          _text('Entrar na espera não desconta fichas.'),
          _text(_privacy),
        ]),
        button(
          state.needsBlockedConfirmation ? 'Entrar mesmo assim' : 'Aceitar',
          () => run(
            () => store.confirmEntry(
              entry,
              confirmBlocked: state.needsBlockedConfirmation,
            ),
          ),
          gold: true,
        ),
      ] else if (state.busy)
        _textPanel('Consultando sala...')
      else if (entry is RoomLinkEntry && entry.fromSystemLink) ...[
        _panel([
          _text('Link de sala privada'),
          _text(formatFriendCode(entry.code)!, gold: true),
          _text('Toque em Ver sala para consultar este convite.'),
        ]),
        button(
          'Ver sala',
          () => unawaited(_ensurePreview(entry, force: true)),
          gold: true,
        ),
      ] else if (entry is RoomLinkEntry)
        button(
          'Tentar de novo',
          () => unawaited(_ensurePreview(entry, force: true)),
        ),
      button('Agora não', () async {
        if (invite == null ||
            await run(() => store.declineInvite(invite.inviteId))) {
          if (mounted) back();
        }
      }),
    ];
  }

  List<Widget> home(WaitingRoom? room) {
    final host = room?.youAreHost ?? false;
    final fill = room?.fillWithBots ?? bots;
    final tier = room == null
        ? 'Novato'
        : kRooms.where((r) => r.tier == room.tier).firstOrNull?.name ??
              'Mesa privada';
    return [
      if (state.invites?.hasError ?? false)
        _textPanel(_error(state.invites!.error)),
      for (final i in state.invites?.value ?? const <RoomInvite>[])
        _panel([
          PersonRow(
            name: nameOf(i.hostNickname),
            avatarSku: i.avatarSku,
            detail: 'Chamou você para jogar',
          ),
          button('Ver convite', () {
            store.prepareInvite(i);
            go(_Page.home);
          }),
        ]),
      _panel([
        _text('$tier · Entrada fixa'),
        _text('${room?.buyIn ?? 200} fichas', gold: true),
        if (room == null || host)
          _check(
            'Completar com bots',
            fill,
            state.busy
                ? null
                : () {
                    if (room == null) {
                      setState(() => bots = !bots);
                    } else {
                      unawaited(run(() => store.setFillWithBots(!fill)));
                    }
                  },
          )
        else
          _text(fill ? 'Com bots' : 'Sem bots'),
        if (room != null) _text('Mínimo de pessoas: ${room.minHumans}'),
        _text(fill ? _bots : 'Só pessoas convidadas ou com o link.'),
      ]),
      if (room == null) ...[
        button('Criar e convidar', () async {
          if (await run(() => store.create(fillWithBots: bots))) {
            await createLink();
          }
        }, gold: true),
        button('Entrar com código', () => go(_Page.code)),
        ...friends(),
      ] else ...[
        if (room.blockedPresent > 0)
          _textPanel(
            room.blockedPresent == 1
                ? 'Há uma pessoa que você bloqueou nesta sala.'
                : 'Há ${room.blockedPresent} pessoas que você bloqueou nesta sala.',
          ),
        _panel([
          for (final m in room.members)
            PersonRow(
              name: nameOf(m.nickname),
              avatarSku: m.avatarSku,
              detail: m.memberId == room.yourMemberId
                  ? (m.isHost ? 'Você · Anfitrião' : 'Você')
                  : (m.isHost ? 'Anfitrião' : null),
              trailing: m.memberId == room.yourMemberId
                  ? null
                  : OptionsButton(
                      name: nameOf(m.nickname),
                      onTap: state.busy ? null : () => actions(m, kick: host),
                    ),
            ),
        ]),
        if (host) ...[
          button(
            'Começar',
            room.canStart
                ? () => say('O jogo com fichas ainda não está disponível.')
                : null,
            gold: true,
          ),
          if (!room.canStart) _textPanel('O jogo ainda não está disponível.'),
          button('Convidar amigos', () => go(_Page.people)),
          button(
            state.link == null ? 'Criar link' : 'Ver link',
            state.link == null ? createLink : () => go(_Page.link),
          ),
        ],
        button('Sair da sala', () => run(store.leave)),
      ],
      button('Atualizar', reload),
      if (ref.watch(pushServicesProvider) != null)
        button('Opções de convites', () => go(_Page.options)),
    ];
  }

  List<Widget> friends() => [
    _panel([
      _text('Convidar da lista', gold: true),
      if (widget.friends.isEmpty) _text(kFriendsEmpty),
      for (final f in widget.friends)
        PersonRow(
          name: nameOf(f.nickname),
          avatarSku: f.avatarSku,
          online: f.online,
          trailing: SizedBox(
            width: 94,
            child: button('Convidar', () => invite(f)),
          ),
        ),
    ]),
  ];
  List<Widget> linkView(RoomLink link) {
    final uri = ref.read(roomServicesProvider)!.links.build(link.code)!;
    final code = formatFriendCode(link.code)!;
    return [
      _panel([
        _text('Mesa privada · Novato'),
        Center(child: FriendQr(data: '$uri', size: 190)),
        _text(code, gold: true),
        _text(_privacy),
      ]),
      button('Compartilhar', () async {
        if (!await widget.share('Vamos jogar Limiar? $_privacy\n$uri') &&
            mounted) {
          await copy('$uri', kShareFailed);
        }
      }, gold: true),
      button('Copiar código', () => copy(code, 'Código copiado.')),
      button('Copiar link', () => copy('$uri', 'Link copiado.')),
      button('Sala de espera', () => go(_Page.home)),
      button(
        'Trocar link',
        () => ask('Trocar link?', 'O link antigo deixará de funcionar.', {
          'Trocar': createLink,
        }),
      ),
      button(
        'Cancelar link',
        () => ask('Cancelar link?', 'Quem já entrou continua na sala.', {
          'Cancelar link': () async {
            if (await run(store.cancelLink)) go(_Page.home);
          },
        }),
      ),
    ];
  }
}
