import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'account_scope.dart';
import 'invite_link_parser.dart';
import 'invite_link_platform.dart';
import 'room_links.dart';
import 'room_store.dart';
import 'social_store.dart';

final inviteLinkStoreProvider =
    NotifierProvider<InviteLinkStore, InviteLinkState>(InviteLinkStore.new);

class InviteLinkState {
  const InviteLinkState({this.lastHandled});

  /// Último link nativo aceito nesta conta, para evitar processar o mesmo link duas vezes.
  final ParsedInviteLink? lastHandled;
}

/// Coordena links vindos do sistema operacional (Android App Links e iOS Universal Links):
/// - valida com [InviteLinkParser] (mesmos leitores do QR e do código colado);
/// - ignora em silêncio link hostil, malformado, de outro host ou sem código;
/// - nunca chama o servidor sozinho (só prepara a confirmação em [SocialStore] ou [RoomStore]);
/// - em dois links seguidos, vale o último (descartando pendência do outro tipo);
/// - não processa o mesmo link duas vezes;
/// - descarta pendências em troca de conta ou bloqueio de idade.
class InviteLinkStore extends Notifier<InviteLinkState> {
  AccountScope? _account;
  InviteLinkPlatform? _platform;
  InviteLinkParser? _parser;
  AccountOwner? _owner;
  int _generation = 0;
  Object _epoch = Object();
  Future<void>? _pulling;
  bool _pullAgain = false;

  @override
  InviteLinkState build() {
    final social = ref.watch(socialServicesProvider);
    final platform = ref.watch(inviteLinkPlatformProvider);
    _platform = platform;
    _epoch = Object();
    _pulling = null;
    _pullAgain = false;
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
    platform.listen(_onPlatformLink);
    final epoch = _epoch;
    ref.onDispose(() {
      _epoch = Object();
      _pulling = null;
      account.removeListener(_syncAccess);
      platform.listen(null);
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
    final parsed = parser.parse(raw);
    if (parsed == null) return false;
    if (state.lastHandled == parsed) return false;

    final canonical = parser.canonicalUrl(parsed);
    final accepted = switch (parsed.kind) {
      InviteLinkKind.friend => _dispatchFriend(canonical),
      InviteLinkKind.room => _dispatchRoom(canonical),
    };
    if (!accepted) return false;
    state = InviteLinkState(lastHandled: parsed);
    return true;
  }

  bool _dispatchFriend(String canonical) {
    final accepted = ref.read(socialStoreProvider.notifier).receiveLink(canonical);
    if (!accepted) return false;
    final pendingRoom = ref.read(roomStoreProvider).pendingEntry;
    if (pendingRoom != null) {
      ref.read(roomStoreProvider.notifier).dismissEntry(pendingRoom);
    }
    return true;
  }

  bool _dispatchRoom(String canonical) {
    final accepted = ref.read(roomStoreProvider.notifier).receiveLink(canonical);
    if (!accepted) return false;
    final pendingFriend = ref.read(socialStoreProvider).pendingInvite;
    if (pendingFriend != null) {
      ref.read(socialStoreProvider.notifier).dismissInvite(pendingFriend);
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

    // Troca de conta ou bloqueio de idade: descarta qualquer link pendente e limpa deduplicação.
    _epoch = Object();
    _pulling = null;
    _pullAgain = false;
    state = const InviteLinkState();
    final pendingFriend = ref.read(socialStoreProvider).pendingInvite;
    if (pendingFriend != null) {
      ref.read(socialStoreProvider.notifier).dismissInvite(pendingFriend);
    }
    final pendingRoom = ref.read(roomStoreProvider).pendingEntry;
    if (pendingRoom != null) {
      ref.read(roomStoreProvider.notifier).dismissEntry(pendingRoom);
    }
  }
}
