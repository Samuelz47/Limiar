/// Validação local de formato. O servidor decide se o nick pode ser usado.
bool hasValidNicknameFormat(String nickname) =>
    nickname.length >= 3 &&
    nickname.length <= 16 &&
    !nickname.contains('__') &&
    _nicknamePattern.matchAsPrefix(nickname)?.end == nickname.length;

final _nicknamePattern = RegExp(r'[A-Za-z][A-Za-z0-9_]*[A-Za-z0-9]');

const _alphabet = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
final _canonicalCode = RegExp(r'^[0-9A-HJKMNP-TV-Z]{10}$');

/// Normaliza a entrada manual conforme Crockford. Null indica código malformado.
String? normalizeFriendCode(String input) {
  final code = StringBuffer();
  for (final unit in input.codeUnits) {
    if (unit == 32 || unit == 45) continue; // espaço e hífen
    final upper = unit >= 97 && unit <= 122 ? unit - 32 : unit;
    final char = switch (upper) {
      79 => '0', // O
      73 || 76 => '1', // I, L
      _ => String.fromCharCode(upper),
    };
    if (!_alphabet.contains(char) || code.length == 10) return null;
    code.write(char);
  }
  return code.length == 10 ? code.toString() : null;
}

/// Formato de exibição e digitação, em dois grupos de cinco caracteres.
String? formatFriendCode(String input) {
  final code = normalizeFriendCode(input);
  return code == null ? null : '${code.substring(0, 5)}-${code.substring(5)}';
}

bool isCanonicalFriendCode(String code) =>
    code.length == 10 && _canonicalCode.hasMatch(code);

class FriendInviteLinks {
  final String siteHost;

  FriendInviteLinks(this.siteHost) : _prefix = 'https://$siteHost/amigo#' {
    if (!_hostPattern.hasMatch(siteHost)) {
      throw ArgumentError('Host de convite inválido');
    }
  }

  static final _hostPattern = RegExp(
    r'^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*$',
  );

  final String _prefix;

  Uri? build(String input) {
    final code = normalizeFriendCode(input);
    return code == null ? null : Uri.parse('$_prefix$code');
  }

  /// Compara a representação original, antes de qualquer normalização de URL.
  /// Isso também rejeita porta explícita 443, userinfo vazio e caminhos codificados.
  String? read(String raw) {
    if (raw.length != _prefix.length + 10 || !raw.startsWith(_prefix)) {
      return null;
    }
    final code = raw.substring(_prefix.length);
    return isCanonicalFriendCode(code) ? code : null;
  }
}
