import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

/// Origem nativa de App Links (Android) e Universal Links (iOS) — `03` §3.10.3 e §3.11.2.
abstract class InviteLinkPlatform {
  /// Registra [onReceived] para avisos de novo link e devolve a função que desliga **apenas** este
  /// ouvinte (se outro lobby já tiver assumido o canal, não o desliga — SEC-S1-136).
  void Function() listen(void Function() onReceived);

  /// Busca e consome o último link guardado no nativo (inclusive da abertura com o app fechado).
  Future<String?> takeLink();
}

final inviteLinkPlatformProvider = Provider<InviteLinkPlatform>(
  (ref) => ChannelInviteLinkPlatform(),
);

class ChannelInviteLinkPlatform implements InviteLinkPlatform {
  ChannelInviteLinkPlatform([
    MethodChannel channel = const MethodChannel('limiar/invite_links'),
  ]) : _channel = channel;

  final MethodChannel _channel;

  /// Ouvinte dono de cada canal no processo: um lobby antigo que faz `dispose` depois do novo
  /// montar nunca apaga o handler do novo (SEC-S1-136).
  static final Map<String, void Function()> _active =
      <String, void Function()>{};

  @override
  void Function() listen(void Function() onReceived) {
    final name = _channel.name;
    _active[name] = onReceived;
    _channel.setMethodCallHandler((call) async {
      if (call.method == 'received') {
        _active[name]?.call();
      }
    });
    return () {
      if (identical(_active[name], onReceived)) {
        _active.remove(name);
        _channel.setMethodCallHandler(null);
      }
    };
  }

  @override
  Future<String?> takeLink() async {
    try {
      return await _channel.invokeMethod<String>('takeLink');
    } on MissingPluginException {
      return null;
    } on PlatformException {
      return null;
    }
  }
}
