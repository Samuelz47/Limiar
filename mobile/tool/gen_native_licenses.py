#!/usr/bin/env python3
"""Gera `lib/app/native_licenses.g.dart` com os avisos das bibliotecas nativas (P-548).

Baixa cada texto da fonte oficial, confere o SHA-256 e escreve o Dart. Só biblioteca padrão.

    python3 mobile/tool/gen_native_licenses.py

Ao subir a versão de um SDK: trocar a versão e o SHA-256 aqui e rodar de novo. O script para se o
arquivo baixado não bater. O inventário completo do release Android está em `tools/android_release_libs.txt`,
conferido no CI (P-549, D-221).
"""

import base64
import gzip
import hashlib
import html.parser
import io
import json
import pathlib
import re
import sys
import tarfile
import textwrap
import urllib.request
import zipfile

OUT = pathlib.Path(__file__).resolve().parents[1] / "lib/app/native_licenses.g.dart"
MAVEN = "https://dl.google.com/dl/android/maven2"

# (grupo, artefato, versão, sha256). Cada AAR traz `third_party_licenses.{json,txt}`, a lista de
# avisos que o próprio Google publica: https://developers.google.com/android/guides/opensource
AARS = [
    ("com.google.android.gms", "play-services-ads", "25.5.0",
     "9c27b4a694954e13b4f60c071f894e579340452e250056fa43a1768ca93ddb29"),
    ("com.google.android.gms", "play-services-ads-api", "25.5.0",
     "cf6d18d864c00a0a8af7003ccaa4813fc1a9718f6b6c683aa68512316fc3fae2"),
    ("com.google.android.ump", "user-messaging-platform", "4.0.0",
     "429889c7108caf88207d5d078e8fa7655a0ec6aca718399f27455bebe5978621"),
    ("com.google.android.gms", "play-services-basement", "18.10.0",
     "859963500c141053043e6b02ff3065609184078d8c72799f4d162058be52fff8"),
    ("com.google.android.gms", "play-services-tasks", "18.4.1",
     "e8e3a012e50209f80ce2d988ad3b31927d20fee155d0b6538859bc0d903673d2"),
    ("com.google.android.gms", "play-services-appset", "16.0.1",
     "e04ecd4f75cf45ca2c37bb53fb20945a9c5a322c15e16c2419706d672fb0100e"),
    ("com.google.android.gms", "play-services-ads-identifier", "18.0.0",
     "730c9b67e4f85dbb3849f4f3e42a5047cee1f59c2326469d01d96d0fbd21181a"),
    ("com.google.android.gms", "play-services-measurement-sdk-api", "20.1.2",
     "cd910d45be7ebe3b70c9a4c16c9bee65e8748115ed40123643984f35e91b5f38"),
    ("com.google.android.play", "hsdp", "2.0.1",
     "5e57065e411d985f4e4eb0cd028c617c3a5d3bf836d20fc524ec23a0df39af75"),
]

# Play Games (M4-T34, D-209): o SDK e o `play-services-base`, que ele traz. Os AARs de cima já cobrem
# `basement` e `tasks`.
GAMES_AARS = [
    ("com.google.android.gms", "play-services-games-v2", "22.1.0",
     "da31b7a5a8682a0b00428999de1a26fc537b06db755c0d15e57e0eac1f000043"),
    ("com.google.android.gms", "play-services-base", "18.9.0",
     "a071d2f2b09a81182db7b10fe62f5ce24ec8646529400ff1423f9be1178c2cb5"),
]

# Cobrança do Google Play (M4-T40, D-215): o `billing` e o que ele traz além dos AARs de cima
# (`basement`, `tasks` e `base` já estão neles).
BILLING_AARS = [
    ("com.android.billingclient", "billing", "9.1.0",
     "d28286d4e4c18725510980de01211d9b72501e7146d96817fa0c9999af9b0d22"),
    ("com.google.android.gms", "play-services-location", "19.0.0",
     "6b205c43ba5df751eca8ce9dae7a58effafac7d637fb4fc708a7522d1b99cf80"),
    ("com.google.android.gms", "play-services-places-placereport", "17.0.0",
     "2c7fd63ad02f28150ae4ffe4615dac7d694d790e2c4667f777aedc8ee054e929"),
    ("com.google.android.datatransport", "transport-api", "5.0.0",
     "a42703ad653154bbf365731b91bce5e9313d75ebdc626f1f33d5be0393cf4124"),
    ("com.google.android.datatransport", "transport-backend-cct", "5.0.0",
     "0213d2ad87cc1e3b717f6502681fe9c43273a5d9bb5353a5a21c8df404e32d37"),
    ("com.google.android.datatransport", "transport-runtime", "5.0.0",
     "88f7db549974ddb062d039c909d60955ae8f39c3b54d0fa97021274a948dad1c"),
]

