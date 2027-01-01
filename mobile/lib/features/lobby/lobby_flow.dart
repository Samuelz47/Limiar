/// Raiz do fluxo Lobby ↔ mesa: mostra o lobby ou a mesa conforme o [LobbyController].
///
/// Cria o `TableStore` (Riverpod) já ligado a `HubClient.events` e ao `HubClient.clock`, para o
/// store ouvir o `TableSnapshot` do assento antes de a mesa aparecer; ao voltar ao lobby, o store
/// esquece a mesa.
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/flavor.dart';
import '../../core/ads/rewarded_service.dart';
import '../../core/audio/music_service.dart';
import '../../core/audio/sfx_service.dart';
import '../../core/auth/account_controller.dart';
import '../../core/auth/auth_gate.dart';
import '../../core/auth/auth_session.dart';
import '../../core/auth/authed_rest_client.dart';
import '../../core/auth/store_platform.dart';
import '../../core/lifecycle/command_outbox.dart';
import '../../core/net/hub_client.dart';
import '../../core/pixel/pixel.dart';
import '../../core/purchases/purchase_api.dart';
import '../../core/purchases/purchase_coordinator.dart';
import '../../core/push/push_store.dart';
import '../../core/social/invite_link_platform.dart';
import '../../core/social/invite_link_store.dart';
import '../../core/social/room_models.dart';
import '../../core/social/room_store.dart';
import '../../core/social/social_models.dart';
import '../../core/social/social_store.dart';
import '../../core/share/share_sheet.dart';
import '../friends/friends_screen.dart';
import '../private_room/private_room.dart';
import '../profile/equipped_store.dart';
import '../profile/licenses_screen.dart';
import '../profile/nickname_screen.dart';
import '../profile/profile_api.dart';
import '../profile/profile_screen.dart';
import '../profile/wallet_store.dart';
import '../rewards/rewards_api.dart';
import '../rewards/rewards_controller.dart';
import '../rewards/rewards_screen.dart';
import '../shop/chips_controller.dart';
import '../shop/chips_texts.dart';
import '../shop/shop_api.dart';
import '../shop/shop_controller.dart';
import '../shop/shop_screen.dart';
import '../table/fx/haptics.dart';
import '../table/fx/juice_settings.dart';
import '../table/layout/table_clock.dart';
import '../table/layout/table_screen.dart';
import '../table/state/table_commands.dart';
import '../table/state/table_state.dart';
import '../table/state/sync_probe.dart';
import '../table/state/table_store.dart';
import '../table/widgets/leave_confirm.dart';
import '../table/widgets/settings_sheet.dart';
import '../tutorial/tutorial_screen.dart';
import '../tutorial/tutorial_store.dart';
import 'clareira.dart';
import 'lobby_controller.dart';
import 'lobby_screen.dart';
import 'queue_screen.dart';
import 'rooms.dart';
import 'table_notice_host.dart';
import 'table_notices.dart';

/// Novas consultas do saldo depois da volta da mesa (P-483), enquanto o servidor ainda mostrar
/// fichas em jogo (`inPlay` > 0): o ack do `LeaveTable` e o `PlayerRemoved` chegam antes do
/// cash-out. Esgotadas (cash-out em quarentena no servidor), o saldo volta a ser lido na próxima
/// abertura do lobby.
const List<Duration> kCashOutRechecks = <Duration>[
  Duration(seconds: 1),
  Duration(seconds: 2),
  Duration(seconds: 4),
  Duration(seconds: 8),
  Duration(seconds: 16),
];

/// Telas fora da mesa que o lobby abre (M4-T10, P-121).
enum LobbyPage {
  lobby,
  rewards,
  shop,
  profile,
  licenses,
  tutorial,
  friends,
  nickname,

  /// A sala de amigos na volta da mesa dela. Pelo lobby, a sala abre dentro de [friends].
  room,
}

class LobbyFlow extends StatefulWidget {
  const LobbyFlow({
    super.key,
    required this.hub,
    this.rest,
    this.rewarded,
    this.settings,
    this.sfxBackend,
    this.musicBackend,
    this.account,
    this.purchases,
    this.flavor,
    this.tutorial,
    this.social,
    this.inviteLinks,
    this.push,
  });

  final HubClient hub;

  /// REST autenticado. Sem ele (token fixo de `dev`), o lobby segue com a lista local de salas e
  /// sem Loja, Perfil e Recompensas.
  final AuthedRestClient? rest;

  /// Vídeo recompensado (M4-T8).
  final RewardedService? rewarded;

  /// Vínculo e exclusão da conta (M4-T34).
  final AccountController? account;

  /// Compra de fichas (M4-T40).
  final PurchaseCoordinator? purchases;

  /// Nick e amizades (S1-T8). Só aparece se o servidor disser, no `/api/me`, que está ligado.
  final SocialServices? social;

  /// Origem nativa de App Links / Universal Links (S1-T9b; em testes, substituto em memória).
  final InviteLinkPlatform? inviteLinks;

  /// Push opcional, fornecido quando o recurso estiver habilitado.
  final PushServices? push;

  /// Só para a regra do vendedor em `prod`; padrão: o do build.
  final Flavor? flavor;

