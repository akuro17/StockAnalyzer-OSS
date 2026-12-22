"""Isolated negative/positive API-spec gate fixtures; stdlib only."""
import importlib.util
from pathlib import Path
import sys
import unittest

if "check_api_spec" not in sys.modules:
    path = Path(__file__).resolve().parents[1] / "tools/check_api_spec.py"
    loader = importlib.util.spec_from_file_location("check_api_spec", path)
    module = importlib.util.module_from_spec(loader)
    sys.modules[loader.name] = module
    loader.loader.exec_module(module)
spec = sys.modules["check_api_spec"]


def doc(version="v4.6.1", history="v4.6.1: Initial", body="Description"):
    f = chr(96) * 3
    return (f"# API\n\n{f}yaml\nid: api_specification_0001\nkind: api\nscope: StockAnalyzer API Specification\n"
            f"definition:\n  items:\n  - subject: Version\n    value: {version}\n"
            f"  - subject: Version History\n    value: '{history}'\n{f}\n\n{body}\n")


def surf(dsl=None, tool=None, section=None, indicator=None):
    return spec.Surface(dsl or {}, (0, 0, 0), "", tool or {}, section or {}, indicator or {})


def tool(fields, writer=(), schema=()):
    return {"sa_example": (fields, (), (frozenset(writer), schema))}


