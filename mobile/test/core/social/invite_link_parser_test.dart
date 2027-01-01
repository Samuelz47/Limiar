import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/social/invite_link_parser.dart';

void main() {
  const code = 'K7Q2M9XR4T';
  final parser = InviteLinkParser('limiar.mastsoft.tech');

  test('aceita /amigo e /sala com e sem barra antes do fragmento', () {
    for (final raw in [
      'https://limiar.mastsoft.tech/amigo#$code',
      'https://limiar.mastsoft.tech/amigo/#$code',
    ]) {
      final parsed = parser.parse(raw);
      expect(parsed, const ParsedInviteLink(kind: InviteLinkKind.friend, code: code));
      expect(parser.canonicalUrl(parsed!), 'https://limiar.mastsoft.tech/amigo#$code');
    }
    for (final raw in [
      'https://limiar.mastsoft.tech/sala#$code',
      'https://limiar.mastsoft.tech/sala/#$code',
    ]) {
      final parsed = parser.parse(raw);
      expect(parsed, const ParsedInviteLink(kind: InviteLinkKind.room, code: code));
      expect(parser.canonicalUrl(parsed!), 'https://limiar.mastsoft.tech/sala#$code');
    }
  });

  test('toString nunca expõe o código', () {
    const parsed = ParsedInviteLink(kind: InviteLinkKind.friend, code: code);
    expect(parsed.toString(), isNot(contains(code)));
  });

  for (final (name, raw) in [
    ('vazio', ''),
    ('esquema próprio amigo', 'limiar://amigo#$code'),
    ('esquema próprio sala', 'limiar://sala#$code'),
    ('http', 'http://limiar.mastsoft.tech/amigo#$code'),
    ('outro host', 'https://outro.example/amigo#$code'),
    ('subdomínio enganoso', 'https://limiar.mastsoft.tech.evil.test/sala#$code'),
    ('userinfo', 'https://x@limiar.mastsoft.tech/amigo#$code'),
    ('userinfo vazio', 'https://@limiar.mastsoft.tech/sala#$code'),
    ('porta explícita', 'https://limiar.mastsoft.tech:443/amigo#$code'),
    ('query', 'https://limiar.mastsoft.tech/amigo?a=1#$code'),
    ('query com barra', 'https://limiar.mastsoft.tech/sala/?#$code'),
    ('barra dupla', 'https://limiar.mastsoft.tech/amigo//#$code'),
    ('caminho extra', 'https://limiar.mastsoft.tech/amigo/extra#$code'),
    ('outro caminho do site', 'https://limiar.mastsoft.tech/termos#$code'),
    ('sem fragmento', 'https://limiar.mastsoft.tech/amigo'),
    ('fragmento vazio', 'https://limiar.mastsoft.tech/sala/#'),
    ('caminho codificado', 'https://limiar.mastsoft.tech/%61migo#$code'),
    ('código minúsculo', 'https://limiar.mastsoft.tech/amigo#${code.toLowerCase()}'),
    ('código com alias I', 'https://limiar.mastsoft.tech/sala#I7Q2M9XR4T'),
    ('código com letra U', 'https://limiar.mastsoft.tech/amigo#K7Q2M9XR4U'),
    ('código curto', 'https://limiar.mastsoft.tech/sala#K7Q2M9XR4'),
    ('código longo', 'https://limiar.mastsoft.tech/amigo#${code}A'),
    ('texto gigante', 'https://limiar.mastsoft.tech/amigo#$code${'A' * 100000}'),
    ('espaço ao redor', ' https://limiar.mastsoft.tech/amigo#$code\n'),
  ]) {
    test('rejeita $name', () => expect(parser.parse(raw), isNull));
  }
}
