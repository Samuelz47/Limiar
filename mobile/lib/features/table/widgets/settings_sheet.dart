/// Ajustes da mesa (`docs/05` §5.5 e §6): "Som", "Vibração" e "Reduzir movimento", num sheet que
/// sobe do pé da tela sobre um véu (mesmo padrão dos sheets de aposta). Abre pelo botão de ajustes
/// da barra superior da mesa e, fora dela, pelo do Perfil (P-422): o mesmo sheet nos dois lugares.
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';
import '../fx/juice_settings.dart';
import '../fx/table_fx.dart';
import 'action_bar.dart';

/// Chaves, para os testes.
abstract final class SettingsKeys {
  static const Key sheet = Key('settings-sheet');
  static const Key scrim = Key('settings-scrim');
  static const Key sound = Key('settings-sound');
  static const Key vibration = Key('settings-vibration');
  static const Key reduceMotion = Key('settings-reduce-motion');
  static const Key close = Key('settings-close');

  /// Botões da barra superior.
  static const Key soundToggle = Key('table-sound');
  static const Key open = Key('table-settings');
}

/// Sheet de ajustes aberto.
final settingsSheetOpenProvider = NotifierProvider<SettingsSheetOpen, bool>(
  SettingsSheetOpen.new,
);

class SettingsSheetOpen extends Notifier<bool> {
  @override
  bool build() => false;

  void open() => state = true;
  void close() => state = false;
}

/// O sheet (com véu) quando aberto; nada quando fechado.
class SettingsSheetHost extends ConsumerWidget {
  const SettingsSheetHost({super.key, this.onClick});

  /// `sfx_ui` fora da mesa (na mesa quem toca é o [FxScope]).
  final VoidCallback? onClick;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    if (!ref.watch(settingsSheetOpenProvider)) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final inset = grid.toDp(Spacing.s2);
    final close = ref.read(settingsSheetOpenProvider.notifier).close;
    return Stack(
      children: <Widget>[
        Positioned.fill(
          child: GestureDetector(
            key: SettingsKeys.scrim,
            behavior: HitTestBehavior.opaque,
            onTap: close,
            child: const ColoredBox(color: Color(0x99000000)),
          ),
        ),
        Positioned(
          left: inset,
          right: inset,
          bottom: MediaQuery.paddingOf(context).bottom + inset,
          child: SettingsSheet(key: SettingsKeys.sheet, onClick: onClick),
        ),
      ],
    );
  }
}

class SettingsSheet extends ConsumerWidget {
  const SettingsSheet({super.key, this.onClick});

  final VoidCallback? onClick;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final s = ref.watch(juiceSettingsProvider);
    final ctl = ref.read(juiceSettingsProvider.notifier);
    final fx = FxScope.maybeOf(context);
    final reduce = s.reduceMotionIn(context);
    final grid = PixelGrid.of(context);
    final gap = SizedBox(height: grid.toDp(Spacing.s2));
    String onOff(bool v) => v ? 'LIGADO' : 'DESLIGADO';
    void tap(VoidCallback f) {
      f();
      // depois de `f`: desligar o Som já silencia este toque, ligar já o toca
      fx != null ? fx.uiClick() : onClick?.call();
    }

    return PixelPanel(
      style: PixelPanelStyle.sheet,
      paddingAp: Spacing.s2,
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Text(
            'AJUSTES',
            textAlign: TextAlign.center,
            style: LimiarText.label.copyWith(color: LimiarColors.text100),
          ),
          gap,
          ActionButton(
            key: SettingsKeys.sound,
            label: 'SOM: ${onOff(s.sound)}',
            onTap: () => tap(() => ctl.setSound(!s.sound)),
          ),
          gap,
          ActionButton(
            key: SettingsKeys.vibration,
            label: 'VIBRAÇÃO: ${onOff(s.vibration)}',
            onTap: () => tap(() => ctl.setVibration(!s.vibration)),
          ),
          gap,
          ActionButton(
            key: SettingsKeys.reduceMotion,
            label: 'REDUZIR MOVIMENTO: ${onOff(reduce)}',
            onTap: () => tap(() => ctl.setReduceMotion(!reduce)),
          ),
          gap,
          ActionButton(
            key: SettingsKeys.close,
            label: 'FECHAR',
            onTap: () =>
                tap(ref.read(settingsSheetOpenProvider.notifier).close),
          ),
        ],
      ),
    );
  }
}

/// Som e ajustes, no `trailing` da barra superior (`docs/05` §6: "ícone na barra superior").
class TableTopBarActions extends ConsumerWidget {
  const TableTopBarActions({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final sound = ref.watch(juiceSettingsProvider.select((s) => s.sound));
    final fx = FxScope.maybeOf(context);
    return Row(
      mainAxisAlignment: MainAxisAlignment.end,
      children: <Widget>[
        IconSpriteButton(
          key: SettingsKeys.soundToggle,
          icon: sound ? 'sound_on' : 'sound_off',
          label: sound ? 'Desligar o som' : 'Ligar o som',
          onTap: () {
            ref.read(juiceSettingsProvider.notifier).setSound(!sound);
            fx?.uiClick();
          },
        ),
        IconSpriteButton(
          key: SettingsKeys.open,
          icon: 'settings',
          label: 'Ajustes',
          onTap: () {
            fx?.uiClick();
            ref.read(settingsSheetOpenProvider.notifier).open();
          },
        ),
      ],
    );
  }
}

/// Ícone da M3-T13 (`assets/sprites/icons/<nome>.png`, 16×16 ap) num alvo de toque de 48 dp.
class IconSpriteButton extends StatelessWidget {
  const IconSpriteButton({
    super.key,
    required this.icon,
    required this.label,
    required this.onTap,
  });

  final String icon;
  final String label;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final side = grid.toDp(16) > kMinTouchTargetDp
        ? grid.toDp(16)
        : kMinTouchTargetDp;
    return Semantics(
      button: true,
      enabled: onTap != null,
      label: label,
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: SizedBox(
          width: side,
          height: side,
          child: Center(child: IconSprite(icon, sizeAp: 16)),
        ),
      ),
    );
  }
}

/// Sprite de ícone em [sizeAp] × [sizeAp] ap, sem filtro (`docs/05` §2.4).
class IconSprite extends StatelessWidget {
  const IconSprite(this.name, {super.key, this.sizeAp = 8, this.color});

  /// Nome do ícone (`fold`, `check`, `hit`…), sem extensão.
  final String name;
  final int sizeAp;

  /// Tinge o sprite (botão desabilitado).
  final Color? color;

  @override
  Widget build(BuildContext context) {
    final side = PixelGrid.of(context).toDp(sizeAp);
    return Image.asset(
      'assets/sprites/icons/$name.png',
      key: Key('icon-$name'),
      width: side,
      height: side,
      fit: BoxFit.fill,
      filterQuality: FilterQuality.none,
      isAntiAlias: false,
      gaplessPlayback: true,
      excludeFromSemantics: true,
      color: color,
      colorBlendMode: color == null ? null : BlendMode.modulate,
    );
  }
}
