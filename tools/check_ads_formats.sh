#!/usr/bin/env bash
# Guarda do escopo de anúncios da v1.0 (AGENTS.md §4 regra 10; docs/02 §3.3; M4-T8):
# só Rewarded. Nenhum banner, intersticial, rewarded interstitial, app open ou nativo.
#
#   tools/check_ads_formats.sh --source
#       Procura no código Dart (mobile/lib) e na config nativa qualquer uso de formato proibido, e
#       confere que só `core/ads/admob_gateway.dart` (anúncio) e `core/ads/consent_gateway.dart` (UMP,
#       M4-T28) importam `google_mobile_ads`, e que ninguém fala com o canal de plataforma do plugin.
#   tools/check_ads_formats.sh --binary <app.apk|app.aab|app.ipa|pasta> [--release]
#       Procura os mesmos nomes de classe no que o Dart compilou (libapp.so / App.framework/App):
#       é o que o app alcança. As classes do SDK e do plugin nativo (dex, framework) ficam fora da
#       conta: o plugin do Google as leva todas, e o app não tem como chamá-las.
#       Com --release, recusa também o ID de APP de teste do Google no manifesto/Info.plist (P-113).
#   tools/check_ads_formats.sh --self-test
set -euo pipefail

# Formatos fora do escopo. `AdWidget`/`AdSize` só servem a banner/nativo. A segunda linha (SEC-R121-01,
# P-195) são os caminhos do `google_mobile_ads` 9.3.0 que abrem intersticial, app open ou banner
# **sem** escrever o nome da classe do formato (preloaders: o tipo de retorno do `pollAd` nem precisa
# aparecer; banner fluido; listeners e opções de banner/nativo).
FORBIDDEN='BannerAd|AdManagerBannerAd|InterstitialAd|AdManagerInterstitialAd|RewardedInterstitialAd|AppOpenAd|NativeAd|NativeTemplateStyle|AdWidget|AdSize|AnchoredAdaptiveBannerAdSize'
FORBIDDEN="$FORBIDDEN"'|InterstitialAdPreloader|AppOpenAdPreloader|InterstitialAdLoadCallback|AppOpenAdLoadCallback|RewardedInterstitialAdLoadCallback|FluidAdManagerBannerAd|FluidAdWidget|FluidAdSize|InlineAdaptiveSize|SmartBannerAdSize|BannerAdListener|AdManagerBannerAdListener|NativeAdListener|NativeAdOptions|AdWithView'
# O canal de plataforma do plugin: chamá-lo à mão (`loadBannerAd`, `loadInterstitialAd`) contorna a
# guarda por nome de classe.
PLUGIN_CHANNEL='plugins.flutter.io/google_mobile_ads'
TEST_APP_IDS='ca-app-pub-3940256099942544~'
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

check_source() {
  local root="${1:-$ROOT/mobile}" bad=0 hits
  # Os testes de guarda citam os nomes proibidos de propósito (para barrá-los).
  hits="$(grep -rEn --include='*.dart' "\b($FORBIDDEN)\b" "$root/lib" "$root/test" 2>/dev/null \
    | grep -v -e 'test/core/ads/ad_formats_test.dart' -e 'test/core/ads/security_review_121_test.dart' || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: formato de anúncio fora do escopo no código:" >&2; echo "$hits" >&2; bad=1
  fi
  # Só os dois gateways (anúncio e UMP) importam o SDK; o teste do UMP usa os tipos dele.
  hits="$(grep -rEln --include='*.dart' "package:google_mobile_ads" "$root/lib" "$root/test" 2>/dev/null \
    | grep -v -e 'lib/core/ads/admob_gateway.dart' -e 'lib/core/ads/consent_gateway.dart' \
              -e 'test/core/ads/ad_formats_test.dart' -e 'test/core/ads/consent_gateway_test.dart' || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: só core/ads/admob_gateway.dart e core/ads/consent_gateway.dart podem importar google_mobile_ads:" >&2; echo "$hits" >&2; bad=1
  fi
  # Ninguém fala com o canal de plataforma do plugin (SEC-R121-01, P-195).
  hits="$(grep -rnF --include='*.dart' --include='*.kt' --include='*.java' --include='*.swift' --include='*.m' \
    -e "$PLUGIN_CHANNEL" "$root/lib" "$root/android/app/src" "$root/ios/Runner" 2>/dev/null || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: uso do canal de plataforma do plugin de anúncios ($PLUGIN_CHANNEL):" >&2; echo "$hits" >&2; bad=1
  fi
  # Config nativa: nada de activity/serviço de formato proibido declarado à mão.
  hits="$(grep -rEn "AdActivity|BannerAdView|GADBannerView|GADInterstitial" \
    "$root/android/app/src" "$root/ios/Runner" 2>/dev/null || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: config nativa de formato fora do escopo:" >&2; echo "$hits" >&2; bad=1
  fi
  return $bad
}