  /// Ajustes guardados no aparelho (P-45).
  final JuiceSettingsStore? settings;

  /// Marca do "Como jogar" (M4-T52). Sem ela, o tutorial só abre pelos botões.
  final TutorialStore? tutorial;

  /// Saída de som (testes). Padrão: a de [sfxBackendProvider].
  final SfxBackend? sfxBackend;

  /// Saída da trilha (testes). Padrão: a de [musicBackendProvider].
  final MusicBackend? musicBackend;

  @override
  State<LobbyFlow> createState() => _LobbyFlowState();
}

class _LobbyFlowState extends State<LobbyFlow> {
  late final LobbyController _controller;
  late final TableNotices _notices;
  late final ProviderContainer _container;
  VoidCallback? _detachPushDeparture;
  late final ProviderSubscription<TableState?> _store;
  StreamSubscription<HubStatus>? _statusSub;
  AuthSession? _auth;
  bool _syncing = false;

  final EquippedStore _equipped = EquippedStore();
  late final SfxService _sfx;
  late final MusicService _music;
  late final AppLifecycleListener _musicLifecycle;
  late final Haptics _haptics;
  WalletStore? _wallet;
  ProfileApi? _profile;
  ShopController? _shop;
  ChipsController? _chips;
  VoidCallback? _detachPurchases;
  StreamSubscription<PurchaseDelivery>? _deliveries;
  AppLifecycleListener? _lifecycle;
  RewardsController? _rewards;
  List<RoomConfig> _rooms = kRooms;
  String _displayName = '';

  /// Nick do último `/api/me` ou o que o servidor acabou de confirmar, com o instante da próxima
  /// troca, e se o social está ligado.
  String? _nickname;
  int? _nicknameNextChangeAt;

  /// Nicks confirmados nesta abertura: um `/api/me` pedido antes não desfaz o nick novo.
  int _nicknameSaves = 0;
  bool _social = false;
  LobbyPage _page = LobbyPage.lobby;
  bool _wasInLobby = true;

  /// O "Como jogar" ainda não foi visto neste aparelho.
  bool _tutorialDue = false;

  /// O `/api/me` desta ida ao lobby confirmou que o jogador não está numa mesa.
  bool _seatFree = false;

  /// Tela de onde o tutorial foi aberto e para onde ele volta.
  LobbyPage _tutorialReturn = LobbyPage.lobby;

  /// De onde o Perfil foi aberto (lobby ou Amigos) e para onde ele volta.
  LobbyPage _profileReturn = LobbyPage.lobby;

  /// Para onde ir depois de salvar o nick: quem veio de Amigos sem nick volta para Amigos.
  LobbyPage _nicknameReturn = LobbyPage.profile;

  /// Aviso e queda da última mesa privada, entregues uma única vez na volta à sala (APP-T7-01).
  String? _roomTableNotice;
  bool _roomTableLost = false;

  /// Entrada de sala cujo erro em `GET /api/invites` já disparou uma tentativa extra (SEC-S1-133).
  RoomEntry? _invitesErrorRetriedFor;

  /// Próxima consulta do saldo depois da volta da mesa e a volta a que ela pertence.
  Timer? _recheck;
  int _tableVisit = 0;

  /// Sonda de sincronia do playtest (M3-T15): só com `--dart-define=SYNC_PROBE=true`, nunca em `prod`.
  SyncProbe? _probe;
  ProviderSubscription<TableState?>? _probeSub;

