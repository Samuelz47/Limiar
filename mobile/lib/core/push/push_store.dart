import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../social/account_scope.dart';
import '../social/room_store.dart';
import 'push_api.dart';
import 'push_platform.dart';

/// A composição do app injeta os serviços quando ligar os avisos. Null: o canal nativo nem é chamado.
final pushServicesProvider = Provider<PushServices?>((ref) => null);

final pushStoreProvider = NotifierProvider<PushStore, PushState>(PushStore.new);

/// Conta que ligou os avisos neste aparelho. Só ela registra o token nas aberturas seguintes.
const String kPushOwnerNote = 'push_owner';

/// Último a ouvir cada canal. O lobby da conta nova nasce antes de o da anterior ser descartado, e o
/// descarte atrasado não pode desligar o ouvinte novo.
final _listeners = Expando<PushStore>();

class PushServices {
  const PushServices({
    required this.account,
    required this.platform,
    required this.os,
  });

  final AccountScope account;
  final PushPlatform platform;

  /// `android` ou `ios`.
  final String os;
}

class PushState {
  const PushState({
    this.ready = false,
    this.busy = false,
    this.permission,
    this.registered = false,
    this.preferences,
    this.openedInviteId,
    this.actionError,
  });

  /// Idade liberada e sessão autenticada.
  final bool ready;
  final bool busy;

  /// Null antes de consultar.
  final PushPermission? permission;

  /// O servidor aceitou o token deste aparelho nesta execução.
  final bool registered;
  final AsyncValue<PushPreferences>? preferences;

  /// Convite da notificação tocada, só para achá-lo em `GET /api/invites`. Tocar não aceita.
  final String? openedInviteId;
  final PushException? actionError;

  PushState copyWith({
    bool? ready,
    bool? busy,
    PushPermission? permission,
    bool? registered,
    AsyncValue<PushPreferences>? preferences,
    String? Function()? openedInviteId,
    PushException? Function()? actionError,
  }) => PushState(
    ready: ready ?? this.ready,
    busy: busy ?? this.busy,
    permission: permission ?? this.permission,
    registered: registered ?? this.registered,
    preferences: preferences ?? this.preferences,
    openedInviteId: openedInviteId == null
        ? this.openedInviteId
        : openedInviteId(),
    actionError: actionError == null ? this.actionError : actionError(),
  );
}

class PushStore extends Notifier<PushState> {
  PushServices? _services;
  AccountOwner? _owner;

  /// Muda com a conta e no descarte: o que começou antes não publica mais nada.
  Object _epoch = Object();
  Object? _operation;
  Object? _departure;

  /// Registro e remoção do token, um de cada vez e na ordem.
  Future<void> _device = Future<void>.value();
  String? _token;

  @override
  PushState build() {
    final services = _services = ref.watch(pushServicesProvider);
    _epoch = Object();
    _operation = null;
    _departure = null;
    _token = null;
    _owner = services?.account.owner;
    if (services == null) return const PushState();
    services.account.addListener(_syncAccess);
    _listeners[services.platform] = this;
    services.platform.listen(_onEvent);
    ref.onDispose(() {
      _epoch = Object();
      _operation = null;
      _departure = null;
      services.account.removeListener(_syncAccess);
      if (identical(_listeners[services.platform], this)) {
        _listeners[services.platform] = null;
        services.platform.listen(null);
      }
    });
    final ready = services.account.ready;
    if (ready) scheduleMicrotask(_resumeIf(_epoch));
    return PushState(ready: ready);
  }

  void Function() _resumeIf(Object epoch) => () {
    if (identical(_epoch, epoch)) unawaited(refresh());
  };

  void _syncAccess() {
    final account = _services!.account;
    final owner = account.owner;
    final changed = _owner != null && _owner != owner;
    _owner = owner;
    final becameReady = account.ready && (changed || !state.ready);
    if (changed || account.blocked) {
      _epoch = Object();
      _operation = null;
      _departure = null;
      state = PushState(ready: account.ready);
      // Após a saída, invalida também o token nativo. Se falhar, _forget mantém a nota para tentar de novo.
      unawaited(_enqueue(_forget));
    } else if (state.ready != account.ready) {
      state = state.copyWith(ready: account.ready);
    }
    if (becameReady) scheduleMicrotask(_resumeIf(_epoch));
  }

