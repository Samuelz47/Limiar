import 'package:flutter/services.dart';

const _channel = MethodChannel('limiar/invite_qr');
bool _scanning = false;

/// Abre a câmera por um toque. O canal só trafega texto de QR e o resultado
/// da validação, nunca imagens. Um QR rejeitado mantém o leitor aberto.
Future<String?> scanInviteQr(bool Function(String) accepts) async {
  if (_scanning) return null;
  _scanning = true;
  _channel.setMethodCallHandler((call) async {
    final value = call.arguments;
    return call.method == 'candidate' && value is String && accepts(value);
  });
  try {
    final link = await _channel.invokeMethod<String>('scan');
    return link != null && accepts(link) ? link : null;
  } finally {
    _channel.setMethodCallHandler(null);
    _scanning = false;
  }
}
