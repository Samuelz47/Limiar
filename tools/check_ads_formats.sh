#!/usr/bin/env bash
# Guarda do escopo de anúncios da v1.0 (AGENTS.md §4 regra 10; docs/02 §3.3; M4-T8; D-117):
# só Rewarded. Nenhum banner, intersticial, rewarded interstitial, app open ou nativo.
#
#   tools/check_ads_formats.sh --source
#       Procura no código Dart (mobile/lib e mobile/test) as classes de formato proibido e confere
#       que só `core/ads/admob_gateway.dart` (anúncio) e `core/ads/consent_gateway.dart` (UMP, M4-T28)
#       importam `google_mobile_ads`. No mobile/lib, gateways inclusive, recusa o interior do plugin
#       (`…/src/`, `instanceManager`) e os métodos do canal que carregam formato proibido. No código
#       nativo (android/app/src e ios/Runner), recusa qualquer uso do SDK de anúncios.
#   tools/check_ads_formats.sh --binary <app.apk|app.aab|app.ipa|pasta> [--release]
#       Procura no que o Dart compilou (libapp.so / App.framework/App) o que só aparece quando um
#       formato proibido é usado: os métodos do canal que o carregam e as classes que somem do
#       snapshot quando ninguém as usa. A lista do --source não serve aqui: o plugin sempre leva
#       algumas daquelas classes (P-276). As classes do SDK e do plugin nativo (dex, framework) ficam
#       fora da conta: o plugin do Google as leva todas. Os nomes são os do `google_mobile_ads` 9.3.0:
#       ao subir de versão, repetir a medição de docs/reviews/m4-150-151-security-review.md §4.2.
#       Controle positivo (SEC-R135-02, P-258): `RewardedAd` e `loadRewardedAd` têm de **aparecer**
#       em cada snapshot. Se não aparecem, a guarda não está enxergando os nomes (build com
#       `--obfuscate`, extrator que não lê o arquivo) e falha. O release é sem `--obfuscate`.
#       Precisa de `python3` (extrai ASCII e UTF-16LE sem depender das variações do `strings`) e `unzip`.
#       Com --release, recusa também o ID de APP de teste do Google no manifesto/Info.plist (P-113),
#       e falha se não achar neles nenhum ID de app do AdMob para conferir.
#   tools/check_ads_formats.sh --self-test
set -euo pipefail

# Formatos fora do escopo, no código (só --source). `AdWidget`/`AdSize` só servem a banner/nativo. A segunda linha (SEC-R121-01,
# P-195) são os caminhos do `google_mobile_ads` 9.3.0 que abrem intersticial, app open ou banner
# **sem** escrever o nome da classe do formato (preloaders: o tipo de retorno do `pollAd` nem precisa
# aparecer; banner fluido; listeners e opções de banner/nativo).
FORBIDDEN='BannerAd|AdManagerBannerAd|InterstitialAd|AdManagerInterstitialAd|RewardedInterstitialAd|AppOpenAd|NativeAd|NativeTemplateStyle|AdWidget|AdSize|AnchoredAdaptiveBannerAdSize'
FORBIDDEN="$FORBIDDEN"'|InterstitialAdPreloader|AppOpenAdPreloader|InterstitialAdLoadCallback|AppOpenAdLoadCallback|RewardedInterstitialAdLoadCallback|FluidAdManagerBannerAd|FluidAdWidget|FluidAdSize|InlineAdaptiveSize|SmartBannerAdSize|BannerAdListener|AdManagerBannerAdListener|NativeAdListener|NativeAdOptions|AdWithView'
# O canal de plataforma do plugin: chamá-lo à mão (`loadBannerAd`, `loadInterstitialAd`) contorna a
# guarda por nome de classe.
PLUGIN_CHANNEL='plugins.flutter.io/google_mobile_ads'
# Métodos do canal que carregam um formato fora do escopo. O nome tem de chegar igual ao lado nativo,
# então resiste até ao `--obfuscate` e só está no snapshot de quem usa o formato.
CHANNEL_LOADS='loadBannerAd|loadAdManagerBannerAd|loadFluidAd|loadNativeAd|loadInterstitialAd|loadAdManagerInterstitialAd|loadRewardedInterstitialAd|loadAppOpenAd|MobileAds#startPreloading|MobileAds#pollAd'
# --binary: recusados como trecho de qualquer texto do snapshot...
BIN_ANYWHERE="$CHANNEL_LOADS"'|AdManagerInterstitialAd|AppOpenAd|AdWidget|InterstitialAdPreloader|InterstitialAdLoadCallback|BannerAdListener|NativeAdListener'
# ...e só como o texto inteiro, porque são parte de nomes que o plugin sempre leva. No snapshot o byte
# de tamanho do próximo texto pode ser legível e colar no nome (SEC-R150-04): até 2 caracteres a mais.
BIN_LINE='BannerAd|InterstitialAd|RewardedInterstitialAd|NativeAd'
TEST_APP_IDS='ca-app-pub-3940256099942544~'
ANY_APP_ID='ca-app-pub-[0-9]{16}~[0-9]{10}'
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