class ApiSpecGateTests(unittest.TestCase):
    def test_unchanged_and_reordered_text_or_newlines(self):
        base = doc(body="Two\nOne")
        latest = doc(body="One\nTwo").replace("\n", "\r\n")
        self.assertEqual("PASS", spec.verdict(base, latest.replace("\r\n", "\n"), [], {}, [])[0])

    def test_wording_requires_patch(self):
        rev = doc("v4.6.2", "v4.6.2: Wording only", "Rephrased")
        self.assertEqual("PATCH", spec.verdict(doc(), rev, [], {}, [])[0])

    def test_widened_enum_and_new_name(self):
        a = spec.argument("string", "No", 'enum: \x60["a"]\x60')
        b = spec.argument("string", "No", 'enum: \x60["b","a"]\x60')
        left = surf(tool=tool({"mode": a}))
        right = surf(dsl={"new_dsl": (1, 1)}, tool=tool({"mode": b}))
        changes = spec.classify(left, right)
        head = doc("v4.7.0", "v4.7.0: \x60new_dsl\x60 \x60sa_example.mode\x60")
        self.assertEqual("MINOR", spec.verdict(doc(), head, *changes)[0])

    def test_breaking_takes_priority_when_total_count_is_unchanged(self):
        left, right = surf(dsl={"old": "scalar"}), surf(dsl={"renamed": "scalar"})
        changes = spec.classify(left, right)
        self.assertEqual(["renamed"], changes[1]["dsl"])
        self.assertIn("dsl/old", changes[0][0])
        self.assertEqual("OWNER_MAJOR_REQUIRED", spec.verdict(doc(), doc("v4.7.0"), *changes)[0])

    def test_same_name_narrowed_input_and_changed_output_type(self):
        a = spec.argument("number", "No", "min: \x600\x60, max: \x60100\x60")
        b = spec.argument("integer", "Yes", "min: \x601\x60, max: \x60100\x60")
        left = surf(tool=tool({"amount": a}, [("String", '"value"')]))
        right = surf(tool=tool({"amount": b}, [("Number", '"value"')]))
        breaking, _, _ = spec.classify(left, right)
        self.assertEqual(3, len(breaking))
        self.assertIn("incompatible output JSON type", breaking[-1])

    def test_new_utf8_cap(self):
        p = spec.argument("string", "Yes", "not empty")
        q = spec.argument("string", "Yes", "not empty; at most 65,536 UTF-8 bytes")
        left, right = surf(tool=tool({"body": p})), surf(tool=tool({"body": q}))
        self.assertEqual(["tools/sa_example/body: new utf8Max restriction 65536"], spec.classify(left, right)[0])

    def test_baseline_substitution_rejected_before_any_git_access(self):
        with self.assertRaisesRegex(spec.CheckError, "pinned"):
            spec.run(None, spec.MID, "0" * 40)

    def test_missing_version_and_misordered_history(self):
        for revision, pattern in [
            (doc(), "required version"),
            (doc("v4.7.0", ""), "must lead"),
            (doc("v4.7.0", "v4.6.1: old | v4.7.0: \x60new_dsl\x60"), "must lead"),
        ]:
            with self.subTest(pattern=pattern), self.assertRaisesRegex(spec.CheckError, pattern):
                spec.verdict(doc(), revision, [], {"dsl":["new_dsl"]}, [])

    def test_leading_history_must_name_every_dsl(self):
        with self.assertRaisesRegex(spec.CheckError, "missing public additions: second"):
            spec.verdict(doc(), doc("v4.7.0", "v4.7.0: \x60first\x60"), [],
                         {"dsl": ["first", "second"]}, [])

    def test_unrecognized_contract_is_not_automatically_minor(self):
        self.assertEqual("UNVERIFIED_CONTRACT", spec.verdict(doc(), doc(), [], {}, ["opaque"])[0])
        with self.assertRaisesRegex(spec.CheckError, "unsupported required syntax"):
            spec.argument("string", "???", "-")

    def test_schema_order_and_descriptions_are_not_contracts(self):
        a = 'ToolSchema.Object().String("a", "English").Integer("b", "Second", minimum: 0).Build()'
        b = 'ToolSchema.Object()\n.Integer("b", "zweite", minimum:0).String("a","Deutsch").Build()'
        self.assertEqual(spec.schema_shape(a), spec.schema_shape(b))
        self.assertNotEqual(spec.schema_shape(a), spec.schema_shape(b.replace('minimum:0','minimum:1')))

    def test_argument_order_enum_order_and_description_not_contracts(self):
        header = '# \x60sa_example\x60\n\n## Arguments (\x60inputSchema\x60)\n'
        a = '| \x60mode\x60 | \x60string\x60 | No | enum: \x60["left","right"]\x60 | Description |\n'
        b = '| \x60offset\x60 | \x60integer\x60 | No | min: \x600\x60 | English |\n'
        self.assertEqual(spec.tool_doc(header + a + b, "sa_example"),
                         spec.tool_doc(header + b.replace("English", "Deutsch") +
                                       a.replace('"left","right"', '"right","left"'), "sa_example"))


    def test_same_dsl_arity_containment_and_unresolved_control(self):
        base = surf(dsl={"old": (2, "3", False, "scalar")})
        wide = surf(dsl={"old": (1, "4", False, "scalar")})
        small = surf(dsl={"old": (2, "2", False, "scalar")})
        shifted = surf(dsl={"old": (3, "5", False, "scalar")})
        opaque = surf(dsl={"old": (1, "CalculatorLimits.Default.MaxFunctionArguments", False, "scalar")})
        head = doc("v4.7.0", "v4.7.0: \x60old\x60")
        for other, outcome in (
            (wide, "MINOR"), (small, "OWNER_MAJOR_REQUIRED"),
            (shifted, "OWNER_MAJOR_REQUIRED"), (opaque, "UNVERIFIED_CONTRACT"),
        ):
            with self.subTest(outcome=outcome):
                self.assertEqual(outcome, spec.verdict(doc(), head, *spec.classify(base, other))[0])

    def test_optional_addition_requires_matching_resolved_runtime_input(self):
        p = spec.argument("string", "No", "-")
        base = 'ToolSchema.Object().String("current", "existing").Build()'
        shape = lambda s, constants=None: (("Input", spec.schema_shape(s, constants)),)
        left = surf(tool=tool({"current": p}, schema=shape(base)))
        full = base.replace(".Build()", '.String(Key, "new", required:false).Build()')
        docs = {"current": p, "next": p}
        matching = surf(tool=tool(docs, schema=shape(full, {"Key": "next"})))
        head = doc("v4.7.0", "v4.7.0: \x60sa_example.next\x60")
        self.assertEqual("MINOR", spec.verdict(doc(), head, *spec.classify(left, matching))[0])
        for invalid in (
            shape(base), shape(full), shape(full.replace(".String(Key", ".Integer(Key"), {"Key": "next"}),
            shape(full.replace("required:false","required:true"), {"Key": "next"}), shape("UnknownHelper()"),
        ):
            with self.subTest(schema=invalid):
                right = surf(tool=tool(docs, schema=invalid))
                self.assertEqual("UNVERIFIED_CONTRACT", spec.verdict(doc(), head, *spec.classify(left, right))[0])

    def test_no_public_change_still_validates_current_history(self):
        base = doc()
        self.assertEqual(("PASS", []), spec.verdict(base, base, [], {}, []))
        previous = doc(history="v4.6.1: Initial | v4.6.0: Prior")
        with self.assertRaisesRegex(spec.CheckError, "version history changed"):
            spec.verdict(previous, base, [], {}, [])
        missing = base.replace("  - subject: Version History\n    value: 'v4.6.1: Initial'\n", "")
        for invalid in (missing, doc(history=""), doc(history="v4.6.1:"), doc(history="v4.6.0: Prior")):
            with self.subTest(history=invalid), self.assertRaises(spec.CheckError):
                spec.verdict(base, invalid, [], {}, [])

    def test_enum_uses_json_wire_type_and_value_identity(self):
        old = spec.argument("number or string", "No", 'enum: \x60[1,"1",true,"True",null,"None"]\x60')
        only_string = spec.argument("number or string", "No", 'enum: \x60["1","True","None"]\x60')
        reordered = spec.argument("number or string", "No", 'enum: \x60["None", "True", null, true, "1", 1.0]\x60')
        self.assertEqual(6, len(old.enums))
        self.assertEqual(old.enums, reordered.enums)
        left = surf(tool=tool({"kind": old}))
        right = surf(tool=tool({"kind": only_string}))
        self.assertEqual(["tools/sa_example/kind: enum narrowed"], spec.classify(left, right)[0])
        narrow = spec.argument("number or string", "No", 'enum: \x60["1"]\x60')
        two = spec.argument("number or string", "No", 'enum: \x60[1,"1"]\x60')
        self.assertEqual(["tools/sa_example/kind: enum narrowed"],
                         spec.classify(surf(tool=tool({"kind": two})), surf(tool=tool({"kind": narrow})))[0])


if __name__ == "__main__":
    unittest.main(verbosity=2)
