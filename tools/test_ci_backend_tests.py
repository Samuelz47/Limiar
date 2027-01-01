import json
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

from ci_backend_tests import case_fingerprint, check_parts, make_filter, sanitized_trx


class CheckPartsTests(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        self.directory = Path(self.scratch.name)
        self.project = "Example.Tests.dll"
        self.manifest = {
            "inventory": {
                self.project: [case_fingerprint(name) for name in ("Example.A.Case", "Example.A.Data", "Example.B.Case")]
            },
            "classes": ["Example.A"],
            "filter": "same",
        }
        self.write_part(1, [
            ("Example.A", "Case", "Example.A.Case", "Example.A.Case"),
            ("Example.A", "Data", "Example.A.Data(seed: 1)", "Example.A.Data"),
            ("Example.A", "Data", "Example.A.Data(seed: 2)", "Example.A.Data"),
        ])
        self.write_part(2, [("Example.B", "Case", "Example.B.Case", "Example.B.Case")])

    def write_part(self, part, rows):
        folder = self.directory / f"test-reports-{part}"
        (folder / "trx").mkdir(parents=True, exist_ok=True)
        coverage = folder / "coverage" / self.project
        coverage.mkdir(parents=True, exist_ok=True)
        (coverage / "coverage.cobertura.xml").write_text("<coverage/>")
        (folder / "inventory.json").write_text(json.dumps(self.manifest | {"part": part}))
        run = ET.Element("TestRun")
        definitions = ET.SubElement(run, "TestDefinitions")
        results = ET.SubElement(run, "Results")
        for index, (cls, method, case, label) in enumerate(rows, 1):
            test = ET.SubElement(definitions, "UnitTest", id=str(index))
            ET.SubElement(test, "TestMethod", className=cls, name=method, codeBase=self.project)
            ET.SubElement(results, "UnitTestResult", testId=str(index), testName=f"{cls}.{method}",
                          outcome="Passed", caseHash=case_fingerprint(case), discoveryHash=case_fingerprint(label))
        ET.ElementTree(run).write(folder / "trx" / f"{self.project}.trx")

    def test_partitions_accept_deferred_theory_rows(self):
        totals, expanded, cases = check_parts(self.directory)
        self.assertEqual(totals, [3, 1])
        self.assertEqual(len(cases), 4)
        self.assertEqual([len(rows) for rows in expanded.values()], [2])

    def test_missing_discovered_test_fails(self):
        self.write_part(1, [("Example.A", "Case", "Example.A.Case", "Example.A.Case")])
        with self.assertRaisesRegex(ValueError, "descoberta ausente"):
            check_parts(self.directory)

    def test_repeated_class_fails_even_if_case_name_changes(self):
        self.write_part(2, [("Example.A", "Other", "Example.A.Other", "Example.A.Other")])
        with self.assertRaisesRegex(ValueError, "Classe repetida"):
            check_parts(self.directory)

    def test_missing_trx_fails(self):
        (self.directory / "test-reports-2" / "trx" / f"{self.project}.trx").unlink()
        with self.assertRaisesRegex(ValueError, "TRX ausente"):
            check_parts(self.directory)

    def test_skipped_part_fails(self):
        (self.directory / "test-reports-2" / "inventory.json").unlink()
        with self.assertRaisesRegex(ValueError, "Parte 2 ausente"):
            check_parts(self.directory)

    def test_empty_trx_fails(self):
        self.write_part(2, [])
        with self.assertRaisesRegex(ValueError, "TRX vazio"):
            check_parts(self.directory)

    def test_missing_coverage_fails(self):
        (self.directory / "test-reports-2" / "coverage" / self.project / "coverage.cobertura.xml").unlink()
        with self.assertRaisesRegex(ValueError, "Cobertura ausente"):
            check_parts(self.directory)

    def test_different_runner_source_path_fails(self):
        report = self.directory / "test-reports-2" / "coverage" / self.project / "coverage.cobertura.xml"
        report.write_text("""<coverage><sources><source>/another-checkout</source></sources>
          <packages><package name="Limiar.Engine"><class filename="src/Limiar.Engine/Sample.cs" />
          </package></packages></coverage>""")
        with self.assertRaisesRegex(ValueError, "difere do checkout"):
            check_parts(self.directory)

    def test_undiscovered_case_fails(self):
        self.write_part(2, [("Example.B", "Other", "Example.B.Other", "Example.B.Other")])
        with self.assertRaisesRegex(ValueError, "fora da descoberta"):
            check_parts(self.directory)

    def test_exact_filters_cover_prefix_and_nested_classes(self):
        methods = {"Example.Foo.Case", "Example.FooBar.Case", "Example.Foo+Inner.Case", "Example.Foo.CaseLong"}
        self.assertEqual(make_filter(methods, {"Example.Foo"}, 1),
                         "FullyQualifiedName=Example.Foo.Case|FullyQualifiedName=Example.Foo.CaseLong")
        self.assertEqual(make_filter(methods, {"Example.Foo"}, 2),
                         "FullyQualifiedName!=Example.Foo.Case&FullyQualifiedName!=Example.Foo.CaseLong")

    def test_case_identity_normalizes_only_the_random_argument(self):
        method = "Limiar.Server.Tests.Hubs.TableHubTests.Invalid_json_is_refused_without_touching_the_table"
        first = f"{method}(payload: {{ commandId = 00112233-4455-6677-8899-aabbccddeeff, amount = 1 }})"
        second = first.replace("00112233-4455-6677-8899-aabbccddeeff", "11112233-4455-6677-8899-aabbccddeeff")
        self.assertEqual(case_fingerprint(first), case_fingerprint(second))
        self.assertNotEqual(case_fingerprint(first), case_fingerprint(second.replace("amount = 1", "amount = 2")))

    def test_public_trx_discards_parameters_and_raw_output(self):
        source = self.directory / "private.trx"
        source.write_text('''<TestRun name="private-machine">
          <TestDefinitions><UnitTest id="1"><TestMethod codeBase="/private/Example.Tests.dll"
              className="Example.A" name="Case"/></UnitTest></TestDefinitions>
          <Results><UnitTestResult testId="1" testName="Example.A.Case(password: private-parameter)"
              outcome="Passed"><Output><StdOut>private-output</StdOut></Output></UnitTestResult></Results>
          <TestSettings><Deployment runDeploymentRoot="run-files"/></TestSettings>
          <Collector uri="datacollector://microsoft/CoverletCodeCoverage/1.0">
            <A href="coverage.cobertura.xml"/>
          </Collector>
        </TestRun>''')
        (self.directory / "run-files" / "In").mkdir(parents=True)
        (self.directory / "run-files" / "In" / "coverage.cobertura.xml").touch()
        coverage = self.directory / "safe-coverage"
        coverage.mkdir()
        sanitized_trx(source, self.directory, coverage, {self.project: set()})
        public = (self.directory / f"{self.project}.trx").read_text()
        self.assertIn("Example.A.Case", public)
        self.assertNotIn("private", public)
        self.assertNotIn("password", public)


if __name__ == "__main__":
    unittest.main()