check_source() {
  local root="${1:-$ROOT/mobile}" bad=0 hits
  [[ -d "$root/lib" ]] || { echo "ERRO: $root/lib não existe; nada para conferir." >&2; return 2; }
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
  # No código do app, nem os gateways usam o interior do plugin ou pedem formato pelo canal
  # (SEC-R150-03).
  hits="$(grep -rEn --include='*.dart' \
    "package:google_mobile_ads/src/|\binstanceManager\b|$CHANNEL_LOADS" "$root/lib" || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: interior do plugin de anúncios ou carga de formato fora do escopo:" >&2; echo "$hits" >&2; bad=1
  fi
  # Anúncio pedido direto ao SDK nativo (SEC-R150-02): a busca no binário não olha o código nativo. A
  # única citação aceita é a chave do ID de app no manifesto; o registrante é gerado pelo Flutter.
  hits="$(grep -rnIE --exclude='GeneratedPluginRegistrant.*' \
    'com\.google\.android\.gms\.ads|com\.google\.android\.libraries\.ads|GoogleMobileAds' "$root/android/app/src" "$root/ios/Runner" 2>/dev/null \
    | sed 's/com\.google\.android\.gms\.ads\.APPLICATION_ID//g' \
    | grep -E ':[0-9]+:.*(com\.google\.android\.(gms|libraries)\.ads|GoogleMobileAds)' || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: código nativo do app usa o SDK de anúncios:" >&2; echo "$hits" >&2; bad=1
  fi
  # Config nativa: nada de activity/serviço de formato proibido declarado à mão.
  hits="$(grep -rEn "AdActivity|BannerAdView|GADBannerView|GADInterstitial" \
    "$root/android/app/src" "$root/ios/Runner" 2>/dev/null || true)"
  if [[ -n "$hits" ]]; then
    echo "ERRO: config nativa de formato fora do escopo:" >&2; echo "$hits" >&2; bad=1
  fi
  return $bad
}

# Texto legível de um arquivo ($1) para $2: ASCII ([\x20-\x7e\t]{6,}, igual ao GNU `strings -a -n 6`)
# e UTF-16LE (que o AXML e alguns plists usam). Tudo sai pelo python3 porque o `strings` do macOS
# não tem `-e l`, vaza byte não imprimível no fim do arquivo em `-a` e trunca trechos > 1.021 bytes
# em `-` (P-930, SEC-S1-70). Qualquer leitura que falhe é erro.
text_of() {
  python3 -I -c '
import re, sys
with open(sys.argv[1], "rb") as f:
    data = f.read()
out = sys.stdout.buffer
for m in re.finditer(rb"[\x20-\x7e\t]{6,}", data):
    out.write(m.group() + b"\n")
for m in re.finditer(rb"(?:[\x20-\x7e]\x00){6,}", data):
    out.write(m.group().replace(b"\x00", b"") + b"\n")
' "$1" > "$2" || return 1
}

# Chamada dentro de `||`, onde o `set -e` não vale: toda falha é conferida à mão.
check_binary() {
  local tmp rc=0
  tmp="$(mktemp -d)" || return 2
  scan_binary "$1" "${2:-}" "$tmp" || rc=$?
  rm -rf "$tmp"
  return $rc
}

