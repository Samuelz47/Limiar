import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

/// Origem nativa de App Links (Android) e Universal Links (iOS) — `03` §3.10.3 e §3.11.2.
abstract class InviteLinkPlatform {
  /// Avisa quando um novo link chegou em segundo plano ou primeiro plano. `null` desliga.
  void listen(void Function()? onReceived);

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

  @override
  void listen(void Function()? onReceived) {
    if (onReceived == null) {
      _channel.setMethodCallHandler(null);
      return;
    }
    _channel.setMethodCallHandler((call) async {
      if (call.method == 'received') onReceived();
    });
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