# Texto legível (UTF-8 e UTF-16LE, que o AXML e alguns plists usam) de um arquivo.
text_of() { { strings -a -n 6 "$1"; strings -a -n 6 -e l "$1"; } 2>/dev/null; }

check_binary() {
  local tmp rc=0
  tmp="$(mktemp -d)"
  scan_binary "$1" "${2:-}" "$tmp" || rc=$?
  rm -rf "$tmp"
  return $rc
}

scan_binary() {
  local target="$1" release="$2" tmp="$3" bad=0 f dart_hits manifest_hits found=0
  if [[ -d "$target" ]]; then cp -a "$target/." "$tmp/"
  else
    case "$target" in *.apk|*.aab|*.ipa) ;; *) echo "ERRO: esperado .apk, .aab, .ipa ou pasta (veio $target)." >&2; return 2 ;; esac
    [[ -f "$target" ]] || { echo "ERRO: $target não existe." >&2; return 2; }
    unzip -q -o "$target" -d "$tmp"
  fi
  # O que o Dart compilou: libapp.so (Android) e App.framework/App (iOS).
  while IFS= read -r f; do
    found=1
    dart_hits="$(text_of "$f" | grep -Ex "($FORBIDDEN)" | sort -u || true)"
    if [[ -n "$dart_hits" ]]; then
      echo "ERRO: classe de formato fora do escopo no snapshot Dart ($f):" >&2; echo "$dart_hits" >&2; bad=1
    fi
  done < <(find "$tmp" -type f \( -name 'libapp.so' -o -path '*App.framework/App' \))
  if [[ $found -eq 0 ]]; then
    echo "ERRO: nenhum snapshot Dart (libapp.so / App.framework/App) em $target." >&2; return 2
  fi
  if [[ "$release" == "--release" ]]; then
    while IFS= read -r f; do
      manifest_hits="$(text_of "$f" | grep -F "$TEST_APP_IDS" | sort -u || true)"
      if [[ -n "$manifest_hits" ]]; then
        echo "ERRO: release com o ID de APP de teste do AdMob ($f). Use -PadmobAppId (Android) ou ADMOB_APP_ID (iOS)." >&2; bad=1
      fi
    done < <(find "$tmp" -type f \( -name 'AndroidManifest.xml' -o -name 'Info.plist' \) -not -path '*/Frameworks/*')
  fi
  return $bad
}