  void _onEvent(PushEvent event) {
    if (_services?.account.ready != true) return; // o toque espera no nativo
    switch (event) {
      case PushEvent.tapped:
        unawaited(_openTap().then((opened) => opened ? _readInvites() : null));
      case PushEvent.received:
        unawaited(_readInvites());
      case PushEvent.tokenChanged:
        unawaited(_registerIfOwner());
    }
  }

  /// Para a volta ao app: relê a permissão, o toque, os convites e renova o registro de quem já ligou
  /// os avisos. Nunca pede permissão.
  Future<void> refresh() async {
    final services = _services;
    if (services == null || !services.account.ready) return;
    final epoch = _epoch;
    await _openTap();
    await _readInvites();
    if (!identical(_epoch, epoch)) return;
    final permission = await services.platform.permission();
    if (!identical(_epoch, epoch)) return;
    state = state.copyWith(permission: permission);
    await _registerIfOwner();
  }

  Future<bool> _openTap() async {
    final epoch = _epoch;
    final inviteId = parsePushInvite(await _services!.platform.takeTap());
    if (inviteId == null || !identical(_epoch, epoch)) return false;
    state = state.copyWith(openedInviteId: () => inviteId);
    return true;
  }

  Future<void> _readInvites() async {
    if (ref.mounted) {
      await ref.read(roomStoreProvider.notifier).refreshInvites();
    }
  }

  void clearOpenedInvite(String inviteId) {
    if (state.openedInviteId == inviteId) {
      state = state.copyWith(openedInviteId: () => null);
    }
  }

  /// "Avisar quando um amigo me chamar": o único caminho que mostra o pedido do sistema, e só na
  /// primeira vez. Quem recusou vai pelos ajustes ([openSettings]).
  Future<bool> enable() async =>
      await _run((api, isCurrent) async {
        final services = _services!;
        var permission = await services.platform.permission();
        if (!isCurrent()) return false;
        if (permission == PushPermission.notDetermined) {
          permission = await services.platform.requestPermission();
          if (!isCurrent()) return false;
        }
        state = state.copyWith(permission: permission);
        if (permission != PushPermission.granted) return false;
        await services.account.session.writeNote(kPushOwnerNote, _owner!.id);
        if (!isCurrent()) return false;
        await _enqueue(() => _register(api, isCurrent));
        return isCurrent() && state.registered;
      }) ??
      false;

  /// Desliga neste aparelho por escolha do jogador.
  Future<bool> disable() async =>
      await _run((api, isCurrent) async {
        await _enqueue(() async {
          final platform = _services!.platform;
          try {
            final token = _token ?? (await platform.token())?.value;
            if (token != null && isCurrent()) await api.remove(token);
          } finally {
            await _forget();
          }
        });
        return true;
      }) ??
      false;

  /// Desliga o registro no servidor antes da troca ou exclusão, guardando a intenção local
  /// até o servidor decidir. Se a conta ficar, a função devolvida renova o registro.
  Future<void Function()?> disableForAccountDeparture(
    String owner,
    String access,
  ) async {
    final services = _services;
    if (services == null || !services.account.ready || _owner?.id != owner) {
      return null;
    }
    final departure = _departure = Object();
    bool isCurrent() =>
        identical(_departure, departure) && services.account.ready;
    var withinDeadline = true;
    try {
      await _enqueue(() async {
        if (!withinDeadline || !isCurrent()) return;
        final enabledBy = await _readOwner();
        if (!withinDeadline || !isCurrent() || enabledBy != owner) return;
        final token = _token ?? (await services.platform.token())?.value;
        if (!withinDeadline || !isCurrent() || token == null) return;
        state = state.copyWith(registered: false);
        await PushApi.withAccess(
          services.account.rest,
          access,
          os: services.os,
        ).remove(token);
      }).timeout(const Duration(milliseconds: 500));
    } on Object {
      // A saída segue. Se ela falhar, o registro será refeito mesmo se a remoção tiver chegado.
    } finally {
      withinDeadline = false;
    }
    return () {
      if (!identical(_departure, departure)) return;
      _departure = null;
      unawaited(_registerIfOwner().then<void>((_) {}, onError: (Object _) {}));
    };
  }