scan_binary() {
  local target="$1" release="$2" tmp="$3" tree="$3/tree" txt="$3/texto"
  local bad=0 f dart_hits manifest_hits found=0 app_id=0 tool snapshots=0
  for tool in python3; do
    command -v "$tool" >/dev/null 2>&1 || { echo "ERRO: $tool não encontrado; sem ele a guarda não enxerga o binário." >&2; return 2; }
  done
  mkdir -p "$tree" || return 2
  if [[ -d "$target" ]]; then cp -a "$target/." "$tree/" || return 2
  else
    case "$target" in *.apk|*.aab|*.ipa) ;; *) echo "ERRO: esperado .apk, .aab, .ipa ou pasta (veio $target)." >&2; return 2 ;; esac
    [[ -f "$target" ]] || { echo "ERRO: $target não existe." >&2; return 2; }
    unzip -q -o "$target" -d "$tree" || { echo "ERRO: não consegui extrair $target." >&2; return 2; }
  fi
  # O que o Dart compilou: libapp.so (Android) e App.framework/App (iOS).
  while IFS= read -r f; do
    found=1; snapshots=$((snapshots + 1))
    text_of "$f" "$txt" || { echo "ERRO: não consegui ler $f." >&2; return 2; }
    dart_hits="$({ grep -Eo "$BIN_ANYWHERE" "$txt"; grep -E "^($BIN_LINE).{0,2}$" "$txt"; } | sort -u || true)"
    if [[ -n "$dart_hits" ]]; then
      echo "ERRO: formato fora do escopo no snapshot Dart ($f):" >&2; echo "$dart_hits" >&2; bad=1
    fi
    # Controle positivo: o app usa o Rewarded; sem ver o nome da classe e o do método do canal, o
    # "nada proibido" não prova nada.
    if ! grep -Eq '^RewardedAd.{0,2}$' "$txt"; then
      echo "ERRO: RewardedAd não aparece no snapshot Dart ($f): a guarda não enxerga os nomes. Build com --obfuscate?" >&2; bad=1
    fi
    if ! grep -qF 'loadRewardedAd' "$txt"; then
      echo "ERRO: loadRewardedAd não aparece no snapshot Dart ($f): a guarda não enxerga os métodos do canal." >&2; bad=1
    fi
  done < <(find "$tree" -type f \( -name 'libapp.so' -o -path '*App.framework/App' \))
  if [[ $found -eq 0 ]]; then
    echo "ERRO: nenhum snapshot Dart (libapp.so / App.framework/App) em $target." >&2; return 2
  fi
  if [[ "$release" == "--release" ]]; then
    found=0
    while IFS= read -r f; do
      found=1
      text_of "$f" "$txt" || { echo "ERRO: não consegui ler $f." >&2; return 2; }
      manifest_hits="$(grep -F "$TEST_APP_IDS" "$txt" | sort -u || true)"
      if [[ -n "$manifest_hits" ]]; then
        echo "ERRO: release com o ID de APP de teste do AdMob ($f). Use -PadmobAppId (Android) ou ADMOB_APP_ID (iOS)." >&2; bad=1
      fi
      if grep -Eq "$ANY_APP_ID" "$txt"; then app_id=1; fi
    done < <(find "$tree" -type f \( -name 'AndroidManifest.xml' -o -name 'Info.plist' \) -not -path '*/Frameworks/*')
    if [[ $found -eq 0 ]]; then
      echo "ERRO: nenhum AndroidManifest.xml / Info.plist em $target; o ID de app não foi conferido." >&2; return 2
    fi
    if [[ $app_id -eq 0 ]]; then
      echo "ERRO: nenhum ID de app do AdMob nos manifestos/Info.plist de $target; a guarda não conseguiu conferir." >&2; bad=1
    fi
  fi
  echo "snapshots Dart conferidos: $snapshots"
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

  mk_apk "$tmp/b1" "RewardedAd
loadRewardedAd
RewardedAdLoadCallback" "ca-app-pub-1111111111111111~2222222222"
  (cd "$tmp/b1" && zip -qr ../ok.apk .)
  expect ok  "apk só com Rewarded" check_binary "$tmp/ok.apk"
  expect ok  "apk de release com ID real" check_binary "$tmp/ok.apk" --release
  mk_apk "$tmp/b2" "RewardedAd
loadRewardedAd
BannerAd" "x"
  (cd "$tmp/b2" && zip -qr ../banner.apk .)
  expect err "apk com BannerAd no Dart" check_binary "$tmp/banner.apk"
  mk_apk "$tmp/b2b" "RewardedAd