  @override
  void initState() {
    super.initState();
    _container = ProviderContainer(
      overrides: [
        socialServicesProvider.overrideWithValue(widget.social),
        if (widget.inviteLinks != null)
          inviteLinkPlatformProvider.overrideWithValue(widget.inviteLinks!),
        if (widget.push != null)
          pushServicesProvider.overrideWithValue(widget.push),
        juiceSettingsStoreProvider.overrideWithValue(widget.settings),
        if (widget.sfxBackend != null)
          sfxBackendProvider.overrideWithValue(widget.sfxBackend!),
        if (widget.musicBackend != null)
          musicBackendProvider.overrideWithValue(widget.musicBackend!),
        // lido só com a sala aberta, depois de o saldo e as compras existirem
        roomEntryAccessProvider.overrideWith(
          (ref) => RoomEntryAccess(
            wallet: _wallet,
            blocker: () => _controller.joinBlocker?.call(),
            provider: widget.account?.provider ?? StoreProvider.google,
            onSaveAccount: widget.account == null
                ? null
                : () => _openProfile(LobbyPage.room),
          ),
        ),
        tableEventsProvider.overrideWithValue(widget.hub.events),
        serverClockProvider.overrideWithValue(widget.hub.clock),
        // comandos de mesa por `CommandOutbox`: o reenvio repete o mesmo `commandId` (M3-T12)
        tableCommandsProvider.overrideWithValue(
          HubTableCommands(
            hub: widget.hub,
            outbox: CommandOutbox(hub: widget.hub),
          ),
        ),
      ],
    );
    final account = widget.account;
    if (account != null && widget.push != null) {
      final push = _container.read(pushStoreProvider.notifier);
      _detachPushDeparture = account.attachDeparturePreparation(
        push.disableForAccountDeparture,
      );
    }
    // Som e vibração do lobby, da Loja e das Recompensas seguem os ajustes.
    _sfx = SfxService(backend: _container.read(sfxBackendProvider));
    _haptics = Haptics(_container.read(hapticsSinkProvider));
    final lifecycle = WidgetsBinding.instance.lifecycleState;
    _music = MusicService(
      _container.read(musicBackendProvider),
    )..foreground = lifecycle == null || lifecycle == AppLifecycleState.resumed;
    // A trilha para fora do primeiro plano e só volta se continuar ligada.
    _musicLifecycle = AppLifecycleListener(
      onStateChange: (s) {
        _music.foreground = s == AppLifecycleState.resumed;
        if (s == AppLifecycleState.resumed && widget.social != null) {
          unawaited(_container.read(inviteLinkStoreProvider.notifier).pull());
        }
      },
    );
    _container.listen(juiceSettingsProvider, (_, s) {
      _sfx.enabled = s.sound;
      _music.enabled = s.sound && s.music;
      _haptics.enabled = s.vibration;
    }, fireImmediately: true);
    // `listen` mantém o store vivo e inscrito nos eventos mesmo antes da mesa ser mostrada.
    _store = _container.listen(tableStoreProvider, (previous, next) {});
    if (widget.social != null) {
      _container.listen(socialStoreProvider, _onSocial);
      _container.listen(roomStoreProvider, _onRoom);
      _container.listen(inviteLinkStoreProvider, (previous, next) {});
    }
    if (kSyncProbeEnabled) {
      final probe = _probe = SyncProbe(fetch: widget.hub.peekSnapshot);
      _probeSub = _container.listen(tableStoreProvider, probe.onState);
    }
    _controller = LobbyController(hub: widget.hub)
      ..addListener(_onSeatChange)
      ..addListener(_forgetTable)
      ..addListener(_ensureTable)
      ..addListener(_maybeShowTutorial);
    _notices = TableNotices(hub: widget.hub, lobby: _controller)
      ..addListener(_maybeShowTutorial);
    _statusSub = widget.hub.statusChanges.listen((s) {
      if (s == HubStatus.connected) _ensureTable();
      // `closed` e a volta dele mudam quem atende o voltar do sistema na mesa.
      _onCoverChange();
    });
    widget.account?.addListener(_onCoverChange);
    _initRest();
    // Snapshot que chegou antes de este fluxo existir (o hub sobe antes do app): o stream não
    // repete, mas o hub lembra a mesa. Pede o estado de novo (P-34).
    _ensureTable(widget.hub.tableId);
    unawaited(
      widget.tutorial?.shouldShow().then((due) {
        _tutorialDue = due;
        _maybeShowTutorial();
      }),
    );
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final auth = context.findAncestorWidgetOfExactType<AuthGate>()?.session;
    if (identical(auth, _auth)) return;
    _auth?.removeListener(_onCoverChange);
    _auth = auth?..addListener(_onCoverChange);
  }

  void _onCoverChange() {
    if (!mounted) return;
    // um aviso chegou com o tutorial aberto: ele sai sem contar como visto e volta depois
    setState(() {
      if (_covered && _page == LobbyPage.tutorial) _page = _tutorialReturn;
    });
    _maybeShowTutorial();
    _maybeOpenInvite();
  }

  /// Abre o "Como jogar" sozinho, uma vez por aparelho (`docs/05` §4.11.4): só no lobby parado,
  /// com a conta pronta, fora de mesa e sem nada por cima. Senão, espera a próxima mudança.
  void _maybeShowTutorial() {
    if (!mounted || !_tutorialDue || !_seatFree) return;
    final auth = _auth;
    if (_page != LobbyPage.lobby ||
        _controller.phase != LobbyPhase.idle ||
        _controller.error != null ||
        _notices.current != null ||
        _covered ||
        (auth != null && auth.status != AuthStatus.signedIn)) {
      return;
    }
    _openTutorial();
  }

  void _onSocial(SocialState? previous, SocialState next) {
    // desligado no servidor depois do `/api/me`: ao sair de Amigos, o rodapé volta ao de antes
    if (next.unavailable) {
      _social = false;
      _container.read(inviteLinkStoreProvider.notifier).clearPending();
    }
    final saved = next.nickname;
    if (mounted &&
        saved is AsyncData<SocialNickname> &&
        !identical(saved, previous?.nickname)) {
      _nicknameSaves++;
      setState(() {
        _nickname = saved.value.nickname;
        _nicknameNextChangeAt = saved.value.nextChangeAt;
      });
    }
    // recusa por espera: o servidor disse quando dá para trocar
    final wait = next.actionError?.nextChangeAt;
    if (mounted && wait != null && wait != _nicknameNextChangeAt) {
      setState(() => _nicknameNextChangeAt = wait);
    }
    if (next.pendingInvite != null) _maybeOpenInvite();
  }

