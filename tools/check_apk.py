#!/usr/bin/env python3
"""Confere o APK de release que o CI compila (P-198, P-656, P-549; D-221) e a assinatura do AAB
(P-905). Só biblioteca padrão.

    python3 tools/check_apk.py permissions <app.apk>
        Compara as permissões do manifesto mesclado do APK com `tools/android_permissions.txt`.
        Permissão nova ou faltando reprova; `com.android.vending.BILLING` tem de existir e permissão
        de localização não pode existir, mesmo que alguém a escreva na lista. Precisa do `aapt2`
        (variável AAPT2 ou ANDROID_HOME/build-tools).
    python3 tools/check_apk.py libs <app.apk> <deps.txt>
        Compara as dependências resolvidas do release (geradas por `tools/android_release_deps.gradle`)
        e as bibliotecas `.so` do APK com `tools/android_release_libs.txt`, e confere que os avisos que
        os AARs publicam (`third_party_licenses`) estão em `native_licenses.g.dart`.
    python3 tools/check_apk.py signature <app.aab> [--sha1 <SHA-1 da chave de upload>]
        Recusa o AAB sem assinatura ou assinado com a chave de debug do Android. Com `--sha1`, exige
        que o certificado seja o da chave de upload. Precisa do `keytool` (JAVA_HOME ou PATH).
    python3 tools/check_apk.py --self-test
"""

import base64
import contextlib
import glob
import gzip
import io
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
PERMISSIONS_LIST = ROOT / "tools/android_permissions.txt"
LIBS_LIST = ROOT / "tools/android_release_libs.txt"
NOTICES = ROOT / "mobile/lib/app/native_licenses.g.dart"
PACKAGE = "tech.mastsoft.limiar"
REQUIRED = "com.android.vending.BILLING"
ANDROID_NS = "http://schemas.android.com/apk/res/android"


class Unreadable(Exception):
    """A guarda não conseguiu enxergar o que tinha de conferir."""


def rows(text, columns):
    """Linhas `a | b | c` de uma lista versionada; `#` comenta."""
    found = []
    for number, line in enumerate(text.splitlines(), 1):
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        parts = [p.strip() for p in line.split("|")]
        if len(parts) != columns or not all(parts):
            raise Unreadable(f"linha {number} da lista: esperadas {columns} colunas preenchidas: {line}")
        found.append(parts)
    return found


# --- permissões ---


def manifest_permissions(xmltree):
    """{(`uses`|`declares`, nome)} a partir de `aapt2 dump xmltree --file AndroidManifest.xml`."""
    found = set()
    pending = None  # (indentação, tipo) do elemento de permissão ainda sem nome
    package = False
    for line in xmltree.splitlines():
        indent = len(line) - len(line.lstrip())
        text = line.strip()
        if text.startswith("E: "):
            if pending:
                raise Unreadable("elemento de permissão sem android:name legível")
            tag = text[3:].split()[0]
            if tag.startswith("uses-permission"):
                pending = (indent, "uses")
            elif tag == "permission":
                pending = (indent, "declares")
        elif text.startswith(f'A: package="{PACKAGE}"'):
            package = True
        elif pending and text.startswith(f"A: {ANDROID_NS}:name("):
            value = re.search(r'\)="([^"]+)"', text)
            if not value:
                raise Unreadable(f"nome de permissão ilegível: {text}")
            found.add((pending[1], value[1]))
            pending = None
    if pending:
        raise Unreadable("elemento de permissão sem android:name legível")
    if not package:
        raise Unreadable(f"o manifesto lido não é o de {PACKAGE}")
    if ("uses", "android.permission.INTERNET") not in found:
        raise Unreadable("o manifesto lido não tem INTERNET: a leitura não está enxergando")
    return found


