/// Textos da tela Amigos (`docs/05` §4.12). Um por erro do contrato (`03` §3.10).
library;

import '../../core/social/social_api.dart';
import '../../core/social/social_models.dart';

/// Nick nulo (`03` §3.10.2): o nome gerado nunca aparece aqui.
const String kNoNickname = 'Jogador sem nick';

const String kNicknameNeeded =
    'Para pedir ou aceitar amizade, você precisa de um nick. Ele é definido no '
    'seu Perfil.';
const String kFriendsUnavailable = 'Amigos não está disponível agora.';
const String kFriendsEmpty =
    'Sua turma ainda está vazia. Compartilhe seu código ou peça o de alguém.';
const String kNoIncoming = 'Nenhum pedido recebido.';
const String kNoOutgoing = 'Nenhum pedido enviado.';
const String kNoBlocked = 'Ninguém bloqueado.';
const String kStaleList = 'A lista pode estar desatualizada.';
const String kSimilarNickname =
    'Atenção: nick parecido com o de alguém da sua turma.';
const String kActionFailed = 'Não deu certo agora. Tente de novo.';
const String kRequestSent = 'Pedido enviado.';
const String kNowFriends = 'Vocês agora são amigos.';
const String kRotateCode = 'Trocar código';
const String kRotateText =
    'O código e o link antigos param de funcionar, e os pedidos recebidos em '
    'aberto são descartados. Quem já é seu amigo continua na turma.';
const String kRotated = 'Código trocado. O antigo não funciona mais.';
const String kShareFailed =
    'Não deu para abrir o compartilhamento. O link foi copiado.';

String nameOf(String? nickname) => nickname ?? kNoNickname;

String socialErrorText(SocialFailure failure) => switch (failure) {
  SocialFailure.nicknameInvalid =>
    'Use de 3 a 16 letras ou números, sem acento, começando por letra. '
        'Sinal _ só no meio, um por vez.',
  SocialFailure.nicknameNotAllowed => 'Esse nick não pode ser usado.',
  SocialFailure.nicknameCooldown =>
    'Você trocou de nick há pouco. Espere para trocar de novo.',
  SocialFailure.nicknameRequired => kNicknameNeeded,
  SocialFailure.rulesRequired => 'Aceite as regras de conduta para continuar.',
  SocialFailure.friendCodeInvalid =>
    'Código não encontrado. Confira as 10 letras e números.',
  SocialFailure.self => 'Esse é o seu próprio código.',
  SocialFailure.alreadyFriends => 'Vocês já são amigos.',
  SocialFailure.blockedByYou =>
    'Você bloqueou essa pessoa. Desbloqueie para enviar o pedido.',
  SocialFailure.friendsFull =>
    'Sua lista está cheia. Remova alguém ou cancele um pedido enviado.',
  SocialFailure.notFound => 'Isso não está mais disponível.',
  SocialFailure.suspended =>
    'Os recursos sociais da sua conta estão suspensos.',
  SocialFailure.rateLimited => 'Muitas tentativas. Espere um pouco.',
  SocialFailure.invalidRequest => 'O servidor não aceitou o pedido.',
  SocialFailure.sessionUnavailable =>
    'Sua conta não está conectada. Tente de novo em instantes.',
  SocialFailure.network => 'Sem conexão. Confira a internet e tente de novo.',
  SocialFailure.server => 'O servidor não respondeu direito. Tente de novo.',
};

const Map<SocialReportReason, String> kReportReasons =
    <SocialReportReason, String>{
      SocialReportReason.offensiveName: 'Nick ofensivo',
      SocialReportReason.harassment: 'Assédio',
      SocialReportReason.other: 'Outro motivo',
    };

/// Instante do servidor (epoch ms) como dia no fuso do aparelho.
String dayText(int epochMs) {
  final d = DateTime.fromMillisecondsSinceEpoch(epochMs);
  String two(int v) => v.toString().padLeft(2, '0');
  return '${two(d.day)}/${two(d.month)}/${d.year}';
}

String inviteMessage(String code, Uri link) =>
    'Vamos jogar Limiar? Meu código de amizade: $code\n$link';