  void _onRoom(RoomState? previous, RoomState next) {
    // O `TableSnapshot` da mesa se perdeu: pede de novo. A mesa de que acabei de sair não reabre.
    final match = next.room?.value?.match;
    if (match != null &&
        match.seated &&
        match.tableId != _controller.leftTable &&
        !identical(next.room, previous?.room)) {
      _ensureTable(match.tableId);
    }
    if (!identical(next.room, previous?.room) && _page == LobbyPage.shop) {
      _chips?.reevaluate();
    }
    if (next.pendingEntry != null) {
      final isNewEntry = !identical(next.pendingEntry, previous?.pendingEntry);
      if (isNewEntry) _invitesErrorRetriedFor = null;
      _maybeOpenInvite(retryOnError: isNewEntry);
    }
  }

  /// Link de amizade ou sala aberto: leva a Amigos (e de lá à confirmação da sala), mas só com o
  /// lobby parado, fora de partida e nada por cima; senão, espera a próxima ida ao lobby.
  /// Com social ou salas desligados, descarta a pendência em silêncio e não navega.
  void _maybeOpenInvite({bool retryOnError = false}) {
    if (!mounted || !_social || widget.social == null) return;
    _container.read(inviteLinkStoreProvider.notifier).expireIfStale();
    if (_page != LobbyPage.lobby ||
        _controller.phase != LobbyPhase.idle ||
        _notices.current != null ||
        _covered) {
      return;
    }
    if (_container.read(socialStoreProvider).pendingInvite != null) {
      _go(LobbyPage.friends);
      return;
    }
    final roomState = _container.read(roomStoreProvider);
    final entry = roomState.pendingEntry;
    if (entry == null) return;
    final invites = roomState.invites;
    if (invites == null) {
      if (roomState.ready) {
        unawaited(_container.read(roomStoreProvider.notifier).refreshInvites());
      }
      return;
    }
    if (invites is AsyncError) {
      // SEC-S1-133: tenta reler convites em nova ida ao lobby ou novo toque, sem laço infinito.
      if (retryOnError &&
          roomState.ready &&
          !identical(_invitesErrorRetriedFor, entry)) {
        _invitesErrorRetriedFor = entry;
        unawaited(_container.read(roomStoreProvider.notifier).refreshInvites());
      }
      return;
    }
    if (invites is AsyncData<List<RoomInvite>?>) {
      if (invites.value == null) {
        _container.read(roomStoreProvider.notifier).dismissEntry(entry);
        return;
      }
      if (_container
          .read(roomStoreProvider.notifier)
          .waitForCurrentRoom(retryOnError: retryOnError)) {
        return;
      }
      _go(LobbyPage.friends);
    }
  }

  void _openProfile(LobbyPage from) {
    _profileReturn = from;
    _go(LobbyPage.profile);
  }

  void _editNickname() {
    _click();
    _nicknameReturn = _profileReturn == LobbyPage.friends && _nickname == null
        ? LobbyPage.friends
        : LobbyPage.profile;
    _go(LobbyPage.nickname);
  }

  void _openTutorial() {
    _closeSettings();
    setState(() {
      _tutorialReturn = _page;
      _page = LobbyPage.tutorial;
    });
  }

  void _closeTutorial() {
    _tutorialDue = false;
    unawaited(widget.tutorial?.markSeen());
    setState(() => _page = _tutorialReturn);
    _maybeOpenInvite();
  }

  /// Há uma tela cheia por cima: a do estado terminal do hub (`docs/05` §4.3) ou um aviso da conta
  /// (§4.5 e §4.8).
  bool get _covered =>
      widget.hub.status == HubStatus.closed ||
      _auth?.status == AuthStatus.sessionLost ||
      _auth?.status == AuthStatus.blocked ||
      _accountCovers;

  bool get _accountCovers =>
      _auth?.status == AuthStatus.deleted || (widget.account?.covers ?? false);

  /// Liga o REST do lobby (M4-T10/T11): saldo, salas, perfil, loja e recompensas, tudo do servidor.
  void _initRest() {
    final rest = widget.rest;
    if (rest == null) return;
    final profile = _profile = ProfileApi(rest);
    final wallet = _wallet = WalletStore(api: profile);
    _shop = ShopController(
      api: ShopApi(rest),
      equipped: _equipped,
      wallet: wallet,
      sfx: _sfx,
      haptics: _haptics,
    );
    _rewards = RewardsController(
      api: RewardsApi(rest),
      clock: widget.hub.clock,
      sfx: _sfx,
      haptics: _haptics,
      rewarded: widget.rewarded,
    )..addListener(_onVideo);
    _initPurchases(rest);
    unawaited(_loadHome());
  }

  /// A trilha sai enquanto o vídeo recompensado abre e fica na tela.
  void _onVideo() => _music.adShowing = _rewards?.video == VideoPhase.opening;