def check_permissions(found, listed_text):
    listed = set()
    for kind, name, _source, _why in rows(listed_text, 4):
        if kind not in ("uses", "declares"):
            raise Unreadable(f"tipo desconhecido na lista: {kind}")
        listed.add((kind, name))
    errors = []
    for kind, name in sorted(found - listed):
        errors.append(f"permissão NOVA no APK, fora da lista: {kind} {name} "
                      "(veja build/app/outputs/logs/manifest-merger-release-report.txt)")
    for kind, name in sorted(listed - found):
        errors.append(f"permissão da lista que FALTA no APK: {kind} {name}")
    if ("uses", REQUIRED) not in found:
        errors.append(f"{REQUIRED} tem de existir (cobrança, M4-T40)")
    for _kind, name in sorted(found):
        if "LOCATION" in name.upper():
            errors.append(f"permissão de localização proibida: {name}")
    return errors


def aapt2_path():
    if os.environ.get("AAPT2"):
        return os.environ["AAPT2"]
    home = os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT")
    found = glob.glob(f"{home}/build-tools/*/aapt2") if home else []
    if not found:
        raise Unreadable("aapt2 não encontrado (defina ANDROID_HOME ou AAPT2)")
    version = lambda p: [int(n) for n in re.findall(r"\d+", pathlib.Path(p).parent.name)]
    return max(found, key=version)


def dump_manifest(apk):
    run = subprocess.run(
        [aapt2_path(), "dump", "xmltree", "--file", "AndroidManifest.xml", str(apk)],
        capture_output=True, text=True)
    if run.returncode != 0:
        raise Unreadable(f"aapt2 falhou em {apk}: {run.stderr.strip()}")
    return run.stdout


# --- bibliotecas ---


def normalized(coordinate):
    """A versão dos artefatos do motor do Flutter é o hash do motor: fica `*`."""
    group, artifact, version = coordinate.split(":")
    return f"{group}:{artifact}:{'*' if group == 'io.flutter' else version}"


def resolved_coordinates(deps_text):
    found = {line.strip() for line in deps_text.splitlines() if line.strip()}
    bad = sorted(c for c in found if c.count(":") != 2)
    if bad:
        raise Unreadable(f"linha inesperada na lista de dependências: {bad[0]}")
    if not any(c.startswith("io.flutter:flutter_embedding_release:") for c in found):
        raise Unreadable("a lista de dependências não tem o motor do Flutter: não é a do release")
    return found


def apk_native_libs(apk):
    with zipfile.ZipFile(apk) as archive:
        names = {n.rsplit("/", 1)[1] for n in archive.namelist()
                 if n.startswith("lib/") and n.endswith(".so")}
    if "libflutter.so" not in names:
        raise Unreadable(f"{apk} não tem libflutter.so: não é um APK do app")
    return names


def check_libs(coordinates, native, listed_text):
    listed = {r[0] for r in rows(listed_text, 4)}
    found = {normalized(c) for c in coordinates} | {f"so:{n}" for n in native}
    errors = [f"biblioteca NOVA no release, fora do inventário: {c}" for c in sorted(found - listed)]
    errors += [f"biblioteca do inventário que FALTA no release: {c}" for c in sorted(listed - found)]
    return errors


def squeezed(text):
    return " ".join(text.split()).lower()


def shown_notices(dart):
    """Os textos de aviso que o app mostra no Android."""
    shown = set()
    blocks = re.findall(r"const String (kAndroid\w+) =\n((?:\s*'[^']*'\n?)+);", dart)
    for name, body in blocks:
        raw = gzip.decompress(base64.b64decode("".join(re.findall(r"'([^']*)'", body))))
        if name == "kAndroidSdkTerms":
            continue
        value = json.loads(raw)
        for _components, text in value if isinstance(value, list) else value["new"]:
            shown.add(squeezed(text))
    if not shown:
        raise Unreadable("nenhum aviso lido de native_licenses.g.dart")
    return shown