  Future<bool> openSettings() async =>
      await _services?.platform.openSettings() ?? false;

  Future<void> loadPreferences() async => _run((api, isCurrent) async {
    try {
      final value = await api.preferences();
      if (isCurrent()) state = state.copyWith(preferences: AsyncData(value));
    } on PushException catch (error, stack) {
      if (isCurrent()) {
        state = state.copyWith(preferences: AsyncError(error, stack));
      }
    }
  });

  Future<bool> setPreferences(PushPreferences value) async =>
      await _run((api, isCurrent) async {
        await api.setPreferences(value);
        if (isCurrent()) state = state.copyWith(preferences: AsyncData(value));
        return true;
      }) ??
      false;

  // --- token ---

  Future<void> _enqueue(Future<void> Function() job) {
    final run = _device.then((_) => job());
    _device = run.then<void>((_) {}, onError: (Object _) {});
    return run;
  }

  /// Só registra para a conta que ligou os avisos. Aviso ligado por outra conta é desfeito.
  Future<void> _registerIfOwner() {
    final services = _services!;
    final epoch = _epoch;
    final owner = _owner;
    bool isCurrent() =>
        identical(_epoch, epoch) &&
        _departure == null &&
        services.account.ready;
    return _enqueue(() async {
      if (!isCurrent() || owner == null) return;
      final enabledBy = await _readOwner();
      if (!isCurrent() || enabledBy == null) return;
      if (enabledBy != owner.id) return _forget();
      if (state.permission != PushPermission.granted) return;
      try {
        await _register(_api(isCurrent), isCurrent);
      } on PushException {
        // a próxima volta ao app tenta de novo
      }
    });
  }

  Future<void> _register(PushApi api, bool Function() isCurrent) async {
    final token = await _services!.platform.token();
    if (!isCurrent()) return;
    if (token == null) {
      state = state.copyWith(registered: false);
      return;
    }
    final previous = _token;
    if (previous == token.value && state.registered) return;
    await api.register(token);
    if (!isCurrent()) return;
    _token = token.value;
    state = state.copyWith(registered: true);
    if (previous != null && previous != token.value) {
      try {
        await api.remove(previous);
      } on PushException {
        // o provedor avisa o servidor que o token antigo não existe mais
      }
    }
  }

  /// Se o aparelho não conseguiu apagar, a nota fica e a próxima abertura tenta de novo.
  Future<void> _forget() async {
    final services = _services;
    if (services == null) return;
    if (_token == null && await _readOwner() == null) return;
    if (await services.platform.deleteToken()) {
      _token = null;
      await services.account.session.writeNote(kPushOwnerNote, null);
    }
    if (ref.mounted && state.registered) {
      state = state.copyWith(registered: false);
    }
  }

  Future<String?> _readOwner() async {
    try {
      return await _services!.account.session.readNote(kPushOwnerNote);
    } on Object {
      return null; // cofre bloqueado: sem prova de que esta conta ligou os avisos
    }
  }

  PushApi _api(bool Function() isCurrent) =>
      PushApi(_services!.account.caller(isCurrent), os: _services!.os);

  Future<T?> _run<T>(
    Future<T> Function(PushApi, bool Function()) action,
  ) async {
    final account = _services?.account;
    if (account == null ||
        !account.ready ||
        _operation != null ||
        _departure != null) {
      return null;
    }
    final epoch = _epoch;
    final operation = _operation = Object();
    bool isCurrent() =>
        identical(_epoch, epoch) &&
        identical(_operation, operation) &&
        _departure == null &&
        account.ready;
    state = state.copyWith(busy: true, actionError: () => null);
    try {
      final result = await action(_api(isCurrent), isCurrent);
      return isCurrent() ? result : null;
    } on PushException catch (error) {
      if (isCurrent()) state = state.copyWith(actionError: () => error);
      return null;
    } finally {
      if (identical(_operation, operation)) {
        _operation = null;
        state = state.copyWith(busy: false);
      }
    }
  }
}
