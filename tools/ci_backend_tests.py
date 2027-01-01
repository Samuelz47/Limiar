#!/usr/bin/env python3
"""Divide a suíte VSTest por classe e confere os artefatos das duas partes."""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import uuid
import xml.etree.ElementTree as ET

from check_coverage import DEFAULT_ENGINE_ROOT, ENGINE_PACKAGE, resolve_filename

PARTS = (1, 2)
IDENTIFIER = re.compile(r"[\w.+'\x60-]+")
CASE_HASH = re.compile(r"[0-9a-f]{64}")
RUN_HEADER = re.compile(r"Test run for (.+\.dll) \(.*\)")
GUID = r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}"
RANDOM_ARGUMENTS = {
    "Limiar.Server.Tests.Tables.TableActorApiTests.Commands_owned_by_the_table_cannot_be_submitted_from_outside": "HandId",
    "Limiar.Server.Tests.Hubs.TableHubTests.Invalid_json_is_refused_without_touching_the_table": "commandId",
}
TRX_NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def fingerprint(value):
    return hashlib.sha256(value.encode()).hexdigest()


def case_fingerprint(name):
    for method, argument in RANDOM_ARGUMENTS.items():
        if name.startswith(method + "("):
            name = re.sub(rf"({argument} = ){GUID}", r"\1<guid>", name)
    return fingerprint(name)


def identifier(value):
    require(IDENTIFIER.fullmatch(value), "Identificador VSTest inesperado")
    return value


def project_name(value):
    identifier(value)
    require(value.endswith(".dll") and value[:-4] not in {"", ".", ".."}, "Projeto TRX inválido")
    return value


def provenance():
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    return {"commit": commit, "run_id": os.environ.get("GITHUB_RUN_ID", "local")}


def discovery_hash(display, case_id, discovered):
    if case_id not in discovered:
        for i in range(len(display) - 1, -1, -1):
            if display[i] == "(":
                prefix = case_fingerprint(display[:i])
                if prefix in discovered:
                    return prefix
    return case_id


