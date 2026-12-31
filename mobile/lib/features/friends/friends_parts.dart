/// Peças da tela Amigos: QR, campo de código, linha de pessoa e botão de opções.
library;

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:qr/qr.dart';

import '../../app/theme/theme.dart';
import '../../core/qr/invite_qr_scanner.dart';
import '../../core/scenery.dart';
import '../../core/social/room_store.dart';
import '../../core/social/social_store.dart';
import '../lobby/clareira.dart';
import '../shop/clareira_kit.dart';

/// QR do link de amizade: módulos inteiros em pixels físicos e a margem branca de 4 módulos.
class FriendQr extends StatefulWidget {
  const FriendQr({super.key, required this.data, required this.size});

  final String data;

  /// Lado máximo, em dp.
  final double size;

  @override
  State<FriendQr> createState() => _FriendQrState();
}

class _FriendQrState extends State<FriendQr> {
  late QrImage _image = _encode();

  QrImage _encode() =>
      QrImage(QrCode(payload: QrPayload.fromString(widget.data)));

  @override
  void didUpdateWidget(FriendQr old) {
    super.didUpdateWidget(old);
    if (old.data != widget.data) _image = _encode();
  }

  @override
  Widget build(BuildContext context) {
    final dpr = MediaQuery.devicePixelRatioOf(context);
    final modules = _image.moduleCount + 8;
    final unit = (widget.size * dpr / modules).floorToDouble() / dpr;
    return Semantics(
      image: true,
      label: 'QR do seu link de amizade',
      child: CustomPaint(
        size: Size.square(unit * modules),
        painter: _QrPainter(_image, unit),
      ),
    );
  }
}

class _QrPainter extends CustomPainter {
  const _QrPainter(this.image, this.unit);

  final QrImage image;
  final double unit;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..isAntiAlias = false
      ..color = const Color(0xFFFFFFFF);
    canvas.drawRect(Offset.zero & size, paint);
    paint.color = const Color(0xFF000000);
    for (var row = 0; row < image.moduleCount; row++) {
      for (var col = 0; col < image.moduleCount; col++) {
        if (!image.isDark(row, col)) continue;
        canvas.drawRect(
          Rect.fromLTWH((col + 4) * unit, (row + 4) * unit, unit, unit),
          paint,
        );
      }
    }
  }

  @override
  bool shouldRepaint(_QrPainter old) => old.image != image || old.unit != unit;
}

/// Campo de uma linha: o código de amizade (ou o link inteiro) e o nick. A tecla de enviar chama
/// [onSubmit].
class CodeField extends StatefulWidget {
  const CodeField({
    super.key,
    required this.controller,
    this.onSubmit,
    this.label = 'Código de amizade',
    this.inputKey = _friendCodeInput,
    this.maxLength = 120, // cabe também o link inteiro, colado
    this.capitalization = TextCapitalization.characters,
    this.action = TextInputAction.send,
    this.style,
  });

  static const _friendCodeInput = Key('friends-code-input');
  static const _roomCodeInput = Key('room-code');

  final TextEditingController controller;
  final VoidCallback? onSubmit;
  final String label;
  final Key inputKey;
  final int maxLength;
  final TextCapitalization capitalization;
  final TextInputAction action;

  /// Sem ele, a fonte dos botões, que só tem maiúsculas.
  final TextStyle? style;

  @override
  State<CodeField> createState() => _CodeFieldState();
}

class _CodeFieldState extends State<CodeField> {
  final FocusNode _focus = FocusNode();

  @override
  void initState() {
    super.initState();
    _focus.addListener(_changed);
  }

  void _changed() => setState(() {});

  @override
  void dispose() {
    _focus.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final style =
        widget.style ?? LimiarText.button.copyWith(color: Clareira.title);
    final field = Semantics(
      label: widget.label,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        excludeFromSemantics: true,
        onTap: _focus.requestFocus,
        child: Container(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          alignment: Alignment.centerLeft,
          padding: const EdgeInsets.symmetric(horizontal: 12),
          decoration: BoxDecoration(
            color: const Color(0xFF031A14),
            border: Border.all(
              color: _focus.hasFocus ? Clareira.title : Clareira.bronze,
              width: 2,
            ),
          ),
          child: EditableText(
            key: widget.inputKey,
            controller: widget.controller,
            focusNode: _focus,
            style: style,
            cursorColor: Clareira.title,
            backgroundCursorColor: Clareira.bronze,
            autocorrect: false,
            enableSuggestions: false,
            textCapitalization: widget.capitalization,
            textInputAction: widget.action,
            inputFormatters: <TextInputFormatter>[
              LengthLimitingTextInputFormatter(widget.maxLength),
            ],
            onTapOutside: (_) => _focus.unfocus(),
            onSubmitted: (_) => widget.onSubmit?.call(),
          ),
        ),
      ),
    );
    final room = widget.inputKey == CodeField._roomCodeInput;
    if ((!room && widget.inputKey != CodeField._friendCodeInput) ||
        (room && widget.onSubmit == null)) {
      return field;
    }
    return _InviteQrField(
      field: field,
      style: style,
      unfocus: _focus.unfocus,
      onRoomLink: room ? _submitRoomLink : null,
    );
  }

  void _submitRoomLink(String link) {
    widget.controller.text = link;
    widget.onSubmit?.call();
  }
}

class _InviteQrField extends ConsumerStatefulWidget {
  const _InviteQrField({
    required this.field,
    required this.style,
    required this.unfocus,
    this.onRoomLink,
  });

  final Widget field;
  final TextStyle style;
  final VoidCallback unfocus;

