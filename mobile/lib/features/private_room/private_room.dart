import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/auth/store_platform.dart';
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
import '../profile/wallet_store.dart';
import '../shop/clareira_kit.dart';
import '../table/layout/table_clock.dart';
import 'match_parts.dart';
import 'match_texts.dart';

part 'options.dart';

const _privacy =
    'Qualquer pessoa com o link pode entrar. Todos na sala veem seu nick e avatar.';

/// O que a entrada com fichas usa do resto do app. Quem monta o lobby entrega.
class RoomEntryAccess {
  const RoomEntryAccess({
    this.wallet,
    this.blocker,
    this.provider = StoreProvider.google,
    this.onSaveAccount,
  });

  final WalletStore? wallet;

  /// Motivo para não entrar agora (cobrança abrindo, SEC-R253-03), ou `null`.
  final String? Function()? blocker;

  /// Loja deste aparelho, para o texto de quem não salvou a conta.
  final StoreProvider provider;

  /// Abre o Perfil, onde se salva a conta; a volta é para a sala.
  final VoidCallback? onSaveAccount;
}

final roomEntryAccessProvider = Provider<RoomEntryAccess>(
  (ref) => const RoomEntryAccess(),
);

String _error(Object? error) {
  if (error is! RoomException) return kActionFailed;
  return switch (error.failure) {
    RoomFailure.suspended => socialErrorText(SocialFailure.suspended),
    RoomFailure.alreadyInRoom => 'Você já está em uma sala.',
    RoomFailure.seated => 'Você já está em outra mesa ou na fila.',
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
    RoomFailure.roomChanged ||
    RoomFailure.entryRefused => matchText(error.refusal?.code) ?? kActionFailed,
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

Widget _text(String value, {bool gold = false}) => gold
    ? Text(
        value,
        textAlign: TextAlign.center,
        style: LimiarText.button.copyWith(color: Clareira.gold),
      )
    : DigitText(value, style: LimiarText.body.copyWith(color: Clareira.cream));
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
    this.tableNotice,
    this.tableLost = false,
  });

  /// Aviso de quem acabou de sair da mesa da sala.
  final String? tableNotice;

  /// A mesa acabou sem eu pedir: se a sala também não existir, as fichas voltaram (`03` §3.12.9).
  final bool tableLost;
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
  String? _said;
  String? get notice => _said;
  set notice(String? text) {
    _said = text;
    _noticeRefusal = null;
  }

  /// Recusa por trás de [notice]: a do limite tem `Entendi`, e a de conta não salva, o botão de salvar.
  RoomRefusal? _noticeRefusal;

  /// Aviso do limite que a pessoa já dispensou. Volta se o texto mudar ou se ela tentar entrar.
  String? _understood;
  Widget? popup;
  RoomLinkEntry? _previewRequested;
  Timer? _poll;

  /// A sala que o anfitrião viu ao tocar em Começar. Nada foi enviado: confirmar manda a versão dela.
  WaitingRoom? draft;
  late bool _tableLost = widget.tableLost;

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
    if (!widget.tableLost) notice = widget.tableNotice;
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

  String? textOf(RoomRefusal? r) => refusalText(
    r,
    provider: access.provider,
    now: DateTime.fromMillisecondsSinceEpoch(
      ref.read(serverClockProvider).serverNowMs(),
    ),
  );

  void say(String message, {RoomRefusal? refusal}) {
    if (mounted) {
      setState(() {
        notice = message;
        _noticeRefusal = refusal;
      });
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
      entry != null && !state.deferSystemLink && !_inRound(state.room?.value);

  bool _inRound(WaitingRoom? room) =>
      draft != null ||
      room?.start != null &&
          (room!.phase == RoomPhase.confirming ||
              room.phase == RoomPhase.starting);

  void back() {
    final entry = state.pendingEntry;
    final showingEntry = _shouldShowEntry(entry);
    if (popup != null) {
      setState(() => popup = null);
    } else if (draft != null) {
      if (!state.busy) closeDraft(); // enviado: a resposta decide
    } else if (_inRound(state.room?.value)) {
      // Sair da tela não responde por ninguém: a rodada segue até o prazo.
      widget.onBack();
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

  void closeDraft([String? message]) {
    setState(() {
      draft = null;
      notice = message;
    });
    top();
  }

  RoomEntryAccess get access => ref.read(roomEntryAccessProvider);

  /// "Começar" só abre a janela; quem envia é o botão de entrar.
  void openDraft(WaitingRoom room) {
    // O servidor já disse que eu não posso entrar: repete o motivo e confere de novo.
    final refused = textOf(room.yourEntry);
    if (refused != null) {
      say(refused, refusal: room.yourEntry);
      unawaited(store.refresh());
      return;
    }
    setState(() {
      draft = room;
      notice = null;
    });
    unawaited(access.wallet?.refresh());
    top();
  }

  /// Único envio que confirma a entrada com fichas.
  Future<void> enter(WaitingRoom room) async {
    final blocked = access.blocker?.call();
    if (blocked != null) {
      say(blocked);
      return;
    }
    widget.onClick?.call();
    setState(() => notice = null);
    final start = room.start;
    final ok = start == null
        ? await store.startMatch(room.version)
        : await store.confirmStart(start.startId);
    if (!mounted) return;
    final error = ok ? null : state.actionError;
    final gone = error?.failure == RoomFailure.notFound;
    final code = error?.refusal?.code;
    final closeOnStartError =
        start == null &&
        (code == 'START_FAILED' ||
            code == 'NOT_AVAILABLE' ||
            error?.failure == RoomFailure.notHost ||
            error?.failure == RoomFailure.suspended);
    if (ok ||
        gone ||
        error?.failure == RoomFailure.roomChanged ||
        closeOnStartError) {
      setState(() => draft = null);
    }
    if (gone || (start == null && code == 'NOT_AVAILABLE')) {
      await store.refresh();
    }
    // O aviso da sala, lido de novo depois da recusa, diz mais do que ela.
    if (!ok && mounted && notice == null) {
      say(
        gone
            ? 'Você não está mais nesta sala.'
            : textOf(error?.refusal) ?? _error(error),
        refusal: error?.refusal,
      );
    }
  }

  Future<void> cancelRound(RoomStart start) async {
    widget.onClick?.call();
    setState(() => notice = null);
    final ok = await store.cancelStart(start.startId);
    if (mounted && !ok && notice == null) say(_error(state.actionError));
  }

  /// Depois de cada leitura da sala: avisos do servidor (uma vez por versão) e a janela que envelheceu.
  void _onRead(WaitingRoom? before, RoomState next) {
    final room = next.room?.value;
    final seen = draft;
    if (seen != null &&
        (room == null ||
            room.version != seen.version ||
            room.roomId != seen.roomId ||
            !room.canStart)) {
      // A minha confirmação pode ter chegado sem a resposta: aí a rodada já está aberta.
      closeDraft(
        room != null &&
                room.phase == RoomPhase.waiting &&
                room.version != seen.version
            ? kRoomChanged
            : null,
      );
    }
    if (before?.yourEntry != null &&
        room?.yourEntry == null &&
        _noticeRefusal != null) {
      setState(() => notice = null); // o motivo da recusa passou
    }
    final start = room?.start;
    if (start != null && start.startId != before?.start?.startId) {
      setState(() {
        popup = null;
        notice = null;
        page = _Page.home;
      });
      if (!start.youConfirmed) unawaited(access.wallet?.refresh());
      top();
    }
    if (next.confirmedOutside) {
      final lost = _tableLost;
      _tableLost = false;
      if (next.goneReason != null) {
        final text = matchText(next.goneReason);
        if (text != null) say(text);
      } else if (lost) {
        unawaited(_sayRoomLost());
      }
    } else if (room != null) {
      final told = store.takeNotice();
      final end = told == null ? null : matchEndText(told.code);
      if (end != null) {
        setState(
          () => popup = MatchEndedNotice(
            reason: end,
            returned: told!.returned,
            onClose: back,
          ),
        );
      } else if (textOf(told) case final text?) {
        say(text, refusal: told);
      } else if (_tableLost && widget.tableNotice != null) {
        say(widget.tableNotice!);
      }
      _tableLost = false;
    }
  }

  /// O saldo é relido antes de dizer que as fichas voltaram.
  Future<void> _sayRoomLost() async {
    await access.wallet?.refresh();
    if (mounted && state.room?.value == null) say(kRoomLost);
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
      if (previous?.retryPending == true &&
          !next.retryPending &&
          next.room == null &&
          _foreground &&
          (widget.canHandleBack?.call() ?? true)) {
        unawaited(store.refresh()); // voltei da mesa durante a espera do 429
      }
      final before = previous?.room?.value;
      final after = next.room?.value;
      final clearScreen =
          (next.room == null && previous?.room != null) ||
          (before != null &&
              (after?.roomId != before.roomId ||
                  before.youAreHost && after?.youAreHost != true ||
                  page == _Page.link && next.link == null));
      final clearEntry =
          next.room == null || after?.roomId != before?.roomId;
      if (clearScreen ||
          (clearEntry &&
              (draft != null ||
                  _understood != null ||
                  _noticeRefusal != null))) {
        setState(() {
          if (clearScreen) {
            popup = null;
            notice = null;
            page = _Page.home;
          }
          if (clearScreen || clearEntry) {
            draft = null;
            _understood = null;
            _noticeRefusal = null;
          }
        });
      }
      if (next.room != null && !identical(next.room, previous?.room)) {
        _onRead(before, next);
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
    final round = draft ?? (_inRound(room) ? room : null);
    final title = round != null
        ? (round.start?.youConfirmed ?? false)
              ? 'Sala de espera'
              : 'Confirmar entrada'
        : showEntry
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
                            ...noticeView(room),
                            if (room != null && s.readError != null)
                              _textPanel(_error(s.readError)),
                            if (!s.ready ||
                                s.invites is AsyncData &&
                                    s.invites?.value == null)
                              _textPanel(kFriendsUnavailable)
                            else if (round != null)
                              roundView(round)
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
          _text(fill ? kMatchBotsNotice : 'Sem bots'),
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

  /// Confirmar a entrada ou esperar as confirmações. O prazo usa o relógio do servidor.
  Widget roundView(WaitingRoom room) {
    final start = room.start;
    final starting = room.phase == RoomPhase.starting;
    if (start != null && (start.youConfirmed || starting)) {
      return _Ticking(
        builder: (context) => MatchConfirmationsWait(
          people: [
            for (final m in room.members)
              MatchPerson(
                name: nameOf(m.nickname),
                avatarSku: m.avatarSku,
                isYou: m.memberId == room.yourMemberId,
                confirmed: start.confirmed.contains(m.memberId),
              ),
          ],
          deadline: _left(start),
          sending: state.busy,
          onCancel: starting ? null : () => cancelRound(start),
        ),
      );
    }
    final wallet = access.wallet;
    return _Ticking(
      builder: (context) => MatchEntryConfirm(
        buyIn: room.buyIn,
        balance: wallet?.balance,
        players: [
          for (final m in room.members)
            m.memberId == room.yourMemberId ? 'você' : nameOf(m.nickname),
        ].join(', '),
        withBots: room.fillWithBots,
        deadline: start == null ? null : _left(start),
        sending: state.busy,
        onConfirm: () => enter(room),
        onDecline: () async =>
            start == null ? closeDraft() : await cancelRound(start),
      ),
      listenable: wallet,
    );
  }

  String _left(RoomStart start) {
    final left = start.deadline - ref.read(serverClockProvider).serverNowMs();
    return deadlineText((left / 1000).ceil());
  }

  /// O resultado da última ação e, enquanto durar, por que eu não posso entrar na partida.
  List<Widget> noticeView(WaitingRoom? room) {
    final entry = room?.yourEntry;
    final standing = textOf(entry);
    final said = notice;
    return [
      if (said != null && said != standing) ..._notice(said, _noticeRefusal),
      // O aviso da recusa e o da sala são o mesmo texto: aparece um só.
      if (standing != null && (standing != _understood || said == standing))
        ..._notice(standing, entry),
    ];
  }

  List<Widget> _notice(String text, RoomRefusal? refusal) {
    final save = access.onSaveAccount;
    return [
      _textPanel(text),
      if (needsSavedAccount(refusal) && save != null)
        button('Salvar a conta', save),
      if (isLossLimit(refusal))
        button('Entendi', () {
          setState(() {
            _understood = text;
            if (notice == text) notice = null;
          });
        }),
    ];
  }

  String? detailOf(RoomMember m, WaitingRoom room) {
    final parts = [
      if (m.memberId == room.yourMemberId) 'Você',
      if (m.isHost) 'Anfitrião',
      if (m.playing) 'Na mesa',
    ];
    return parts.isEmpty ? null : parts.join(' · ');
  }

  List<Widget> home(WaitingRoom? room) {
    final host = room?.youAreHost ?? false;
    final playing = room?.phase == RoomPhase.playing;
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
        if (room == null || host && !playing)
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
        _text(fill ? kMatchBotsNotice : 'Só pessoas convidadas ou com o link.'),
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
        if (playing)
          _textPanel(
            room.match?.seated ?? false ? kMatchRunning : kMatchRunningOut,
          ),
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
              detail: detailOf(m, room),
              trailing: m.memberId == room.yourMemberId
                  ? null
                  : OptionsButton(
                      name: nameOf(m.nickname),
                      onTap: state.busy
                          ? null
                          : () => actions(m, kick: host && !playing),
                    ),
            ),
        ]),
        if (host) ...[
          button(
            'Começar',
            // Sem `phase`, o servidor ainda não tem a partida.
            !room.canStart
                ? null
                : room.phase == null
                ? () => say(kMatchUnavailable)
                : () => openDraft(room),
            gold: true,
          ),
          if (!room.canStart)
            _textPanel(matchText(room.startBlockedReason) ?? kMatchUnavailable),
        ],
        if (host && !playing) ...[
          button('Convidar amigos', () => go(_Page.people)),
          button(
            state.link == null ? 'Criar link' : 'Ver link',
            state.link == null ? createLink : () => go(_Page.link),
          ),
        ],
        if (!(room.match?.seated ?? false))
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

/// Redesenha a cada segundo, e quando [listenable] muda.
class _Ticking extends StatefulWidget {
  const _Ticking({required this.builder, this.listenable});

  final WidgetBuilder builder;
  final Listenable? listenable;

  @override
  State<_Ticking> createState() => _TickingState();
}

class _TickingState extends State<_Ticking> {
  late final Timer _timer;

  @override
  void initState() {
    super.initState();
    _timer = Timer.periodic(const Duration(seconds: 1), (_) => setState(() {}));
  }

  @override
  void dispose() {
    _timer.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: Listenable.merge([widget.listenable]),
    builder: (context, _) => widget.builder(context),
  );
}
