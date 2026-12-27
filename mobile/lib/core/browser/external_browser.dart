/// Abre uma página no navegador do aparelho (D-265). Só este arquivo importa o `url_launcher`.
library;

import 'package:url_launcher/url_launcher.dart';

/// `false` (ou erro) quando o aparelho não abriu a página.
typedef UrlOpener = Future<bool> Function(Uri url);

Future<bool> openExternalBrowser(Uri url) =>
    launchUrl(url, mode: LaunchMode.externalApplication);