def check_notices(coordinates, cache, dart):
    """Cada aviso dentro de um AAR do release tem de estar no app."""
    shown = shown_notices(dart)
    errors = []
    with_notices = 0
    for coordinate in sorted(coordinates):
        group, artifact, version = coordinate.split(":")
        if group == "io.flutter":
            continue  # o Flutter registra os avisos do motor sozinho
        folder = pathlib.Path(cache) / group / artifact / version
        for aar in folder.glob("*/*.aar"):
            with zipfile.ZipFile(aar) as archive:
                if "third_party_licenses.json" not in archive.namelist():
                    continue
                with_notices += 1
                index = json.loads(archive.read("third_party_licenses.json"))
                blob = archive.read("third_party_licenses.txt")
            missing = sorted(
                name for name, span in index.items()
                if squeezed(blob[span["start"]:span["start"] + span["length"]]
                            .decode("utf-8", "replace").strip("\n")) not in shown)
            if missing:
                errors.append(f"avisos de {coordinate} que o app não mostra: {', '.join(missing)} "
                              "(atualize mobile/tool/gen_native_licenses.py e gere de novo)")
    if not with_notices:
        raise Unreadable(f"nenhum AAR com third_party_licenses em {cache}: a conferência não enxerga")
    return errors


# --- assinatura (P-905) ---


def keytool_certificates(output):
    """[(dono, SHA-1)] a partir de `keytool -printcert -jarfile` em inglês."""
    owners = re.findall(r"^Owner: (.+)$", output, re.MULTILINE)
    prints = re.findall(r"^\s*SHA1: ([0-9A-F:]{59})\s*$", output, re.MULTILINE)
    if not prints or len(owners) != len(prints):
        raise Unreadable("nenhum certificado lido: o arquivo não está assinado ou o keytool não foi entendido")
    return list(zip(owners, prints))


def check_signature(certificates, expected=None):
    errors = []
    if any("CN=Android Debug" in owner for owner, _ in certificates):
        errors.append("assinado com a chave de DEBUG do Android")
    if expected is not None:
        wanted = expected.replace(":", "").strip().upper()
        if not re.fullmatch(r"[0-9A-F]{40}", wanted):
            raise Unreadable("--sha1 não é um SHA-1 (40 dígitos hexadecimais, com ou sem dois-pontos)")
        if any(sha1.replace(":", "") != wanted for _, sha1 in certificates):
            errors.append("o certificado não é o da chave esperada")
    return errors


def read_signature(aab):
    with zipfile.ZipFile(aab) as archive:
        if "BundleConfig.pb" not in archive.namelist():
            raise Unreadable(f"{aab} não é um AAB")
    home = os.environ.get("JAVA_HOME")
    keytool = str(pathlib.Path(home) / "bin/keytool") if home else "keytool"
    run = subprocess.run([keytool, "-J-Duser.language=en", "-printcert", "-jarfile", str(aab)],
                         capture_output=True, text=True, errors="replace")
    if run.returncode != 0:
        raise Unreadable(f"keytool falhou em {aab}: {(run.stderr or run.stdout).strip()}")
    return keytool_certificates(run.stdout)


def report(errors, ok):
    for error in errors:
        print(f"ERRO: {error}", file=sys.stderr)
    if errors:
        return 1
    print(f"ok: {ok}")
    return 0


def run(argv):
    try:
        if argv[:1] == ["permissions"] and len(argv) == 2:
            found = manifest_permissions(dump_manifest(argv[1]))
            return report(check_permissions(found, PERMISSIONS_LIST.read_text(encoding="utf-8")),
                          f"{len(found)} permissões do APK iguais à lista")
        if argv[:1] == ["libs"] and len(argv) == 3:
            coordinates = resolved_coordinates(pathlib.Path(argv[2]).read_text(encoding="utf-8"))
            native = apk_native_libs(argv[1])
            cache = os.environ.get("GRADLE_USER_HOME") or pathlib.Path.home() / ".gradle"
            errors = check_libs(coordinates, native, LIBS_LIST.read_text(encoding="utf-8"))
            errors += check_notices(coordinates, pathlib.Path(cache) / "caches/modules-2/files-2.1",
                                    NOTICES.read_text(encoding="utf-8"))
            return report(errors, f"{len(coordinates)} dependências e {len(native)} bibliotecas "
                                  "nativas iguais ao inventário")
        if argv[:1] == ["signature"] and (len(argv) == 2 or len(argv) == 4 and argv[2] == "--sha1"):
            certificates = read_signature(argv[1])
            expected = argv[3] if len(argv) == 4 else None
            return report(check_signature(certificates, expected),
                          f"AAB assinado por {certificates[0][0]}, SHA-1 {certificates[0][1]}")
    except (Unreadable, OSError, zipfile.BadZipFile) as error:
        print(f"ERRO: {error}", file=sys.stderr)
        return 2
    print(__doc__, file=sys.stderr)
    return 2


