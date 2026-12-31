import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/social/social_invites.dart';

void main() {
  test('valida só o formato do nick, inclusive os limites', () {
    for (final nick in ['Ab0', 'Corvo_Azul', 'A123456789012345', 'admin']) {
      expect(hasValidNicknameFormat(nick), isTrue, reason: nick);
    }
    for (final nick in [
      '',
      'ab',
      'A1234567890123456',
      '3Ab',
      '_Ab',
      'Ab_',
      'A__b',
      ' A3',
      'A3b ',
      'A3b\n',
      'Água',
      'A-B',
    ]) {
      expect(hasValidNicknameFormat(nick), isFalse, reason: nick);
    }
  });

  test('normaliza Crockford e formata em grupos de cinco', () {
    expect(normalizeFriendCode(' oil-2 abcd-ef '), '0112ABCDEF');
    expect(formatFriendCode('k7q2m9xr4t'), 'K7Q2M-9XR4T');
    expect(normalizeFriendCode('0123456789'), '0123456789');
    for (final input in [
      'K7Q2M9XR4',
      'K7Q2M9XR4TU',
      'U7Q2M9XR4T',
      'K7Q2M\t9XR4T',
      'K7Q2M9XR4Ｔ',
      'K7Q2M9XR4%',
    ]) {
      expect(normalizeFriendCode(input), isNull, reason: input);
      expect(formatFriendCode(input), isNull, reason: input);
    }
  });

  final links = FriendInviteLinks('limiar.example');
  const link = 'https://limiar.example/amigo#K7Q2M9XR4T';

  test('gera URL com fragmento e lê o mesmo código', () {
    final built = links.build('k7q2m-9xr4t')!;
    expect(built.toString(), link);
    expect(built.hasQuery, isFalse);
    expect(links.read(built.toString()), 'K7Q2M9XR4T');
    expect(links.build('inválido'), isNull);
  });

  for (final (name, raw) in [
    ('outro host', 'https://other.example/amigo#K7Q2M9XR4T'),
    (
      'subdomínio enganoso',
      'https://limiar.example.other.test/amigo#K7Q2M9XR4T',
    ),
    ('http', 'http://limiar.example/amigo#K7Q2M9XR4T'),
    ('userinfo', 'https://other.example@limiar.example/amigo#K7Q2M9XR4T'),
    ('userinfo vazio', 'https://@limiar.example/amigo#K7Q2M9XR4T'),
    ('porta explícita', 'https://limiar.example:443/amigo#K7Q2M9XR4T'),
    ('query', 'https://limiar.example/amigo?code=K7Q2M9XR4T#K7Q2M9XR4T'),
    ('query vazia', 'https://limiar.example/amigo?#K7Q2M9XR4T'),
    ('outro caminho', 'https://limiar.example/convite#K7Q2M9XR4T'),
    ('caminho codificado', 'https://limiar.example/%61migo#K7Q2M9XR4T'),
    ('caminho normalizável', 'https://limiar.example/../amigo#K7Q2M9XR4T'),
    (
      'código trocado por texto inválido',
      'https://limiar.example/amigo#K7Q2M9XR4U',
    ),
    ('código percent-encoded', 'https://limiar.example/amigo#%4B7Q2M9XR4T'),
    ('código com alias', 'https://limiar.example/amigo#I7Q2M9XR4T'),
    ('texto gigante', '$link${'A' * 1000000}'),
    ('texto ao redor', ' $link\n'),
  ]) {
    test('leitor rejeita $name', () => expect(links.read(raw), isNull));
  }
}