  /// Compra de fichas (M4-T40): este é o ponto em que o app está no lobby, com a conta e a
  /// checagem de idade prontas, então a retomada pode começar.
  void _initPurchases(AuthedRestClient rest) {
    final purchases = widget.purchases;
    if (purchases == null) return;
    // confirmada a entrada com amigos, a mesa pode abrir a qualquer momento
    purchases.atTable = () =>
        _controller.phase != LobbyPhase.idle || _roomEntryPending;
    // a tela de pagamento não pode abrir por cima da mesa (SEC-R253-03)
    _controller.joinBlocker = () =>
        purchases.launchingSku != null ? kPurchaseOpeningNotice : null;
    purchases.opening.addListener(_onPurchaseOpening);
    _chips = ChipsController(
      api: PurchaseApi(rest),
      coordinator: purchases,
      isGuest: () => widget.account?.state != LinkState.linked,
      guestSource: widget.account,
    );
    _deliveries = purchases.deliveries.listen(_onDelivery);
    _detachPurchases = purchases.attach();
    _lifecycle = AppLifecycleListener(onResume: purchases.onResume);
  }

  /// Confirmei a entrada na partida da sala e a rodada ainda pode virar mesa. A folga cobre o débito.
  bool get _roomEntryPending {
    if (widget.social == null) return false;
    final room = _container.read(roomStoreProvider).room?.value;
    if (room == null) return false;
    if (room.phase == RoomPhase.starting) return true;
    if (room.phase == RoomPhase.playing &&
        (room.match?.seated ?? false) &&
        room.match?.tableId != _controller.leftTable) {
      return true;
    }
    final start = room.start;
    return start != null &&
        start.youConfirmed &&
        widget.hub.clock.serverNowMs() < start.deadline + 5000;
  }

  /// Relê a sala em cache quando ela ainda trava a entrada/compra (`APP-T7-11`), sem ignorar
  /// conta não pronta, leitura em andamento ou backoff ativo.
  void _refreshPendingRoom() {
    if (!_roomEntryPending) return;
    final roomState = _container.read(roomStoreProvider);
    if (!roomState.ready || !roomState.idle || roomState.autoRefreshPaused) {
      return;
    }
    unawaited(_container.read(roomStoreProvider.notifier).refresh());
  }

  /// A cobrança deixou de estar abrindo: o recado de espera sai.
  void _onPurchaseOpening() {
    if (widget.purchases?.opening.value ?? false) return;
    if (_controller.error == kPurchaseOpeningNotice) _controller.clearError();
  }

  /// Fichas compradas caíram: o saldo é o que o servidor devolveu.
  void _onDelivery(PurchaseDelivery d) {
    final balance = d.balance;
    if (balance != null) _wallet?.set(balance);
    if (d.isNew && _controller.inLobby) {
      _sfx.play(Sfx.purchase);
      _haptics.play(HapticKind.medium);
    }
  }

  /// Saldo, salas e `equipped` ao abrir o lobby e ao voltar para ele. Falha de rede deixa o que já
  /// estava na tela (lista local de salas incluída).
  ///
  /// Sem [wallet], quem chama cuida do saldo.
  Future<void> _loadHome({bool wallet = true}) async {
    final profile = _profile;
    if (profile == null) return;
    if (wallet) unawaited(_wallet?.refresh());
    _refreshPendingRoom();
    final saves = _nicknameSaves;
    try {
      final me = await profile.me();
      if (!mounted) return;
      _seatFree = me.seatedTableId == null;
      _equipped.applyFromServer(me.equipped);
      setState(() {
        _displayName = me.displayName;
        if (saves == _nicknameSaves) {
          _nickname = me.nickname;
          _nicknameNextChangeAt = me.nicknameNextChangeAt;
        }
        _social = widget.social != null && me.socialEnabled;
      });
      if (widget.social != null && !me.socialEnabled) {
        // SEC-S1-132: social confirmado desligado no /api/me descarta link pendente.
        _container.read(inviteLinkStoreProvider.notifier).clearPending();
      }
      widget.account?.applyMe(
        google: me.linkedGoogle,
        apple: me.linkedApple,
        deletionScheduledFor: me.deletionScheduledFor,
        seated: me.seatedTableId != null || !_controller.inLobby,
      );
      _maybeShowTutorial();
      _invitesErrorRetriedFor = null;
      _maybeOpenInvite(retryOnError: true);
    } on Object {
      // sem rede: tenta de novo na próxima abertura do lobby
    }
    try {
      final rooms = await profile.rooms();
      if (mounted) setState(() => _rooms = rooms);
    } on Object {
      // mantém a lista que já está na tela
    }
  }

  /// Sentou ou levantou. O sheet de ajustes é um só para o Perfil e a mesa: não passa aberto de um
  /// para o outro, e a confirmação de sair não sobrevive à mesa em que foi aberta. Na volta
  /// (botão, fim da mesa, expulsão ou `NOT_SEATED` depois de uma queda), o lobby é recarregado
  /// do servidor (P-483).
  void _onSeatChange() {
    if (_wasInLobby == _controller.inLobby) return;
    _wasInLobby = _controller.inLobby;
    widget.account?.atTable = !_wasInLobby;
    _closeSettings();
    _container.read(leaveConfirmOpenProvider.notifier).close();
    _recheck?.cancel();
    _seatFree = false;
    final visit = ++_tableVisit;
    if (!_wasInLobby) {
      // sentou: ao voltar, abre o lobby ou a sala de onde a mesa saiu (APP-T7-09)
      _page = _returnsToRoom ? LobbyPage.room : LobbyPage.lobby;
      _roomTableNotice = null;
      _roomTableLost = false;
      if (_returnsToRoom) {
        _container.read(roomStoreProvider.notifier).forgetRoom();
      }
      return;
    }
    if (_returnsToRoom) {
      // Entrega única para a sala; limpa o erro do controller para não vazar ao lobby (APP-T7-01).
      _roomTableNotice = _controller.error;
      _roomTableLost = _controller.seatLost;
      _controller.clearError();
    } else {
      _roomTableNotice = null;
      _roomTableLost = false;
    }
    if (_returnsToRoom &&
        _container.read(socialStoreProvider).friends == null) {
      unawaited(_container.read(socialStoreProvider.notifier).refresh());
    }
    unawaited(_loadHome(wallet: false));
    unawaited(_settleWallet(visit, 0));
  }

