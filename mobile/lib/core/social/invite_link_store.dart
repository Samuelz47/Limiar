import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'account_scope.dart';
import 'invite_link_parser.dart';
import 'invite_link_platform.dart';
import 'room_links.dart';
import 'room_store.dart';
import 'social_store.dart';

/// Prazo máximo de um link pendente em memória antes de ser descartado (SEC-S1-132, SEC-S1-143).
const Duration kInviteLinkTtl = Duration(minutes: 10);

final Stopwatch _monotonic = Stopwatch()..start();

/// Relógio monotônico em memória (imune a atraso/adianto da hora do aparelho — SEC-S1-143).
final inviteLinkClockProvider = Provider<Duration Function()>(
  (ref) => () => _monotonic.elapsed,
);

final inviteLinkStoreProvider =
    NotifierProvider<InviteLinkStore, InviteLinkState>(InviteLinkStore.new);

class InviteLinkState {
  const InviteLinkState({this.lastHandled, this.receivedAt});

  /// Último link nativo pendente nesta conta (evita processar duas vezes enquanto está aberto;
  /// limpo ao dispensar, concluir, expirar ou falhar — SEC-S1-133).
  final ParsedInviteLink? lastHandled;

  /// Marca monotônica de chegada de [lastHandled], para expirar após [kInviteLinkTtl] (SEC-S1-143).
  final Duration? receivedAt;
}

/// Coordena links vindos do sistema operacional (Android App Links e iOS Universal Links):
/// - valida com [InviteLinkParser] (mesmos leitores do QR e do código colado);
/// - ignora em silêncio link hostil, malformado, de outro host ou sem código;
/// - nunca chama o servidor sozinho (só prepara a confirmação em [SocialStore] ou [RoomStore]);
/// - em dois links seguidos, vale o último (descartando apenas a pendência vinda de link anterior);
/// - não processa o mesmo link duas vezes enquanto pendente, mas limpa após dispensa/conclusão/falha;
/// - expira pendência em memória após [kInviteLinkTtl] sem apagar código digitado depois;
/// - descarta pendências em troca de conta, bloqueio de idade ou social desligado.
class InviteLinkStore extends Notifier<InviteLinkState> {
  AccountScope? _account;
  InviteLinkPlatform? _platform;
  InviteLinkParser? _parser;
  Duration Function() _now = () => _monotonic.elapsed;
  AccountOwner? _owner;
  int _generation = 0;
  Object _epoch = Object();
  Future<void>? _pulling;
  bool _pullAgain = false;
  Timer? _ttlTimer;

  /// Referência exata da entrada criada por este store (SEC-S1-143: nunca apaga código digitado).
  PendingFriendInvite? _ownedFriendInvite;
  RoomEntry? _ownedRoomEntry;

  @override
  InviteLinkState build() {
    final social = ref.watch(socialServicesProvider);
    final platform = ref.watch(inviteLinkPlatformProvider);
    _now = ref.watch(inviteLinkClockProvider);
    _platform = platform;
    _epoch = Object();
    _pulling = null;
    _pullAgain = false;
    _ownedFriendInvite = null;
    _ownedRoomEntry = null;
    _ttlTimer?.cancel();
    _ttlTimer = null;
    if (social == null) {
      _account = null;
      _parser = null;
      _owner = null;
      _generation = 0;
      return const InviteLinkState();
    }
    final account = _account = AccountScope(
      session: social.session,
      age: social.age,
      rest: social.rest,
    );
    _parser = InviteLinkParser.from(
      friendLinks: social.links,
      roomLinks: RoomInviteLinks(social.links.siteHost),
    );
    _owner = account.owner;
    _generation = social.session.accountGeneration;
    account.addListener(_syncAccess);
    final stopListening = platform.listen(_onPlatformLink);

    // SEC-S1-133 e SEC-S1-143: se o convite do link for dispensado, concluído ou trocado por
    // código digitado/QR, solta a posse e cancela o temporizador imediatamente.
    ref.listen(socialStoreProvider, (previous, next) {
      if (_ownedFriendInvite != null &&
          !identical(next.pendingInvite, _ownedFriendInvite)) {
        _ownedFriendInvite = null;
        _resetTracking();
      }
    });
    ref.listen(roomStoreProvider, (previous, next) {
      if (_ownedRoomEntry != null &&
          !identical(next.pendingEntry, _ownedRoomEntry)) {
        _ownedRoomEntry = null;
        _resetTracking();
        return;
      }
      if (state.lastHandled?.kind == InviteLinkKind.room &&
          next.invites is AsyncError &&
          previous?.invites is! AsyncError) {
        // Falha ao consultar convites: limpa lastHandled para novo toque tentar de novo.
        state = InviteLinkState(receivedAt: state.receivedAt);
      }
    });

    final epoch = _epoch;
    ref.onDispose(() {
      _epoch = Object();
      _pulling = null;
      _ownedFriendInvite = null;
      _ownedRoomEntry = null;
      _ttlTimer?.cancel();
      _ttlTimer = null;
      account.removeListener(_syncAccess);
      stopListening();
    });
    scheduleMicrotask(() {
      if (identical(_epoch, epoch)) unawaited(pull());
    });
    return const InviteLinkState();
  }

  void _onPlatformLink() => unawaited(pull());

  /// Busca qualquer link pendente no canal nativo (abertura a frio, segundo plano ou volta).
  Future<void> pull() {
    final platform = _platform;
    if (platform == null || _account == null) return Future<void>.value();
    final running = _pulling;
    if (running != null) {
      _pullAgain = true;
      return running;
    }
    final epoch = _epoch;
    late final Future<void> work;
    work = _drain(platform, epoch).whenComplete(() {
      if (identical(_pulling, work)) _pulling = null;
    });
    return _pulling = work;
  }

