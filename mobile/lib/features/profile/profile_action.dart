import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../lobby/clareira.dart';
import '../shop/clareira_kit.dart';

class ProfileAction extends StatelessWidget {
  const ProfileAction({
    super.key,
    required this.label,
    required this.onTap,
    this.forward = false,
  });
  final String label;
  final VoidCallback onTap;
  final bool forward;

  @override
  Widget build(BuildContext context) => ClareiraTap(
    label: label,
    onTap: onTap,
    child: ClareiraFrame(
      bright: true,
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 40),
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 6),
          child: Center(
            heightFactor: 1,
            child: FittedBox(
              fit: BoxFit.scaleDown,
              child: Row(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text(
                    label,
                    style: LimiarText.button.copyWith(
                      fontSize: 4.7 * Clareira.unit(context),
                      color: Clareira.cream,
                    ),
                  ),
                  if (forward) Text(' >', style: LimiarText.button),
                ],
              ),
            ),
          ),
        ),
      ),
    ),
  );
}