  /// A mesa é (ou era) a da sala de amigos, e a volta é para ela.
  bool get _returnsToRoom => _controller.privateTable && widget.social != null;

  /// Saldo depois da mesa: o que o `GET /api/wallet` devolver, sem conta no app. Consulta de novo
  /// enquanto houver `inPlay` (ou falha de rede). A primeira resposta sempre é confirmada: o
  /// servidor lê o saldo antes do escrow, e o cash-out pode terminar entre as duas leituras.
  Future<void> _settleWallet(int visit, int attempt) async {
    final profile = _profile;
    if (profile == null) return;
    int? inPlay;
    try {
      final w = await profile.wallet();
      if (!mounted || visit != _tableVisit) return;
      _wallet?.set(w.balance);
      inPlay = w.inPlay;
    } on Object {
      // sem rede: tenta de novo abaixo
    }
    if (!mounted || visit != _tableVisit) return;
    if (attempt > 0 && inPlay == 0) return;
    if (attempt >= kCashOutRechecks.length) return;
    _recheck = Timer(
      kCashOutRechecks[attempt],
      () => unawaited(_settleWallet(visit, attempt + 1)),
    );
  }

  void _closeSettings() =>
      _container.read(settingsSheetOpenProvider.notifier).close();

  void _go(LobbyPage page) {
    if (_page == page) return;
    final leavingHome = _page == LobbyPage.lobby;
    if (_page == LobbyPage.room) {
      _roomTableNotice = null;
      _roomTableLost = false;
    }
    setState(() => _page = page);
    if (page == LobbyPage.lobby && !leavingHome) unawaited(_loadHome());
    if (page == LobbyPage.shop) _refreshPendingRoom();
  }

  /// A mesa deve aparecer e o store não tem snapshot (chegou antes de o store existir, ou se
  /// perdeu): pede `Resync` em vez de ficar em "Sincronizando a mesa..." (docs/05 §4.3, P-34).
  /// A resposta é o snapshot (entra pelo `events`, como qualquer outro) ou `NOT_SEATED` (o
  /// `LobbyController` volta ao lobby com o aviso). Se a chamada falhar, o próximo `connected`
  /// tenta de novo; a reconexão também traz o snapshot sozinha. [initialTable] só vale na montagem.
  void _ensureTable([String? initialTable]) {
    if (_syncing || _store.read() != null) return;
    final table = _controller.inLobby ? initialTable : _controller.tableId;
    if (table == null || widget.hub.status != HubStatus.connected) return;
    _syncing = true;
    unawaited(
      widget.hub
          .resync(table)
          .then<void>((_) {}, onError: (Object _) {})
          .whenComplete(() {
            _syncing = false;
          }),
    );
  }

  /// De volta ao lobby (saiu ou foi removido): descarta o cache da mesa.
  void _forgetTable() {
    if (_controller.inLobby && _store.read() != null) {
      _container.read(tableStoreProvider.notifier).clear();
    }
  }

  @override
  void dispose() {
    widget.account?.removeListener(_onCoverChange);
    unawaited(_statusSub?.cancel());
    _auth?.removeListener(_onCoverChange);
    _recheck?.cancel();
    _notices
      ..removeListener(_maybeShowTutorial)
      ..dispose();
    _controller
      ..removeListener(_onSeatChange)
      ..removeListener(_forgetTable)
      ..removeListener(_ensureTable)
      ..removeListener(_maybeShowTutorial)
      ..dispose();
    _shop?.dispose();
    _lifecycle?.dispose();
    widget.purchases?.opening.removeListener(_onPurchaseOpening);
    _detachPurchases?.call();
    unawaited(_deliveries?.cancel());
    _chips?.dispose();
    _rewards?.dispose();
    _musicLifecycle.dispose();
    unawaited(_music.dispose());
    _wallet?.dispose();
    _equipped.dispose();
    _haptics.dispose();
    _probeSub?.close();
    _probe?.dispose();
    _store.close();
    _detachPushDeparture?.call();
    _container.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return UncontrolledProviderScope(
      container: _container,
      child: TableThemeScope(
        store: _equipped,
        child: _ReduceMotionScope(
          child: PixelGrid(
            child: Stack(
              fit: StackFit.expand,
              children: <Widget>[
                ListenableBuilder(
                  listenable: Listenable.merge(<Listenable>[
                    _controller,
                    _notices,
                  ]),
                  builder: (context, _) {
                    if (_controller.inLobby) return _lobbyPage();
                    final waiting = _controller.awaitingFirstHand;
                    final table = TableScreen(
                      error: _controller.error,
                      covered: _covered,
                      // na procura, o voltar do sistema é dela
                      noticeOpen: waiting || _notices.current != null,
                      onLeave: _controller.phase == LobbyPhase.leaving
                          ? null
                          : _controller.leave,
                      onLeaveSettledHand:
                          _controller.phase == LobbyPhase.leaving
                          ? null
                          : _controller.leaveSettledHand,
                    );
                    final probe = _probe;
                    return Stack(
                      fit: StackFit.expand,
                      children: [
                        // montada desde já: a 1ª mão anima inteira quando a procura sai
                        table,
                        if (waiting) _searching(),
                        if (probe != null) SyncProbeBadge(probe: probe),
                      ],
                    );
                  },
                ),
                TableNoticeHost(notices: _notices),
              ],
            ),
          ),
        ),
      ),
    );
  }