  /// O campo da sala reaproveita "Ver sala", que prepara e mostra a confirmação.
  final ValueChanged<String>? onRoomLink;

  @override
  ConsumerState<_InviteQrField> createState() => _InviteQrFieldState();
}

class _InviteQrFieldState extends ConsumerState<_InviteQrField> {
  bool _scanning = false;
  String? _cameraNotice;

  Future<void> _scan() async {
    final social = ref.read(socialServicesProvider);
    if (_scanning || social == null) return;
    final onRoomLink = widget.onRoomLink;
    final room = onRoomLink == null ? null : ref.read(roomServicesProvider);
    if (onRoomLink != null && room == null) return;
    final generation = social.session.accountGeneration;
    widget.unfocus();
    setState(() {
      _scanning = true;
      _cameraNotice = null;
    });
    try {
      final link = await scanInviteQr((raw) {
        return room == null
            ? social.links.read(raw) != null
            : room.links.read(raw) != null;
      });
      if (!mounted ||
          link == null ||
          social.session.accountGeneration != generation ||
          !identical(ref.read(socialServicesProvider), social)) {
        return;
      }
      if (onRoomLink == null) {
        ref.read(socialStoreProvider.notifier).receiveLink(link);
      } else if (identical(ref.read(roomServicesProvider), room)) {
        onRoomLink(link);
      }
    } on PlatformException catch (error) {
      _cameraNotice = error.code == 'permissionDenied'
          ? 'Sem permissão para a câmera. Você pode digitar o código.'
          : 'Câmera indisponível. Você pode digitar o código.';
    } on MissingPluginException {
      _cameraNotice = 'Câmera indisponível. Você pode digitar o código.';
    } finally {
      if (mounted) setState(() => _scanning = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (ref.watch(socialServicesProvider) == null ||
        (widget.onRoomLink != null &&
            ref.watch(roomServicesProvider) == null)) {
      return widget.field;
    }
    // Em tela estreita com letra grande, lado a lado o código digitado não caberia.
    final media = MediaQuery.of(context);
    final stacked = media.size.width / media.textScaler.scale(1) < 300;
    final button = ClareiraTap(
      label: 'Ler QR',
      onTap: _scanning ? null : _scan,
      child: ClareiraFrame(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 12),
        child: Text('Ler QR', textAlign: TextAlign.center, style: widget.style),
      ),
    );
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (stacked) ...[
          widget.field,
          const SizedBox(height: 8),
          button,
        ] else
          Row(
            children: [
              Expanded(child: widget.field),
              const SizedBox(width: 8),
              button,
            ],
          ),
        if (_cameraNotice case final notice?)
          Semantics(
            liveRegion: true,
            child: Text(
              notice,
              style: LimiarText.body.copyWith(color: Clareira.cream),
            ),
          ),
      ],
    );
  }
}

/// Retrato, nome e linha de apoio de uma pessoa, com [trailing] à direita.
class PersonRow extends StatelessWidget {
  const PersonRow({
    super.key,
    required this.name,
    this.detail,
    this.online,
    this.avatarSku,
    this.showAvatar = true,
    this.trailing,
  });

  final String name;
  final String? detail;

  /// Presença de um amigo; `null` (não informada) não mostra nada.
  final bool? online;
  final String? avatarSku;
  final bool showAvatar;
  final Widget? trailing;

  @override
  Widget build(BuildContext context) {
    final detail = this.detail;
    final online = this.online;
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 56),
      child: Row(
        children: <Widget>[
          if (showAvatar) ...<Widget>[
            PixelImage(portraitAsset(avatarSku), width: 40, height: 40),
            const SizedBox(width: 10),
          ],
          Expanded(
            child: MergeSemantics(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: <Widget>[
                  DigitText(
                    name,
                    align: TextAlign.left,
                    maxLines: 2,
                    style: LimiarText.body.copyWith(
                      fontSize: 18,
                      color: Clareira.cream,
                    ),
                  ),
                  if (online != null) _Presence(online: online),
                  if (detail != null)
                    DigitText(
                      detail,
                      align: TextAlign.left,
                      style: LimiarText.body.copyWith(
                        fontSize: 14,
                        color: Clareira.mist,
                      ),
                    ),
                ],
              ),
            ),
          ),
          ?trailing,
        ],
      ),
    );
  }
}

/// "Online", com um ponto verde, ou "Offline": o texto diz tudo sem a cor.
class _Presence extends StatelessWidget {
  const _Presence({required this.online});

  final bool online;

  static const Color _green = Color(0xFF70E7A9);

  @override
  Widget build(BuildContext context) => Row(
    mainAxisSize: MainAxisSize.min,
    children: <Widget>[
      if (online) ...<Widget>[
        const SizedBox.square(dimension: 6, child: ColoredBox(color: _green)),
        const SizedBox(width: 6),
      ],
      Flexible(
        child: Text(
          online ? 'Online' : 'Offline',
          style: LimiarText.body.copyWith(
            fontSize: 14,
            color: online ? _green : Clareira.mist,
          ),
        ),
      ),
    ],
  );
}

/// Três pontos em pixels: abre as opções de uma pessoa.
class OptionsButton extends StatelessWidget {
  const OptionsButton({super.key, required this.name, required this.onTap});

  final String name;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) => ClareiraTap(
    label: 'Opções de $name',
    onTap: onTap,
    child: Center(
      widthFactor: 1,
      heightFactor: 1,
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          for (var i = 0; i < 3; i++)
            Container(
              width: 4,
              height: 4,
              margin: const EdgeInsets.symmetric(horizontal: 2),
              color: Clareira.gold,
            ),
        ],
      ),
    ),
  );
}