# Push de convite (S1-T13, D-314): o `firebase-messaging` e o que ele traz além dos de cima.
PUSH_AARS = [
    ("com.google.firebase", "firebase-messaging", "26.0.3",
     "ba602eaf3086ec20423470d32936899e00ce18ef981bf64c658c7a6c0869a886"),
    ("com.google.firebase", "firebase-common", "23.0.0",
     "f8595dd404aa37bb4a92824ffd7b0325428432079ce4908ea3f97af1c6b33f0f"),
    ("com.google.firebase", "firebase-components", "20.0.0",
     "1a39e0a88fe34ee4c911cb10da88488c487714692cbdfacac6015ddeffa0029b"),
    ("com.google.firebase", "firebase-datatransport", "21.0.0",
     "72b3a3265676439b21331477653023274bce4f3fb94d8b32b6d1cb0ad335b2eb"),
    ("com.google.firebase", "firebase-encoders-json", "19.0.0",
     "f72d65dfd4a6f3850ac93cacf720433adbe932179884455fa7c5dd5db5a475c4"),
    ("com.google.firebase", "firebase-iid-interop", "17.1.0",
     "0b7c3721c84b62e70415307239ed4a7f998989084bf2833f90b9f5bea3095a05"),
    ("com.google.firebase", "firebase-installations-interop", "18.0.0",
     "fab7f3633204dd1c889a2ea419bfc1937e0e3766aae236a4b9d3c665d59765eb"),
    ("com.google.firebase", "firebase-installations", "20.0.0",
     "30b9c50a81e706bbe7fcac0f112a11cb151afd74f339b522631b8fd2b485e82e"),
    ("com.google.firebase", "firebase-measurement-connector", "19.0.0",
     "dba74d6bf94647ee397bf7afb2ab07f6fe8d13157e56785fa540a2a13ed82c99"),
    ("com.google.android.gms", "play-services-cloud-messaging", "17.4.0",
     "c525314ab50fb6bb915da1dab99ea71b45fdb2aeb5ea6b857e7b9562ebbb8c85"),
    ("com.google.android.gms", "play-services-stats", "17.0.2",
     "dd4314a53f49a378ec146103d36232b96c75454d29526336ccbdf132941764d3"),
]

# Play Age Signals (M4-T43, D-213) e o `core-common`, que ele traz (Play Core SDK Terms of Service). Os
# de cima já cobrem `basement` e `tasks`.
AGE_AARS = [
    ("com.google.android.play", "age-signals", "0.0.6",
     "d4cd5e5db6b53f3c51b784bd9ae648b1a2b4eb51b5d9b5dee276809bf0a8e36d"),
    ("com.google.android.play", "core-common", "2.0.4",
     "36400824014fc61d9379b13dd1ab13f6514847fb04347c0fdfe618bace78f3ed"),
]

# checker-qual (vem do Guava, que o AdMob traz): MIT, com o aviso dentro do próprio jar.
CHECKER = (
    "https://repo1.maven.org/maven2/org/checkerframework/checker-qual/3.12.0/checker-qual-3.12.0.jar",
    "ff10785ac2a357ec5de9c293cb982a2cbb605c0309ea4cc1cb9b9bc6dbe7f3cb",
)

# O app leva o AdMob pelo Swift Package Manager, e o zip de lá não traz licença. Os avisos saem do
# `LICENSE` do pacote CocoaPods da mesma versão (https://cdn.cocoapods.org, Google-Mobile-Ads-SDK).
# O UMP não traz arquivo de licença em nenhum dos dois.
IOS_ADS = (
    "https://dl.google.com/dl/cpdc/9f8f92c1c50e3a89/Google-Mobile-Ads-SDK-13.13.0.tar.gz",
    "f5f9506ebff906f1bbdd2c4fc199eb6d30a374c1252b033a62ba767aabb506ae",
)
APACHE = (
    "https://www.apache.org/licenses/LICENSE-2.0.txt",
    "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30",
)
# A página muda o HTML a cada acesso: o SHA-256 é o do texto extraído (versão de 2026-04-28).
ANDROID_SDK_TERMS_URL = "https://developer.android.com/studio/terms"
ANDROID_SDK_TERMS_SHA = "d084c36cb0d07c30ac015f0c2a5c772d4f7566a07784f4dfd04d5b1dac08ede7"


def fetch(url):
    request = urllib.request.Request(url, headers={"User-Agent": "license-generator"})
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read()


def checked(data, sha, what):
    got = hashlib.sha256(data).hexdigest()
    if got != sha:
        sys.exit(f"SHA-256 de {what} mudou: {got}. Confira a fonte antes de atualizar o script.")
    return data


class Article(html.parser.HTMLParser):
    """Texto do corpo do artigo de developer.android.com."""

    VOID = {"br", "img", "meta", "input", "hr", "link"}

    def __init__(self):
        super().__init__()
        self.depth = 0
        self.out = []

    def handle_starttag(self, tag, attrs):
        css = dict(attrs).get("class") or ""
        if (self.depth or "devsite-article-body" in css) and tag not in self.VOID:
            self.depth += 1
        if self.depth and tag in ("p", "h1", "h2", "h3", "li", "br", "div"):
            self.out.append("\n\n")

    def handle_endtag(self, tag):
        if self.depth and tag not in self.VOID:
            self.depth -= 1

    def handle_data(self, data):
        if self.depth:
            self.out.append(data)