self_test() {
  local fail=0 tmp; tmp="$(mktemp -d)"
  expect() { # expect ok|err <descrição> <comando...>
    local want="$1" what="$2"; shift 2
    local got=ok; "$@" >/dev/null 2>&1 || got=err
    if [[ "$got" != "$want" ]]; then echo "FALHA: esperado $want: $what" >&2; fail=1; fi
  }
  mk_src() { mkdir -p "$1/lib/core/ads" "$1/test" "$1/android/app/src" "$1/ios/Runner"; }
  mk_apk() { # mk_apk <dir> <conteúdo do libapp> <conteúdo do manifesto>
    mkdir -p "$1/lib/arm64-v8a"; printf '%s\n' "$2" > "$1/lib/arm64-v8a/libapp.so"
    printf '%s\n' "$3" > "$1/AndroidManifest.xml"
  }

  mk_src "$tmp/s1"; echo "import 'package:google_mobile_ads/google_mobile_ads.dart'; RewardedAd? a;" > "$tmp/s1/lib/core/ads/admob_gateway.dart"
  echo "import 'package:google_mobile_ads/google_mobile_ads.dart'; ConsentForm? f;" > "$tmp/s1/lib/core/ads/consent_gateway.dart"
  expect ok  "só RewardedAd no gateway" check_source "$tmp/s1"
  mk_src "$tmp/s2"; echo "BannerAd? b;" > "$tmp/s2/lib/x.dart"
  expect err "BannerAd no código" check_source "$tmp/s2"
  mk_src "$tmp/s3"; echo "InterstitialAd.load();" > "$tmp/s3/lib/x.dart"
  expect err "InterstitialAd no código" check_source "$tmp/s3"
  mk_src "$tmp/s4"; echo "import 'package:google_mobile_ads/google_mobile_ads.dart';" > "$tmp/s4/lib/x.dart"
  expect err "SDK importado fora do gateway" check_source "$tmp/s4"
  mk_src "$tmp/s5"; echo "AdWidget(ad: a)" > "$tmp/s5/lib/x.dart"
  expect err "AdWidget" check_source "$tmp/s5"
  mk_src "$tmp/s6"; echo 'class MyBannerAdapter {}' > "$tmp/s6/lib/x.dart"
  expect ok  "nome parecido não é formato (palavra inteira)" check_source "$tmp/s6"
  # SEC-R121-01 / P-195: o que escapava da lista antiga.
  for n in InterstitialAdPreloader AppOpenAdPreloader FluidAdManagerBannerAd FluidAdWidget BannerAdListener NativeAdOptions AdWithView; do
    mk_src "$tmp/p_$n"; echo "final x = $n;" > "$tmp/p_$n/lib/x.dart"
    expect err "$n no código" check_source "$tmp/p_$n"
  done
  mk_src "$tmp/s7"; echo "const c = MethodChannel('plugins.flutter.io/google_mobile_ads');" > "$tmp/s7/lib/x.dart"
  expect err "canal de plataforma do plugin" check_source "$tmp/s7"
  mk_src "$tmp/s8"; echo "import 'package:google_mobile_ads/google_mobile_ads.dart';" > "$tmp/s8/lib/core/ads/consent_gateway.dart"
  expect ok  "o gateway do UMP pode importar o SDK" check_source "$tmp/s8"

  mk_apk "$tmp/b1" "RewardedAd RewardedAdLoadCallback" "ca-app-pub-1111111111111111~2222222222"
  (cd "$tmp/b1" && zip -qr ../ok.apk .)
  expect ok  "apk só com Rewarded" check_binary "$tmp/ok.apk"
  expect ok  "apk de release com ID real" check_binary "$tmp/ok.apk" --release
  mk_apk "$tmp/b2" "RewardedAd
BannerAd" "x"
  (cd "$tmp/b2" && zip -qr ../banner.apk .)
  expect err "apk com BannerAd no Dart" check_binary "$tmp/banner.apk"
  mk_apk "$tmp/b2b" "RewardedAd
InterstitialAdPreloader" "x"
  (cd "$tmp/b2b" && zip -qr ../preloader.apk .)
  expect err "apk com InterstitialAdPreloader no Dart (P-195)" check_binary "$tmp/preloader.apk"
  mk_apk "$tmp/b3" "RewardedAd" "ca-app-pub-3940256099942544~3347511713"
  (cd "$tmp/b3" && zip -qr ../test.apk .)
  expect ok  "apk de teste fora do release" check_binary "$tmp/test.apk"
  expect err "apk de release com ID de teste" check_binary "$tmp/test.apk" --release
  mkdir -p "$tmp/b4" && echo x > "$tmp/b4/y"; (cd "$tmp/b4" && zip -qr ../semdart.apk .)
  expect err "apk sem snapshot Dart" check_binary "$tmp/semdart.apk"
  expect err "extensão errada" check_binary "$tmp/b1/AndroidManifest.xml"
  rm -rf "$tmp"
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

case "${1:-}" in
  --self-test) self_test ;;
  --source) check_source "${2:-}" && echo "ok: só Rewarded no código" ;;
  --binary) [[ $# -ge 2 ]] || { echo "uso: $0 --binary <app.apk|app.aab|app.ipa|pasta> [--release]" >&2; exit 2; }
            check_binary "$2" "${3:-}" && echo "ok: sem formato fora do escopo no snapshot Dart" ;;
  *) echo "uso: $0 --source | --binary <app> [--release] | --self-test" >&2; exit 2 ;;
esac
