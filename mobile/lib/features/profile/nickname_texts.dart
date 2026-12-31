/// Textos da tela Meu nick (`docs/05` §4.2). Os das recusas ficam em `friends_texts.dart`, um por
/// erro do contrato (`03` §3.10.2).
library;

const String kNicknameQuestion = 'Como seus amigos vão te chamar?';
const String kNicknameHint =
    '3 a 16 letras ou números, sem acento. Sinal _ só no meio.';

const String kRulesTitle = 'Regras de conduta';

/// Resumo do que o contrato e o FAQ já dizem. O texto oficial é da S1-T9.
const List<String> kRulesSummary = <String>[
  'Nada de nick ofensivo ou que se passe por outra pessoa.',
  'Respeite os outros: assédio pode ser denunciado.',
  'Não combine jogadas nem passe fichas.',
  'Quem descumpre pode ter a conta suspensa.',
];
const String kRulesAccept = 'Li e aceito as regras de conduta';

const String kUseGenerated = 'Voltar ao nome gerado';

/// Onde o nick aparece e qual nome segue na mesa pública (decisão do PO, D-321).
String nicknameScopeText(String generated) =>
    'O nick aparece no lobby, no Perfil e para os seus amigos. Na mesa pública '
    'continua o seu nome gerado${generated.isEmpty ? '' : ': $generated'}.';

String useGeneratedText(String generated) =>
    'O lobby e o Perfil voltam a mostrar '
    '${generated.isEmpty ? 'o nome gerado' : generated}. Sem nick, você não pede '
    'nem aceita amizade, e a espera para escolher outro não muda.';

/// Quando dá para trocar: o instante no fuso do aparelho e, com o relógio do servidor
/// sincronizado, quanto falta.
String nicknameWaitText(int nextChangeAt, Duration? left) {
  final d = DateTime.fromMillisecondsSinceEpoch(nextChangeAt);
  String two(int v) => v.toString().padLeft(2, '0');
  final at = '${two(d.day)}/${two(d.month)} às ${two(d.hour)}:${two(d.minute)}';
  if (left == null) return 'Você pode escolher outro nick em $at.';
  final minutes = (left.inMilliseconds / 60000).ceil();
  final h = minutes ~/ 60;
  final m = minutes % 60;
  final span = <String>[
    if (h > 0) '$h h',
    if (m > 0 || h == 0) '$m min',
  ].join(' ');
  return 'Você pode escolher outro nick em $at. Faltam $span.';
}
