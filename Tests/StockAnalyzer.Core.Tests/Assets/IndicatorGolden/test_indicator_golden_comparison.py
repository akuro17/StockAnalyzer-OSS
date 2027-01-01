"""Small JSON/CLI characterization for the golden generator without the numerical workload."""
import contextlib
import hashlib
import importlib.util
import io
import json
import shutil
import sys
import tempfile
from pathlib import Path

FIXTURE_PASS = "indicator golden comparison fixtures: OK"


def require(condition, detail):
    # Python removes assert statements when PYTHONOPTIMIZE is set. Fixture checks must always run.
    if not condition:
        raise AssertionError(detail)

def run_fixtures(root):
    # Import a real copy so even the legacy no-argument mode's default location is owned by this test.
    generator_source = Path(__file__).with_name("compute_indicator_golden.py")
    generator_path = root / generator_source.name
    shutil.copyfile(generator_source, generator_path)
    spec = importlib.util.spec_from_file_location("golden_fixture_module", generator_path)
    generator = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(generator)

    # Explicit normalized bytes are the oracle: never run the replacement twice for CR CR LF.
    for raw, normalized in (
        (b"", b""), (b"a\r\nb\r\n", b"a\nb\n"), (b"a\nb\n", b"a\nb\n"),
        (b"a\rb\r", b"a\rb\r"),
        (b"\xef\xbb\xbf\x00\r\r\n\t \r\xff", b"\xef\xbb\xbf\x00\r\n\t \r\xff"),
    ):
        require(generator.normalized_script_sha256(raw) == hashlib.sha256(normalized).hexdigest(),
                f"incorrect generator normalization: {raw.hex()}")

    def check_values(expected, actual, path=None, kinds=None):
        result = generator.first_difference(
            generator.parse_reference(expected.encode("utf-8")),
            generator.parse_reference(actual.encode("utf-8")),
        )
        if path is None:
            require(result is None, result)
        else:
            require(result["path"] == path, result)
            if kinds is not None:
                require((result["expected"]["kind"], result["actual"]["kind"]) == kinds, result)

    # Verify that a Japanese string compares exactly in literal and escaped JSON forms.
    check_values('{"z":1,"a":"\u682a\u4fa1"}', '{\r\n"a":"\\u682a\\u4fa1","z":1.0e0}')
    check_values('{"n":1234567890123456789012345678901234567890123456789012345678901234567890}',
                 '{"n":1234567890123456789012345678901234567890123456789012345678901234567890.0}')
    check_values('{"n":1234567890123456789012345678901234567890123456789012345678901234567890}',
                 '{"n":1234567890123456789012345678901234567890123456789012345678901234567891}', '$["n"]')
    check_values('{"value":"1.00"}', '{"value":"1.0"}', '$["value"]', ("string", "string"))
    check_values('{"a":null}', '{}', '$["a"]', ("null", "missing"))
    check_values('{}', '{"a":null}', '$["a"]', ("missing", "null"))
    check_values('{"cases":["a","b"]}', '{"cases":["b","a"]}', '$["cases"][0]')
    check_values('{"outputs":[null,0]}', '{"outputs":[0,null]}', '$["outputs"][0]', ("null", "number"))
    check_values('{"x":[]}', '{"x":[0]}', '$["x"][0]', ("missing", "number"))
    check_values('{"x":true}', '{"x":1}', '$["x"]', ("boolean", "number"))
    check_values('{"x":false}', '{"x":0}', '$["x"]', ("boolean", "number"))
    check_values('{"x":"1"}', '{"x":1}', '$["x"]', ("string", "number"))
    check_values('{"z":0,"a":0}', '{"z":1,"a":1}', '$["a"]')

    calls = []
    dataset = {2: {"o": [generator.Decimal("2.5"), generator.Decimal("3.0")]}}
    case = {"row": "fixture", "parameters": [], "defaultParameters": ["2"], "outputs": [[None, "1.00"]]}
    def fixture_build():
        calls.append("build")
        return dataset, [case], []

    generator.build = fixture_build
    document = generator.build_document()
    require(type(document["caseVersion"]) is int and document["caseVersion"] == 1, "caseVersion must be integer 1")
    require(document["scriptSha256"] == generator.normalized_script_sha256(generator_path.read_bytes()), "scriptSha256")
    calls.clear()

    def invoke(args):
        stdout = io.StringIO()
        stderr = io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            try:
                status = generator.main(args)
            except SystemExit as error:
                status = error.code
        return status, stdout.getvalue(), stderr.getvalue()

    def fingerprint(path):
        stat = path.stat()
        return hashlib.sha256(path.read_bytes()).hexdigest(), stat.st_size, stat.st_mtime_ns

    def check_cli(reference, expected_status, outcome):
        before = fingerprint(reference) if reference.exists() and reference.is_file() else None
        default_before = fingerprint(generator.GOLDEN_PATH) if generator.GOLDEN_PATH.is_file() else None
        counts = len(calls)
        status, output, errors = invoke(["--check", str(reference)])
        require(status == expected_status and not errors, (status, output, errors))
        diagnostic = json.loads(output)
        require(diagnostic["outcome"] == outcome, diagnostic)
        require(diagnostic["pythonExecutable"] == sys.executable and diagnostic["pythonVersion"] and diagnostic["platform"], "diagnostic[\"pythonExecutable\"] == sys.executable and diagnostic[\"pythonVersion\"] and diagnostic[\"platform\"]")
        require(diagnostic["generatorSha256"] == fingerprint(generator_path)[0], "diagnostic[\"generatorSha256\"] == fingerprint(generator_path)[0]")
        require(diagnostic["referenceSha256"] == (before[0] if before else None), "diagnostic[\"referenceSha256\"] == (before[0] if before else None)")
        require((fingerprint(reference) if before else None) == before, "(fingerprint(reference) if before else None) == before")
        require(len(calls) - counts == (0 if expected_status == 2 else 1), "len(calls) - counts == (0 if expected_status == 2 else 1)")
        require((fingerprint(generator.GOLDEN_PATH) if generator.GOLDEN_PATH.is_file() else None) == default_before, "(fingerprint(generator.GOLDEN_PATH) if generator.GOLDEN_PATH.is_file() else None) == default_before")
        return diagnostic

    reference = root / "reference.json"
    reference.write_text(json.dumps(document, sort_keys=True), encoding="utf-8")
    match = check_cli(reference, 0, "MATCH")
    require(match["difference"] is None and match["cases"] == 1 and match["datasets"] == 1, "match[\"difference\"] is None and match[\"cases\"] == 1 and match[\"datasets\"] == 1")
    reference.write_text(json.dumps(document).replace('"1.00"', '"1.0"'), encoding="utf-8")
    mismatch = check_cli(reference, 1, "MISMATCH")
    require(mismatch["difference"]["path"] == '$["cases"][0]["outputs"][0][1]', "mismatch[\"difference\"][\"path\"] == '$[\"cases\"][0][\"outputs\"][0][1]'")
    for raw in (
        b'{"a":1,"a":2}', b'{"a":{"a":1,"a":2}}', b'{"broken":',
        b'{"n":NaN}', b'{"n":Infinity}', b'{"n":-Infinity}', b"", b'"\xff"',
    ):
        reference.write_bytes(raw)
        require(check_cli(reference, 2, "CHECK_ERROR")["error"], "check_cli(reference, 2, \"CHECK_ERROR\")[\"error\"]")
    require(check_cli(root / "absent.json", 2, "CHECK_ERROR")["error"], "check_cli(root / \"absent.json\", 2, \"CHECK_ERROR\")[\"error\"]")
    require(check_cli(root, 2, "CHECK_ERROR")["error"], "check_cli(root, 2, \"CHECK_ERROR\")[\"error\"]")

    output_path = root / "subdir" / "generated.json"
    report_path = root / "report.md"
    for conflicting in (("--output", output_path), ("--report", report_path)):
        count = len(calls)
        status, stdout, stderr = invoke(["--check", str(reference), conflicting[0], str(conflicting[1])])
        require(status == 2 and not stdout and len(calls) == count, (status, stdout, stderr))
        require(json.loads(stderr.splitlines()[-1])["outcome"] == "CHECK_ERROR", "json.loads(stderr.splitlines()[-1])[\"outcome\"] == \"CHECK_ERROR\"")
        require(not output_path.exists() and not report_path.exists() and not generator.GOLDEN_PATH.exists(), "not output_path.exists() and not report_path.exists() and not generator.GOLDEN_PATH.exists()")

    status, _, stderr = invoke(["--output", str(output_path), "--report", str(report_path)])
    require(status == 0 and not stderr and not generator.GOLDEN_PATH.exists(), "status == 0 and not stderr and not generator.GOLDEN_PATH.exists()")
    require(generator.first_difference(generator.parse_reference(output_path.read_bytes()), document) is None, "generator.first_difference(generator.parse_reference(output_path.read_bytes()), document) is None")
    require(report_path.read_text(encoding="utf-8").startswith("# Indicator golden reference"), "report_path.read_text(encoding=\"utf-8\").startswith(\"# Indicator golden reference\")")
    legacy_status, _, stderr = invoke([])
    require(legacy_status == 0 and not stderr and generator.GOLDEN_PATH.parent == root, "legacy_status == 0 and not stderr and generator.GOLDEN_PATH.parent == root")
    require(output_path.read_bytes() == generator.GOLDEN_PATH.read_bytes(), "output_path.read_bytes() == generator.GOLDEN_PATH.read_bytes()")
    require(check_cli(output_path, 0, "MATCH")["difference"] is None, "check_cli(output_path, 0, \"MATCH\")[\"difference\"] is None")


def main():
    with tempfile.TemporaryDirectory(prefix="indicator-golden-fixture-") as directory:
        run_fixtures(Path(directory))
    print(f"{FIXTURE_PASS}; optimize={sys.flags.optimize}")


if __name__ == "__main__":
    main()