def android_sdk_terms():
    parser = Article()
    parser.feed(fetch(ANDROID_SDK_TERMS_URL).decode("utf-8"))
    blocks = re.split(r"\n\s*\n", "".join(parser.out))
    text = "\n\n".join(" ".join(b.split()) for b in blocks if b.split())
    checked(text.encode(), ANDROID_SDK_TERMS_SHA, "termos do Android SDK")
    return text


def android_notices(aars):
    """[[componentes, texto]], um por texto distinto (compara ignorando espaços)."""
    seen = {}
    for group, artifact, version, sha in aars:
        url = f"{MAVEN}/{group.replace('.', '/')}/{artifact}/{version}/{artifact}-{version}.aar"
        aar = zipfile.ZipFile(io.BytesIO(checked(fetch(url), sha, artifact)))
        index = json.loads(aar.read("third_party_licenses.json"))
        blob = aar.read("third_party_licenses.txt")
        for name, span in index.items():
            raw = blob[span["start"]:span["start"] + span["length"]]
            text = raw.decode("utf-8", "replace").strip("\n")
            key = " ".join(text.split()).lower()
            seen.setdefault(key, [set(), text])[0].add(name)
    return sorted([[sorted(names), text] for names, text in seen.values()],
                  key=lambda item: item[0][0].lower())


def ios_ads_notices():
    url, sha = IOS_ADS
    archive = tarfile.open(fileobj=io.BytesIO(checked(fetch(url), sha, "pacote do AdMob para iOS")))
    return archive.extractfile("./LICENSE").read().decode("utf-8", "replace")


def checker_notice():
    url, sha = CHECKER
    jar = zipfile.ZipFile(io.BytesIO(checked(fetch(url), sha, "checker-qual")))
    return jar.read("META-INF/LICENSE.txt").decode("utf-8").strip("\n")


def extra_notices(aars, ads):
    """Só os textos que ainda não aparecem em `ads`; os repetidos vão só pelo nome."""
    known = {" ".join(text.split()).lower() for _, text in ads}
    found = android_notices(aars)
    repeated = sorted(
        {name for names, text in found if " ".join(text.split()).lower() in known for name in names},
        key=lambda name: (name.lower(), name.swapcase()),
    )
    new = [item for item in found if " ".join(item[1].split()).lower() not in known]
    return {"repeated": repeated, "new": new}


def packed(name, value):
    data = gzip.compress(value.encode("utf-8"), 9, mtime=0)
    lines = textwrap.wrap(base64.b64encode(data).decode(), 76)
    body = "\n".join(f"    '{line}'" for line in lines)
    return f"const String {name} =\n{body};\n"


def main():
    url, sha = APACHE
    apache = checked(fetch(url), sha, "Apache 2.0").decode("utf-8")
    assert "'''" not in apache
    ads = android_notices(AARS)
    games = extra_notices(GAMES_AARS, ads)
    billing = extra_notices(BILLING_AARS, ads + games["new"])
    parts = [
        "// GERADO por mobile/tool/gen_native_licenses.py (P-548). Não editar à mão.\n"
        "// Os blocos em base64 são texto UTF-8 comprimido com gzip.\n",
        f"const String kApacheLicense = r'''\n{apache}''';\n",
        "/// `[[componentes, texto]]` em JSON: avisos dos AARs do AdMob e do UMP.\n"
        + packed("kAndroidAdsNotices", json.dumps(ads, ensure_ascii=False)),
        "/// Avisos dos AARs do Play Games que os do AdMob não trazem, e os nomes dos repetidos.\n"
        + packed("kAndroidGamesNotices", json.dumps(games, ensure_ascii=False)),
        "/// Avisos dos AARs do Play Age Signals, na mesma forma.\n"
        + packed("kAndroidAgeNotices", json.dumps(extra_notices(AGE_AARS, ads), ensure_ascii=False)),
        "/// Avisos dos AARs da cobrança do Google Play que o AdMob e o Play Games não mostram.\n"
        + packed("kAndroidBillingNotices", json.dumps(billing, ensure_ascii=False)),
        "/// Avisos dos AARs do push que as entradas anteriores não mostram.\n"
        + packed("kAndroidPushNotices",
                 json.dumps(extra_notices(PUSH_AARS, ads + games["new"] + billing["new"]), ensure_ascii=False)),
        "/// `META-INF/LICENSE.txt` do checker-qual (MIT).\n"
        + packed("kAndroidCheckerNotice", json.dumps([[["checker-qual"], checker_notice()]], ensure_ascii=False)),
        f"/// {ANDROID_SDK_TERMS_URL}\n" + packed("kAndroidSdkTerms", android_sdk_terms()),
        "/// `LICENSE` do pacote CocoaPods Google-Mobile-Ads-SDK 13.13.0 (o app leva o AdMob pelo SPM).\n"
        + packed("kIosAdsNotices", ios_ads_notices()),
    ]
    OUT.write_text("\n".join(parts), encoding="utf-8", newline="\n")
    print(f"ok: {OUT} ({OUT.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