def vstest_output(*args):
    result = subprocess.run(["dotnet", *args], text=True, capture_output=True,
                            env={**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en-US"})
    require(result.returncode == 0, "Falha na descoberta do VSTest")
    return result.stdout


def discover(scratch):
    assemblies = {}
    current = None
    for line in vstest_output("test", "--no-build", "-c", "Release", "--list-tests", "-m:1").splitlines():
        match = RUN_HEADER.fullmatch(line)
        if match:
            current = Path(match[1])
            require(current not in assemblies, "Assembly repetido na descoberta")
            assemblies[current] = []
        elif line.startswith("    ") and current is not None:
            assemblies[current].append(case_fingerprint(line.strip()))
    require(assemblies, "Nenhum assembly na descoberta")

    inventory, methods = {}, set()
    for assembly, names in assemblies.items():
        project = project_name(assembly.name)
        require(names and project not in inventory, f"Descoberta vazia ou ambígua: {project}")
        inventory[project] = sorted(names)
        fqn_file = scratch / project
        vstest_output("vstest", str(assembly), "/ListFullyQualifiedTests", f"/ListTestsTargetPath:{fqn_file}")
        found = fqn_file.read_text(encoding="utf-8-sig").splitlines()
        require(found, f"Sem métodos descobertos: {project}")
        methods.update(identifier(method) for method in found)
    return inventory, methods


def choose_classes(methods, weights):
    by_class = Counter(method.rsplit(".", 1)[0] for method in methods)
    selected = set()
    # Equilibra separadamente a coleção serial e o restante. Os pesos só alteram a distribuição.
    for postgres in (True, False):
        scores = {
            name: weights.get(name, {}).get("seconds", max(1, count / 5))
            for name, count in by_class.items()
            if weights.get(name, {}).get("postgres", False) == postgres
        }
        totals = [0.0, 0.0]
        for name, seconds in sorted(scores.items(), key=lambda pair: (-pair[1], pair[0])):
            part = min(range(2), key=totals.__getitem__)
            totals[part] += seconds
            if part == 0:
                selected.add(name)
    return selected


def make_filter(methods, classes, part):
    selected = sorted(method for method in methods if method.rsplit(".", 1)[0] in classes)
    require(selected, "A parte de inclusão está vazia")
    # VSTest não aceita negação de grupo. De Morgan dá o complemento exato.
    separator, operator = ("|", "=") if part == 1 else ("&", "!=")
    return separator.join(f"FullyQualifiedName{operator}{method}" for method in selected)


def duration(raw):
    return sum(float(value) * factor for value, factor in zip(raw.split(":"), (3600, 60, 1), strict=True))


def sanitized_trx(source, destination, coverage, names):
    tree = ET.parse(source)
    definitions = {test.attrib["id"]: test.find("{*}TestMethod") for test in tree.findall(".//{*}UnitTest")}
    results = tree.findall(".//{*}UnitTestResult")
    if not results:
        return

    root = ET.Element("TestRun", {"xmlns": TRX_NS, "id": str(uuid.uuid4())})
    safe_results = ET.SubElement(root, "Results")
    safe_definitions = ET.SubElement(root, "TestDefinitions")
    projects = set()
    used = {}
    for result in results:
        test_id = result.attrib["testId"]
        method = definitions[test_id].attrib
        project = project_name(Path(method["codeBase"]).name)
        projects.add(project)
        cls, name = identifier(method["className"]), identifier(method["name"])
        fqn = f"{cls}.{name}"
        display = result.attrib["testName"]
        case_id = case_fingerprint(display)
        entry = discovery_hash(display, case_id, names[project])
        if test_id not in used:
            used[test_id] = str(uuid.uuid4())
            test = ET.SubElement(safe_definitions, "UnitTest", id=used[test_id], name=fqn, storage=project)
            ET.SubElement(test, "TestMethod", className=cls, name=name, codeBase=project)
        # Exclui parâmetros, mensagens, stdout, nomes de máquina e caminhos do TRX público.
        ET.SubElement(safe_results, "UnitTestResult", testId=used[test_id], testName=fqn,
                      duration=result.get("duration", "00:00:00"), outcome=result.attrib["outcome"],
                      caseHash=case_id, discoveryHash=entry)
    require(len(projects) == 1, "TRX com mais de um assembly")
    project = projects.pop()

    deployment = tree.find(".//{*}Deployment")
    require(deployment is not None, f"Raiz de anexos ausente no TRX: {project}")
    attachment_root = source.parent / deployment.attrib["runDeploymentRoot"] / "In"
    reports = [
        (attachment_root / attachment.attrib["href"]).resolve()
        for collector in tree.findall(".//{*}Collector")
        if collector.get("uri", "").lower() == "datacollector://microsoft/coverletcodecoverage/1.0"
        for attachment in collector.findall(".//{*}A")
    ]
    require(len(reports) == 1 and reports[0].is_relative_to(source.parent.resolve())
            and reports[0].is_file(), f"Relatório Cobertura ausente ou ambíguo: {project}")
    public_trx = destination / f"{project}.trx"
    require(not public_trx.exists(), f"TRX repetido: {project}")
    ET.ElementTree(root).write(public_trx, encoding="utf-8", xml_declaration=True)
    target = coverage / project / "coverage.cobertura.xml"
    target.parent.mkdir()
    shutil.copyfile(reports[0], target)


def run_part(part, output):
    output.mkdir(parents=True)
    trx, coverage = output / "trx", output / "coverage"
    trx.mkdir()
    coverage.mkdir()
    weights = json.loads(Path(__file__).with_name("ci_backend_test_weights.json").read_text())
    with tempfile.TemporaryDirectory() as directory:
        scratch = Path(directory)
        inventory, methods = discover(scratch)
        classes = choose_classes(methods, weights)
        settings = ET.Element("RunSettings")
        config = ET.SubElement(settings, "RunConfiguration")
        ET.SubElement(config, "TestCaseFilter").text = make_filter(methods, classes, part)
        settings_path = scratch / "part.runsettings"
        ET.ElementTree(settings).write(settings_path, encoding="utf-8")
        rc = subprocess.run([
            "dotnet", "test", "--no-build", "-c", "Release", "--settings", str(settings_path),
            "--logger", "trx", "--collect:XPlat Code Coverage", "--results-directory", str(scratch / "results"),
        ]).returncode
        names = {project: set(entries) for project, entries in inventory.items()}
        for source in sorted((scratch / "results").glob("*.trx")):
            sanitized_trx(source, trx, coverage, names)
    manifest = {**provenance(), "part": part, "inventory": inventory, "classes": sorted(classes),
                "filter": fingerprint(make_filter(methods, classes, 1))}
    (output / "inventory.json").write_text(json.dumps(manifest, sort_keys=True))
    return rc


def trx_cases(file, *, strict=False):
    root = ET.parse(file)
    methods = {test.attrib["id"]: test.find("{*}TestMethod").attrib
               for test in root.findall(".//{*}UnitTest")}
    for result in root.findall(".//{*}UnitTestResult"):
        data = result.attrib
        method = methods[data["testId"]]
        display = data["testName"]
        project = method["codeBase"]
        case_id = data.get("caseHash")
        entry = data.get("discoveryHash")
        if strict:
            project_name(project)
            identifier(method["className"])
            identifier(method["name"])
            require(case_id and CASE_HASH.fullmatch(case_id), "caseHash inválido")
            require(entry and CASE_HASH.fullmatch(entry), "discoveryHash inválido")
        yield {
            "project": Path(project).name,
            "class": method["className"],
            "method": method["name"],
            "case": case_id or case_fingerprint(display),
            "entry": entry,
            "outcome": data["outcome"],
            "seconds": duration(data.get("duration", "00:00:00")),
        }


def inventory_counter(inventory):
    return Counter((assembly, entry) for assembly, entries in inventory.items() for entry in entries)


def check_report(path):
    require(path.is_file(), f"Cobertura ausente: {path}")
    root = ET.parse(path).getroot()
    require(root.tag == "coverage", f"Relatório Cobertura inválido: {path}")
    sources = [item.text.strip() for item in root.iter("source") if item.text and item.text.strip()]
    for package in root.iter("package"):
        if package.get("name") == ENGINE_PACKAGE:
            for cls in package.iter("class"):
                filename = Path(resolve_filename(cls.attrib["filename"], sources)).resolve()
                require(filename.is_relative_to(DEFAULT_ENGINE_ROOT),
                        "O caminho do Engine no relatório difere do checkout da conferência")


def check_parts(directory):
    expected = None
    context = provenance()
    reports_checked = set()
    classes = set()
    counts = Counter()
    owners = {}
    expanded = defaultdict(list)
    cases = []
    totals = []
    found = {path.name for path in directory.glob("test-reports-*")}
    require(found <= {f"test-reports-{part}" for part in PARTS}, "Artefato de parte inesperado")
    for part in PARTS:
        folder = directory / f"test-reports-{part}"
        require((folder / "inventory.json").is_file(), f"Parte {part} ausente")
        manifest = json.loads((folder / "inventory.json").read_text())
        require(manifest.pop("part") == part, f"Identificador incorreto na parte {part}")
        require(all(manifest.get(key) == value for key, value in context.items()),
                f"Commit ou rodada incorretos na parte {part}")
        if expected is None:
            expected = manifest
            discovered = inventory_counter(manifest["inventory"])
        require(manifest == expected, "Descobertas ou filtros diferentes entre runners")
        part_classes = set()
        part_count = 0
        for report in sorted((folder / "trx").glob("*.trx")):
            entries = list(trx_cases(report, strict=True))
            project = project_name(report.stem)
            require(entries and all(case["project"] == project for case in entries), f"TRX vazio ou inválido: {report.name}")
            coverage_report = folder / "coverage" / project / "coverage.cobertura.xml"
            check_report(coverage_report)
            reports_checked.add(coverage_report)
            for case in entries:
                cls = case["class"]
                require(case["outcome"] == "Passed",
                        f"Teste com resultado {case['outcome']}: {cls}.{case['method']}")
                require(cls not in classes, f"Classe repetida entre partes: {cls}")
                require((cls in manifest["classes"]) == (part == 1), f"Classe na parte errada: {cls}")
                part_classes.add(cls)
                key = (project, case["entry"])
                require(key in discovered, f"Resultado fora da descoberta: {cls}.{case['method']}")
                require(owners.setdefault(key, part) == part, "Entrada descoberta repetida entre partes")
                if case["entry"] == case["case"]:
                    counts[key] += 1
                else:
                    expanded[key].append(case)
            cases.extend(entries)
            part_count += len(entries)
        require(part_count, f"TRX ausente ou parte {part} vazia")
        classes.update(part_classes)
        totals.append(part_count)
    require(set(directory.rglob("coverage.cobertura*.xml")) == reports_checked,
            "Conjunto de relatórios de cobertura incorreto")
    for key, expected_count in discovered.items():
        if key in expanded:
            require(expected_count == 1 and counts[key] == 0, "Entrada de teoria ambígua")
        else:
            require(counts[key] == expected_count, "Entrada descoberta ausente ou repetida")
    return totals, expanded, cases


def summary_text(value):
    return value.replace("\r", " ").replace("\n", " ").replace("`", "&#96;").replace("|", "&#124;")


def write_summary(output, totals, expanded, cases):
    lines = [
        "### Inventário do CI do servidor", "",
        f"Parte 1: {totals[0]} · Parte 2: {totals[1]} · Total: {sum(totals)}",
        f"Pulados: {sum(case['outcome'] in {'NotExecuted', 'Skipped'} for case in cases)}", "",
        "Teorias expandidas na execução", "",
    ]
    lines.extend(f"- `{summary_text(group[0]['class'])}.{summary_text(group[0]['method'])}`: {len(group)} casos"
                 for group in sorted(expanded.values(), key=lambda group: (group[0]["class"], group[0]["method"])))
    lines.extend(["", "### 20 casos mais lentos", "", "| Método | Caso | Segundos |", "|---|---|---:|"])
    lines.extend(f"| `{summary_text(case['class'])}.{summary_text(case['method'])}` | `{summary_text(case['case'][:12])}` | {case['seconds']:.2f} |"
                 for case in sorted(cases, key=lambda case: case["seconds"], reverse=True)[:20])
    output.write_text("\n".join(lines) + "\n")


def comparison(directory):
    return Counter((case["project"], case["class"], case["method"], case["case"],
                    case["outcome"] in {"NotExecuted", "Skipped"})
                   for file in directory.rglob("*.trx") for case in trx_cases(file))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    run = commands.add_parser("run")
    run.add_argument("part", type=int, choices=PARTS)
    run.add_argument("output", type=Path)
    check = commands.add_parser("check")
    check.add_argument("directory", type=Path)
    check.add_argument("summary", type=Path)
    compare = commands.add_parser("compare")
    compare.add_argument("before", type=Path)
    compare.add_argument("after", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "run":
            return run_part(args.part, args.output)
        if args.command == "check":
            write_summary(args.summary, *check_parts(args.directory))
        else:
            before, after = comparison(args.before), comparison(args.after)
            require(before and after, "TRX ausente na comparação")
            for label, difference in (("ausente", before - after), ("extra", after - before)):
                for (project, cls, method, case_id, skipped), count in sorted(difference.items()):
                    print(f"{label}: {project} {cls}.{method} {case_id[:12]} pulado={skipped} × {count}")
            print(f"Antes: {before.total()} · Depois: {after.total()}")
            require(before == after, "Os inventários de casos ou pulados diferem")
    except (ValueError, KeyError, OSError, ET.ParseError) as error:
        parser.exit(1, f"CI: {error}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