  Future<void> _drain(InviteLinkPlatform platform, Object epoch) async {
    do {
      _pullAgain = false;
      final raw = await platform.takeLink();
      if (!identical(_epoch, epoch) || !ref.mounted) return;
      if (raw != null) receive(raw);
    } while (identical(_epoch, epoch) && ref.mounted && _pullAgain);
  }

  /// Processa uma URL vinda do sistema. Retorna `true` só se preparou uma nova confirmação.
  bool receive(String raw) {
    final account = _account;
    final parser = _parser;
    if (account == null || parser == null || account.blocked) return false;
    expireIfStale();
    final parsed = parser.parse(raw);
    if (parsed == null) return false;
    if (state.lastHandled == parsed && _stillPending(parsed)) return false;

    final canonical = parser.canonicalUrl(parsed);
    final accepted = switch (parsed.kind) {
      InviteLinkKind.friend => _dispatchFriend(canonical),
      InviteLinkKind.room => _dispatchRoom(canonical),
    };
    if (!accepted) return false;
    final receivedAt = _now();
    _scheduleTtl();
    state = InviteLinkState(lastHandled: parsed, receivedAt: receivedAt);
    return true;
  }

  bool _stillPending(ParsedInviteLink parsed) => switch (parsed.kind) {
    InviteLinkKind.friend =>
      _ownedFriendInvite != null &&
          identical(
            ref.read(socialStoreProvider).pendingInvite,
            _ownedFriendInvite,
          ) &&
          _ownedFriendInvite!.code == parsed.code,
    InviteLinkKind.room =>
      _ownedRoomEntry != null &&
          identical(ref.read(roomStoreProvider).pendingEntry, _ownedRoomEntry) &&
          _ownedRoomEntry is RoomLinkEntry &&
          (_ownedRoomEntry! as RoomLinkEntry).code == parsed.code,
  };

  /// Descarta o link pendente se já tiver passado de [kInviteLinkTtl] ou se o relógio recuou (SEC-S1-143).
  bool expireIfStale() {
    final receivedAt = state.receivedAt;
    if (receivedAt == null) return false;
    final elapsed = _now() - receivedAt;
    if (elapsed >= Duration.zero && elapsed < kInviteLinkTtl) return false;
    clearPending();
    return true;
  }

  /// Descarta apenas a pendência vinda deste store (nunca apaga código digitado/QR — SEC-S1-143).
  void clearPending() {
    final ownedFriend = _ownedFriendInvite;
    final ownedRoom = _ownedRoomEntry;
    _ownedFriendInvite = null;
    _ownedRoomEntry = null;
    _resetTracking();
    if (!ref.mounted) return;
    if (ownedFriend != null &&
        identical(ref.read(socialStoreProvider).pendingInvite, ownedFriend)) {
      ref.read(socialStoreProvider.notifier).dismissInvite(ownedFriend);
    }
    if (ownedRoom != null &&
        identical(ref.read(roomStoreProvider).pendingEntry, ownedRoom)) {
      ref.read(roomStoreProvider.notifier).dismissEntry(ownedRoom);
    }
  }

  void _resetTracking() {
    _ttlTimer?.cancel();
    _ttlTimer = null;
    if (ref.mounted &&
        (state.lastHandled != null || state.receivedAt != null)) {
      state = const InviteLinkState();
    }
  }

  void _scheduleTtl() {
    _ttlTimer?.cancel();
    final epoch = _epoch;
    _ttlTimer = Timer(kInviteLinkTtl, () {
      // SEC-S1-143: o temporizador descarta direto sem depender do relógio.
      if (identical(_epoch, epoch) && ref.mounted) clearPending();
    });
  }

  bool _dispatchFriend(String canonical) {
    final accepted = ref
        .read(socialStoreProvider.notifier)
        .receiveLink(canonical);
    if (!accepted) return false;
    final prevRoom = _ownedRoomEntry;
    _ownedFriendInvite = ref.read(socialStoreProvider).pendingInvite;
    _ownedRoomEntry = null;
    if (prevRoom != null &&
        identical(ref.read(roomStoreProvider).pendingEntry, prevRoom)) {
      ref.read(roomStoreProvider.notifier).dismissEntry(prevRoom);
    }
    return true;
  }

  bool _dispatchRoom(String canonical) {
    final accepted = ref
        .read(roomStoreProvider.notifier)
        .receiveLink(canonical, fromSystemLink: true);
    if (!accepted) return false;
    final prevFriend = _ownedFriendInvite;
    _ownedRoomEntry = ref.read(roomStoreProvider).pendingEntry;
    _ownedFriendInvite = null;
    if (prevFriend != null &&
        identical(ref.read(socialStoreProvider).pendingInvite, prevFriend)) {
      ref.read(socialStoreProvider.notifier).dismissInvite(prevFriend);
    }
    return true;
  }

  void _syncAccess() {
    final account = _account;
    if (account == null) return;
    final owner = account.owner;
    final generation = account.session.accountGeneration;
    final changed =
        (_owner != null && _owner != owner) || generation != _generation;
    _owner = owner;
    _generation = generation;
    if (!changed && !account.blocked) return;

    // Troca de conta ou bloqueio de idade: descarta pendência em Dart e limpa o slot nativo.
    _epoch = Object();
    _pulling = null;
    _pullAgain = false;
    clearPending();
    if (account.blocked) {
      unawaited(_platform?.takeLink());
    }
  }
}
