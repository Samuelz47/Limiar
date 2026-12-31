/// Painel **Conta** do Perfil (M4-T34, `docs/05` §4.8.2): os dois vínculos, o estado da loja deste
/// aparelho, o código da conta e o botão de excluir.
library;

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/auth/account_controller.dart';
import '../../core/auth/store_platform.dart';
import '../../core/pixel/pixel.dart';
import '../lobby/clareira.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../shop/clareira_kit.dart';

const String kAccountPanelTitle = 'Conta';
const String kOtherPlatformNote =
    'Uma conta salva no Android não abre no iPhone por esse caminho, e vice-versa.';
const String kAccountCodeLabel = 'Código da conta';
const String kCopyAction = 'COPIAR';
const String kCopiedAction = 'COPIADO';
const String kDeleteAccountAction = 'EXCLUIR CONTA';
const String kSeeAccountsAction = 'VER AS DUAS CONTAS';
const String kGuestStateText =
    'Conta convidada: seu progresso fica neste aparelho.';
const String kKeptStateText =
    'Conta não salva: este perfil já guarda outra conta.';
const String kBannedProfileText =
    'Este perfil está ligado a uma conta suspensa. Sua conta segue neste '
    'aparelho.';
const String kUnavailableStateText =
    'Salvar a conta não está disponível agora. Seu progresso fica neste aparelho.';
const String kDeclinedAndroidText =
    'Você não entrou no Play Games. A conta segue como convidada, só neste '
    'aparelho.';
const String kDeclinedIosText =
    'Você não entrou no Game Center. Para salvar, entre em Ajustes > Game Center '
    'e abra o Limiar de novo.';
const String kOtherProfileText =
    'Esta conta já está salva em outro perfil desta loja.';

const Key kAccountPanelKey = Key('profile-account');
const Key kAccountStateKey = Key('profile-account-state');
const Key kAccountSaveKey = Key('profile-account-save');
const Key kAccountCodeKey = Key('profile-account-code');
const Key kAccountCopyKey = Key('profile-account-copy');
const Key kAccountDeleteKey = Key('profile-account-delete');

String linkedStateText(StoreProvider p) =>
    'Sua conta está salva no ${p.serviceName}. Quem usa esse perfil abre a '
    'conta em outro aparelho ${p.platform}, com as fichas e os itens.';

/// Antes do botão de salvar: o vínculo não se desfaz (SEC-R243-01).
String saveWarningText(StoreProvider p) =>
    'Quem usar o perfil do ${p.shortName} poderá abrir a conta. Não dá para '
    'trocar de perfil depois.';

/// Por que o último `SALVAR` não deu certo, ou `null`.
String? linkErrorText(AccountController account) => switch (account.state) {
  LinkState.bannedProfile => kBannedProfileText,
  LinkState.unavailable => kUnavailableStateText,
  _ => switch (account.notice) {
    LinkNotice.none => null,
    LinkNotice.storeFailed => storeFailedText(account.provider),
    LinkNotice.otherProfile => kOtherProfileText,
  },
};

String saveActionText(StoreProvider p) => 'SALVAR NO ${p.shortName}';

String storeFailedText(StoreProvider p) =>
    'Não deu para falar com o ${p.shortName}. Tente de novo mais tarde.';

String linkLineText(StoreProvider p, bool? linked) {
  final state = switch (linked) {
    null => '…',
    true => 'salva',
    false => 'não salva',
  };
  return '${p.serviceName}: $state';
}

class AccountPanel extends StatefulWidget {
  const AccountPanel({super.key, required this.account});

  final AccountController account;

  @override
  State<AccountPanel> createState() => _AccountPanelState();
}

class _AccountPanelState extends State<AccountPanel> {
  /// Código já copiado; trocou a conta, o botão volta.
  String? _copied;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: widget.account,
      builder: (context, _) => _panel(),
    );
  }

  Widget _panel() {
    final account = widget.account;
    final provider = account.provider;
    final code = account.accountCode;
    final (text, button) = switch (account.state) {
      LinkState.linked => (linkedStateText(provider), null),
      LinkState.guest => (kGuestStateText, saveActionText(provider)),
      LinkState.declined => (
        provider == StoreProvider.google
            ? kDeclinedAndroidText
            : kDeclinedIosText,
        saveActionText(provider),
      ),
      LinkState.keptOther => (kKeptStateText, kSeeAccountsAction),
      LinkState.bannedProfile => (kBannedProfileText, null),
      LinkState.unavailable => (kUnavailableStateText, null),
    };
    final notice = switch (account.notice) {
      LinkNotice.none => null,
      LinkNotice.storeFailed => storeFailedText(provider),
      LinkNotice.otherProfile => kOtherProfileText,
    };
    return ClareiraFrame(
      key: kAccountPanelKey,
      padding: const EdgeInsets.all(12),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Text(kAccountPanelTitle, style: LimiarText.label),
          const SizedBox(height: 12),
          LobbyButton(
            key: kAccountDeleteKey,
            label: kDeleteAccountAction,
            style: Clareira.panel,
            onTap: account.openDelete,
          ),
          const SizedBox(height: 8),
          Text(
            linkLineText(StoreProvider.google, account.linkedGoogle),
            style: LimiarText.body,
          ),
          Text(
            linkLineText(StoreProvider.apple, account.linkedApple),
            style: LimiarText.body,
          ),
          const SizedBox(height: 8),
          Text(text, key: kAccountStateKey, style: LimiarText.body),
          if (notice != null) ...<Widget>[
            const SizedBox(height: 8),
            Semantics(
              liveRegion: true,
              child: Text(notice, style: LimiarText.body),
            ),
          ],
          if (button != null) ...<Widget>[
            if (account.state != LinkState.keptOther) ...<Widget>[
              const SizedBox(height: 8),
              Text(saveWarningText(provider), style: LimiarText.caption),
            ],
            const SizedBox(height: 8),
            LobbyButton(
              key: kAccountSaveKey,
              label: button,
              style: PixelPanelStyle.primary,
              onTap: account.busy ? null : account.save,
            ),
          ],
          const SizedBox(height: 8),
          Text(kOtherPlatformNote, style: LimiarText.caption),
          if (code != null) ...<Widget>[
            const SizedBox(height: 12),
            Text(kAccountCodeLabel, style: LimiarText.label),
            const SizedBox(height: 4),
            Row(
              children: <Widget>[
                Expanded(
                  child: Text(
                    code,
                    key: kAccountCodeKey,
                    style: LimiarText.caption,
                  ),
                ),
                const SizedBox(width: 8),
                LobbyButton(
                  key: kAccountCopyKey,
                  style: Clareira.panel,
                  label: _copied == code ? kCopiedAction : kCopyAction,
                  onTap: () {
                    Clipboard.setData(ClipboardData(text: code));
                    setState(() => _copied = code);
                  },
                ),
              ],
            ),
          ],
        ],
      ),
    );
  }
}