# --- autoteste ---


def fake_manifest(uses, declares=(), package=PACKAGE):
    out = ["N: android=http://schemas.android.com/apk/res/android (line=1)",
           "  E: manifest (line=1)", f'    A: package="{package}" (Raw: "{package}")']
    for tag, names in (("uses-permission", uses), ("permission", declares)):
        for name in names:
            out += [f"      E: {tag} (line=2)",
                    f'        A: {ANDROID_NS}:name(0x01010003)="{name}" (Raw: "{name}")']
    out.append("      E: application (line=3)")
    out.append(f'        A: {ANDROID_NS}:name(0x01010003)="x.App" (Raw: "x.App")')
    return "\n".join(out)


def self_test():
    failures = []

    def expect(what, condition):
        if not condition:
            failures.append(what)

    def unreadable(what, function, *args):
        try:
            function(*args)
        except Unreadable:
            return
        failures.append(what)

    internet = "android.permission.INTERNET"
    base = [internet, REQUIRED]
    listed = "\n".join(f"uses | {n} | app | motivo" for n in base) + "\ndeclares | p.OWN | core | motivo\n"
    read = lambda uses, declares=("p.OWN",): manifest_permissions(fake_manifest(uses, declares))
    errors = lambda uses, text=listed, declares=("p.OWN",): check_permissions(read(uses, declares), text)

    expect("permissões iguais passam", errors(base) == [])
    expect("permissão nova reprova", any("NOVA" in e for e in errors(base + ["android.permission.CAMERA"])))
    expect("permissão declarada nova reprova", errors(base, declares=("p.OWN", "p.OUTRA")) != [])
    expect("permissão faltando reprova", any("FALTA" in e for e in errors([internet])))
    expect("BILLING é exigida mesmo fora da lista",
           any("tem de existir" in e for e in errors([internet], "uses | %s | a | b\n" % internet, ())))
    location = "android.permission.ACCESS_COARSE_LOCATION"
    expect("localização reprova mesmo listada",
           any("localização" in e for e in errors(base + [location], listed + f"uses | {location} | a | b\n")))
    expect("uses-permission-sdk-23 conta",
           ("uses", "x.Y") in manifest_permissions(
               fake_manifest([internet]) + "\n      E: uses-permission-sdk-23 (line=9)\n"
               f'        A: {ANDROID_NS}:name(0x01010003)="x.Y" (Raw: "x.Y")'))
    unreadable("manifesto vazio", manifest_permissions, "")
    unreadable("manifesto de outro pacote", manifest_permissions, fake_manifest([internet], (), "a.b"))
    unreadable("manifesto sem INTERNET", manifest_permissions, fake_manifest([REQUIRED]))
    unreadable("permissão com nome por referência", manifest_permissions,
               fake_manifest([internet]) + "\n      E: uses-permission (line=9)\n"
               f"        A: {ANDROID_NS}:name(0x01010003)=@0x7f010000")
    unreadable("lista com coluna vazia", check_permissions, read(base), "uses | x |  | b\n")
    unreadable("lista com tipo errado", check_permissions, read(base), "usa | x | a | b\n")

    engine = "io.flutter:flutter_embedding_release:1.0.0-abc"
    deps = resolved_coordinates(f"g:a:1.0\n{engine}\n")
    native = {"libflutter.so"}
    inventory = ("g:a:1.0 | Apache-2.0 | E | a\n"
                 "io.flutter:flutter_embedding_release:* | BSD | auto | -\n"
                 "so:libflutter.so | BSD | auto | -\n")
    expect("inventário igual passa", check_libs(deps, native, inventory) == [])
    expect("hash novo do motor passa",
           check_libs({"g:a:1.0", "io.flutter:flutter_embedding_release:1.0.0-zzz"}, native, inventory) == [])
    expect("dependência nova reprova", check_libs(deps | {"g:b:1"}, native, inventory) != [])
    expect("versão nova reprova", len(check_libs({"g:a:1.1", engine}, native, inventory)) == 2)
    expect("dependência que saiu reprova", check_libs({engine}, native, inventory) != [])
    expect(".so novo reprova", check_libs(deps, native | {"libx.so"}, inventory) != [])
    unreadable("lista de dependências vazia", resolved_coordinates, "")
    unreadable("linha que não é coordenada", resolved_coordinates, f"{engine}\nproject :x\n")

    with tempfile.TemporaryDirectory() as tmp:
        tmp = pathlib.Path(tmp)
        apk = tmp / "a.apk"
        with zipfile.ZipFile(apk, "w") as z:
            z.writestr("lib/arm64-v8a/libflutter.so", "x")
            z.writestr("lib/x86_64/libx.so", "x")
        expect("lê os .so do APK", apk_native_libs(apk) == {"libflutter.so", "libx.so"})
        with zipfile.ZipFile(tmp / "v.apk", "w") as z:
            z.writestr("classes.dex", "x")
        unreadable("APK sem libflutter.so", apk_native_libs, tmp / "v.apk")

        packed = base64.b64encode(gzip.compress(json.dumps([[["X"], "Aviso  do X"]]).encode())).decode()
        dart = f"const String kAndroidAdsNotices =\n    '{packed}';\n"
        folder = tmp / "cache/g/a/1.0/hash"
        folder.mkdir(parents=True)

        def aar(text):
            with zipfile.ZipFile(folder / "a-1.0.aar", "w") as z:
                z.writestr("third_party_licenses.json", json.dumps({"X": {"start": 0, "length": len(text)}}))
                z.writestr("third_party_licenses.txt", text)

        aar("Aviso do X\n")
        expect("aviso mostrado passa", check_notices(deps, tmp / "cache", dart) == [])
        aar("Outro aviso")
        expect("aviso que o app não mostra reprova", check_notices(deps, tmp / "cache", dart) != [])
        unreadable("cache sem AAR", check_notices, deps, tmp / "nada", dart)
        unreadable("g.dart sem avisos", check_notices, deps, tmp / "cache", "")
        with contextlib.redirect_stderr(io.StringIO()):
            expect("APK que não existe sai com 2", run(["libs", str(tmp / "nao.apk"), str(tmp / "n")]) == 2)
            expect("uso errado sai com 2", run(["permissions"]) == 2)

    sha1 = ":".join(["AB"] * 20)
    printed = lambda owner: f"Signer #1:\n\nCertificate #1:\nOwner: {owner}\nIssuer: {owner}\n\t SHA1: {sha1}\n"
    upload = keytool_certificates(printed("CN=Upload Ficticio"))
    debug = keytool_certificates(printed("C=US, O=Android, CN=Android Debug"))
    expect("chave de upload passa", check_signature(upload) == [])
    expect("chave de debug reprova", check_signature(debug) != [])
    expect("SHA-1 esperado passa, sem dois-pontos e minúsculo", check_signature(upload, "ab" * 20) == [])
    expect("outro SHA-1 reprova", check_signature(upload, "cd" * 20) != [])
    unreadable("SHA-1 malformado", check_signature, upload, "abc")
    unreadable("jar sem assinatura", keytool_certificates, "Not a signed jar file\n")
    with tempfile.TemporaryDirectory() as tmp:
        with zipfile.ZipFile(pathlib.Path(tmp) / "a.apk", "w") as z:
            z.writestr("classes.dex", "x")
        unreadable("assinatura só de AAB", read_signature, pathlib.Path(tmp) / "a.apk")

    # as listas versionadas se leem
    rows(PERMISSIONS_LIST.read_text(encoding="utf-8"), 4)
    rows(LIBS_LIST.read_text(encoding="utf-8"), 4)
    for what in failures:
        print(f"FALHA: {what}", file=sys.stderr)
    if not failures:
        print("self-test ok")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(self_test() if sys.argv[1:] == ["--self-test"] else run(sys.argv[1:]))