  void _click() => _sfx.play(Sfx.ui);

  /// Procura de mesa por cima da mesa que ainda não começou. `Sair da fila` e o voltar do sistema
  /// levantam sem confirmação: não há mão em jogo, e o buy-in volta pelo servidor.
  Widget _searching() {
    final leave = _controller.phase == LobbyPhase.leaving
        ? null
        : _controller.leave;
    return PopScope(
      canPop: _covered,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && _notices.current == null) leave?.call();
      },
      child: BlockSemantics(
        // nenhum toque passa para a mesa de baixo
        child: GestureDetector(
          behavior: HitTestBehavior.opaque,
          onTap: () {},
          excludeFromSemantics: true,
          child: QueueScreen(
            content: QueueContent(
              buyIn: _controller.requestedBuyIn,
              backSku: _equipped.skuOf(CosmeticType.cardBack),
              error: _controller.error,
              cancel: ClareiraButton(
                label: 'Sair da fila',
                onTap: leave == null
                    ? null
                    : () {
                        _click();
                        leave();
                      },
              ),
            ),
          ),
        ),
      ),
    );
  }

  /// [page] com o sheet de ajustes por cima (P-422). O voltar do sistema fecha primeiro o sheet;
  /// sem [back] (lobby), com o sheet fechado ele segue para o sistema.
  Widget _withSettings(VoidCallback? back, Widget page) => Consumer(
    builder: (context, ref, child) => PopScope(
      canPop: back == null && !ref.watch(settingsSheetOpenProvider),
      onPopInvokedWithResult: (didPop, _) {
        // a tela de conta, o aviso de mesa e o tutorial por cima tratam o voltar deles
        if (didPop || _pageCovered) return;
        _container.read(settingsSheetOpenProvider)
            ? _closeSettings()
            : back?.call();
      },
      child: child!,
    ),
    child: Stack(
      fit: StackFit.expand,
      children: <Widget>[
        page,
        SettingsSheetHost(onClick: _click),
      ],
    ),
  );

  /// Algo por cima da tela aberta fica com o voltar do sistema.
  bool get _pageCovered =>
      _accountCovers || _notices.current != null || _page == LobbyPage.tutorial;

  void _openSettings() {
    _click();
    _container.read(settingsSheetOpenProvider.notifier).open();
  }

  /// A tela aberta, com o popup do tutorial por cima de onde ele foi chamado.
  Widget _lobbyPage() {
    final tutorial = _page == LobbyPage.tutorial;
    return Stack(
      fit: StackFit.expand,
      children: <Widget>[
        // por baixo do popup, a tela fica parada
        TickerMode(
          enabled: !tutorial,
          child: _pageOf(tutorial ? _tutorialReturn : _page),
        ),
        if (tutorial)
          TutorialScreen(
            onClose: _closeTutorial,
            onClick: _click,
            canHandleBack: () => !_covered && _notices.current == null,
          ),
      ],
    );
  }

  Widget _pageOf(LobbyPage page) {
    final shop = _shop;
    final rewards = _rewards;
    final wallet = _wallet;
    if (shop == null || rewards == null || wallet == null) {
      return _withSettings(
        null,
        LobbyScreen(
          controller: _controller,
          rooms: _rooms,
          onClick: _click,
          onTutorial: _openTutorial,
          onSettings: _container.read(settingsSheetOpenProvider.notifier).open,
          canHandleBack: () => !_pageCovered,
        ),
      );
    }
    void back() => _go(LobbyPage.lobby);
    // Voltar do sistema (Android) nas telas internas volta ao lobby em vez de sair do app.
    Widget inner(Widget page, {VoidCallback? systemBack}) => PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && !_pageCovered) (systemBack ?? back)();
      },
      child: page,
    );
    switch (page) {
      case LobbyPage.rewards:
        return inner(RewardsScreen(controller: rewards, onBack: back));
      case LobbyPage.shop:
        return inner(
          ShopScreen(controller: shop, onBack: back, chips: _chips),
          // a confirmação de compra e a mesa experimentada fecham antes de sair (SEC-1)
          systemBack: () {
            if (!shop.closeOverlay()) back();
          },
        );
      case LobbyPage.profile:
        return _withSettings(
          () => _go(_profileReturn),
          ProfileScreen(
            displayName: _nickname ?? _displayName,
            equipped: _equipped,
            wallet: wallet,
            nameOf: (sku) {
              for (final i in shop.items) {
                if (i.sku == sku) return i.name;
              }
              return sku;
            },
            onBack: () => _go(_profileReturn),
            onShop: () => _go(LobbyPage.shop),
            rewarded: widget.rewarded,
            onLicenses: () => _go(LobbyPage.licenses),
            onTutorial: () {
              _click();
              _openTutorial();
            },
            account: widget.account,
            onSettings: _openSettings,
            onEditNickname: _social ? _editNickname : null,
          ),
        );
      case LobbyPage.nickname:
        // a própria tela trata o voltar do sistema (janela → Perfil)
        return NicknameScreen(
          generatedName: _displayName,
          nickname: _nickname,
          nextChangeAt: _nicknameNextChangeAt,
          clock: widget.hub.clock,
          avatarSku: _equipped.skuOf(CosmeticType.avatar),
          onCancel: () => _go(LobbyPage.profile),
          onSaved: () => _go(_nicknameReturn),
          onClick: _click,
          canHandleBack: () => !_pageCovered,
        );
      case LobbyPage.friends:
        // a própria tela trata o voltar do sistema (janela → parte da tela → lobby)
        return FriendsScreen(
          nickname: _nickname,
          avatarSku: _equipped.skuOf(CosmeticType.avatar),
          onBack: back,
          onProfile: () => _openProfile(LobbyPage.friends),
          onClick: _click,
          canHandleBack: () => !_pageCovered,
        );
      case LobbyPage.room:
        // a própria tela trata o voltar do sistema (janela → parte da tela → Amigos)
        return Consumer(
          builder: (context, ref, _) => PrivateRoomScreen(
            friends:
                ref.watch(socialStoreProvider).friends?.value?.friends ??
                const <Friend>[],
            share: openShareSheet,
            tableNotice: _roomTableNotice,
            tableLost: _roomTableLost,
            onBack: () {
              _controller.clearError();
              _go(LobbyPage.friends);
            },
            onClick: _click,
            canHandleBack: () => !_pageCovered,
          ),
        );
      case LobbyPage.licenses:
        // a própria tela trata o voltar do sistema (texto da licença → lista → Perfil)
        return LicensesScreen(onBack: () => _go(LobbyPage.profile));
      case LobbyPage.tutorial: // é um popup sobre a tela de origem
      case LobbyPage.lobby:
        return _withSettings(
          null,
          LobbyScreen(
            controller: _controller,
            rooms: _rooms,
            wallet: wallet,
            displayName: _nickname ?? _displayName,
            avatarSku: _equipped.skuOf(CosmeticType.avatar),
            onRewards: () => _go(LobbyPage.rewards),
            onShop: () => _go(LobbyPage.shop),
            onProfile: () => _openProfile(LobbyPage.lobby),
            onFriends: _social ? () => _go(LobbyPage.friends) : null,
            onSettings: _container
                .read(settingsSheetOpenProvider.notifier)
                .open,
            onClick: _click,
            onTutorial: _openTutorial,
            canHandleBack: () => !_pageCovered,
            backSku: _equipped.skuOf(CosmeticType.cardBack),
          ),
        );
    }
  }
}