loadRewardedAd
InterstitialAdPreloader" "x"
  (cd "$tmp/b2b" && zip -qr ../preloader.apk .)
  expect err "apk com InterstitialAdPreloader no Dart (P-195)" check_binary "$tmp/preloader.apk"
  local ok_lib=$'RewardedAd\nloadRewardedAd'
  mk_apk "$tmp/b3" "$ok_lib" "ca-app-pub-3940256099942544~3347511713"
  (cd "$tmp/b3" && zip -qr ../test.apk .)
  expect ok  "apk de teste fora do release" check_binary "$tmp/test.apk"
  expect err "apk de release com ID de teste" check_binary "$tmp/test.apk" --release
  # SEC-R135-02: quando a guarda não enxerga, ela falha.
  mk_apk "$tmp/b5" "nomesOfuscados
aBcDeFgH" "ca-app-pub-1111111111111111~2222222222"
  expect err "snapshot ofuscado" check_binary "$tmp/b5"
  expect err "snapshot ofuscado no release" check_binary "$tmp/b5" --release
  mk_apk "$tmp/b6" "$ok_lib" "ca-app-pub-1111111111111111~2222222222"
  mkdir -p "$tmp/b6/lib/x86_64"; echo nomesOfuscados > "$tmp/b6/lib/x86_64/libapp.so"
  expect err "um dos snapshots sem RewardedAd" check_binary "$tmp/b6"
  mk_apk "$tmp/b7" "$ok_lib" "x"; rm "$tmp/b7/AndroidManifest.xml"
  expect ok  "sem manifesto, fora do release" check_binary "$tmp/b7"
  expect err "release sem manifesto nem Info.plist" check_binary "$tmp/b7" --release
  mk_apk "$tmp/b8" "$ok_lib" "nada que pareça um ID"
  expect err "release sem ID de app legível" check_binary "$tmp/b8" --release
  utf16() { python3 -I -c 'import sys; open(sys.argv[1],"wb").write(b"\x03\x00" + sys.argv[2].encode("utf-16-le"))' "$1" "$2"; }
  mk_apk "$tmp/b9" "$ok_lib" "x"; utf16 "$tmp/b9/AndroidManifest.xml" "ca-app-pub-3940256099942544~3347511713"
  expect err "ID de teste em UTF-16" check_binary "$tmp/b9" --release
  utf16 "$tmp/b9/AndroidManifest.xml" "ca-app-pub-1111111111111111~2222222222"
  expect ok  "ID real em UTF-16" check_binary "$tmp/b9" --release
  # D-117 (P-276): o que o plugin sempre leva passa; o que só o formato proibido traz, não.
  # As 26 classes de FORBIDDEN menos as 10 que o plugin mantém no snapshot do app.
  local kept='AdManagerBannerAd AdSize AdWithView AnchoredAdaptiveBannerAdSize FluidAdManagerBannerAd
    FluidAdSize InlineAdaptiveSize NativeAdOptions NativeTemplateStyle SmartBannerAdSize'
  local base="$ok_lib" i=0 n
  mk_bin() { i=$((i + 1)); mk_apk "$tmp/r$i" "$1" "x"; }
  for n in $kept; do base+=$'\n'"$n"; done
  mk_bin "$base"; expect ok "as 10 classes que o plugin mantém" check_binary "$tmp/r$i"
  # Os métodos do canal vão por extenso (SEC-R159-01): se o laço percorresse `CHANNEL_LOADS`, tirar
  # um nome da lista passaria sem falha.
  local channel='loadBannerAd loadAdManagerBannerAd loadFluidAd loadNativeAd loadInterstitialAd
    loadAdManagerInterstitialAd loadRewardedInterstitialAd loadAppOpenAd MobileAds#startPreloading
    MobileAds#pollAd'
  local forbidden
  IFS='|' read -ra forbidden <<< "$FORBIDDEN"
  for n in $channel; do
    mk_bin "$base"$'\n'"$n"; expect err "$n no snapshot" check_binary "$tmp/r$i"
  done
  local banned=0
  for n in "${forbidden[@]}"; do
    [[ " $(echo $kept) " == *" $n "* ]] && continue
    banned=$((banned + 1))
    mk_bin "$base"$'\n'"$n"; expect err "$n no snapshot" check_binary "$tmp/r$i"
  done
  [[ $banned -eq 16 ]] || { echo "FALHA: esperadas 16 classes proibidas no binário, há $banned" >&2; fail=1; }
  for n in AppOpenAdLoadCallbackR InterstitialAdR; do
    mk_bin "$base"$'\n'"$n"; expect err "$n (nome colado no vizinho)" check_binary "$tmp/r$i"
  done
  mk_bin "$base"$'\nNativeAdOptions\nonRewardedInterstitialAdUserEarnedReward'
  expect ok  "nomes parecidos que sempre estão no app" check_binary "$tmp/r$i"
  mk_bin $'RewardedAdR\nloadRewardedAd'; expect ok "RewardedAd colado no vizinho" check_binary "$tmp/r$i"
  mk_bin "RewardedAd"; expect err "sem loadRewardedAd" check_binary "$tmp/r$i"
  mk_bin "loadRewardedAd"; expect err "sem RewardedAd (ofuscado)" check_binary "$tmp/r$i"
  # P-930 / SEC-S1-71: bytes não imprimíveis colados no texto e no fim do arquivo (como no snapshot
  # real). Rodamos em UTF-8 explícito porque o defeito do BSD grep com 0x81 aparecia em UTF-8, e
  # também com 2 chars + 0x81 para pegar vazamento em qualquer locale (inclusive C).
  mk_raw() { i=$((i + 1)); mkdir -p "$tmp/r$i/lib/arm64-v8a"; printf "$1" > "$tmp/r$i/lib/arm64-v8a/libapp.so"; }
  in_utf8() { ( LC_ALL=C.UTF-8 "$@" ); }
  mk_raw '\345RewardedAd\240loadRewardedAd\201'
  expect ok  "snapshot com 0x81 no fim e bytes altos vizinhos" in_utf8 check_binary "$tmp/r$i"
  mk_raw 'RewardedAd\201loadRewardedAd\201loadInterstitialAd\201'
  expect err "loadInterstitialAd antes de 0x81 no fim" in_utf8 check_binary "$tmp/r$i"
  mk_raw 'RewardedAd\201loadRewardedAd\201InterstitialAdR\201'
  expect err "InterstitialAdR antes de 0x81 no fim" in_utf8 check_binary "$tmp/r$i"
  mk_raw 'RewardedAd\201loadRewardedAd\201InterstitialAdRR\201'
  expect err "InterstitialAdRR antes de 0x81 no fim (qualquer locale)" check_binary "$tmp/r$i"
  # SEC-S1-70: trecho legível longo (> 1.021 bytes, limite do `strings -` no macOS) antes de
  # nome proibido, seguido de mais dados e colado no fim do arquivo.
  local pad
  pad="$(printf '%5000s' '' | tr ' ' 'A')"
  mk_raw "RewardedAd\\201loadRewardedAd\\201${pad}loadBannerAd\\201maisTexto\\201"
  expect err "nome proibido depois de 5.000 caracteres legíveis" check_binary "$tmp/r$i"
  mk_raw "RewardedAd\\201loadRewardedAd\\201${pad}loadBannerAd"
  expect err "nome proibido depois de 5.000 caracteres colado no fim" check_binary "$tmp/r$i"
  # D-117: o que o --source passa a ver.
  local gw=lib/core/ads/admob_gateway.dart
  mk_src "$tmp/g1"; echo "import 'package:google_mobile_ads/src/ad_instance_manager.dart';" > "$tmp/g1/$gw"
  expect err "gateway importa o interior do plugin" check_source "$tmp/g1"
  mk_src "$tmp/g2"; echo "f() => instanceManager.channel;" > "$tmp/g2/$gw"
  expect err "instanceManager no gateway" check_source "$tmp/g2"
  mk_src "$tmp/g3"; echo "f() => c.invokeMethod('loadInterstitialAd');" > "$tmp/g3/$gw"
  expect err "loadInterstitialAd no gateway" check_source "$tmp/g3"
  # Os 10 também no --source: no binário, dois deles ainda cairiam pelo nome da classe que contêm.
  for n in $channel; do
    mk_src "$tmp/c_$n"; echo "f() => c.invokeMethod('$n');" > "$tmp/c_$n/$gw"
    expect err "$n no gateway" check_source "$tmp/c_$n"
  done
  mk_src "$tmp/n1"; echo 'import com.google.android.gms.ads.AdView' > "$tmp/n1/android/app/src/M.kt"
  expect err "Kotlin usa o SDK de anúncios" check_source "$tmp/n1"
  mk_src "$tmp/n1b"; echo 'import com.google.android.libraries.ads.mobile.sdk.banner.AdView' > "$tmp/n1b/android/app/src/M.kt"
  expect err "Kotlin usa o SDK de anúncios de nova geração" check_source "$tmp/n1b"
  mk_src "$tmp/n2"; echo 'import GoogleMobileAds' > "$tmp/n2/ios/Runner/M.swift"
  expect err "Swift usa o SDK de anúncios" check_source "$tmp/n2"
  mk_src "$tmp/n3"
  echo '<meta-data android:name="com.google.android.gms.ads.APPLICATION_ID"/>' > "$tmp/n3/android/app/src/AndroidManifest.xml"
  echo 'new io.flutter.plugins.googlemobileads.GoogleMobileAdsPlugin();' > "$tmp/n3/android/app/src/GeneratedPluginRegistrant.java"
  expect ok  "chave do ID de app e registrante gerado" check_source "$tmp/n3"
  printf 'corrompido' > "$tmp/ruim.apk"
  expect err "zip corrompido" check_binary "$tmp/ruim.apk"
  expect err "--source numa pasta sem lib/" check_source "$tmp/nao-existe"
  # Máquina sem `python3`, ou com um que falha (não depende mais de `strings`).
  local t bin="$tmp/bin"
  mkdir -p "$bin"
  for t in mktemp rm mkdir cp find grep sort unzip; do ln -s "$(command -v "$t")" "$bin/$t"; done
  with_path() { local p="$1"; shift; ( PATH="$p"; "$@" ); }
  expect err "máquina sem python3" with_path "$bin" check_binary "$tmp/b1"
  printf '#!/bin/sh\nexit 1\n' > "$bin/python3"; chmod +x "$bin/python3"
  expect err "python3 que falha" with_path "$bin" check_binary "$tmp/b1"
  rm "$bin/python3"; ln -s "$(command -v python3)" "$bin/python3"
  expect ok  "funciona só com python3, sem strings no PATH" with_path "$bin" check_binary "$tmp/b1"
  # Argumento desconhecido ou sobrando.
  local self="$ROOT/tools/check_ads_formats.sh"
  expect ok  "linha de comando certa" bash "$self" --binary "$tmp/ok.apk" --release
  expect err "--Release" bash "$self" --binary "$tmp/test.apk" --Release
  expect err "terceiro argumento vazio" bash "$self" --binary "$tmp/test.apk" ""
  expect err "argumento sobrando no --binary" bash "$self" --binary "$tmp/ok.apk" --release x
  expect err "argumento sobrando no --source" bash "$self" --source "$tmp/s1" x
  expect err "argumento no lugar da pasta do --source" bash "$self" --source --Release
  expect err "argumento sobrando no --self-test" bash "$self" --self-test x
  expect err "opção desconhecida" bash "$self" --Binary "$tmp/ok.apk"
  mkdir -p "$tmp/b4" && echo x > "$tmp/b4/y"; (cd "$tmp/b4" && zip -qr ../semdart.apk .)
  expect err "apk sem snapshot Dart" check_binary "$tmp/semdart.apk"
  expect err "extensão errada" check_binary "$tmp/b1/AndroidManifest.xml"
  rm -rf "$tmp"
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

usage() { echo "uso: $0 --source [pasta] | --binary <app.apk|app.aab|app.ipa|pasta> [--release] | --self-test" >&2; exit 2; }

case "${1:-}" in
  --self-test) [[ $# -eq 1 ]] || usage; self_test ;;
  --source) [[ $# -le 2 ]] || usage; check_source "${2:-}" && echo "ok: só Rewarded no código" ;;
  --binary) [[ $# -eq 2 || ( $# -eq 3 && "${3:-}" == "--release" ) ]] || usage
            check_binary "$2" "${3:-}" && echo "ok: sem formato fora do escopo no snapshot Dart" ;;
  *) usage ;;
esac