/// "Reduzir movimento" (`docs/05` §5.5) também fora da mesa: o fundo do lobby e as telas internas
/// leem `MediaQuery.disableAnimations`.
class _ReduceMotionScope extends ConsumerWidget {
  const _ReduceMotionScope({required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final reduce = ref.watch(juiceSettingsProvider).reduceMotionIn(context);
    return MediaQuery(
      data: MediaQuery.of(context).copyWith(disableAnimations: reduce),
      child: child,
    );
  }
}

/// Selo da sonda de sincronia (só em build de playtest): `SYNC ✓n ✗n ~n` no canto esquerdo, abaixo
/// da barra do topo. Tocar copia o relatório (`SyncProbe.report`) para colar no
/// `docs/qa/m3-playtest.md`. Não é UI do produto: nunca aparece sem `SYNC_PROBE=true`.
class SyncProbeBadge extends StatelessWidget {
  const SyncProbeBadge({super.key, required this.probe});

  final SyncProbe probe;

  @override
  Widget build(BuildContext context) {
    return Align(
      alignment: const Alignment(-1, -0.78),
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: () => Clipboard.setData(ClipboardData(text: probe.report())),
        child: ListenableBuilder(
          listenable: probe,
          builder: (context, _) => ColoredBox(
            color: probe.desync > 0
                ? const Color(0xCCB0182B)
                : const Color(0x99000000),
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 2),
              child: Text(
                'SYNC ✓${probe.ok} ✗${probe.desync} ~${probe.skipped}',
                style: const TextStyle(
                  fontSize: 10,
                  color: Color(0xFFFFFFFF),
                  decoration: TextDecoration.none,
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
