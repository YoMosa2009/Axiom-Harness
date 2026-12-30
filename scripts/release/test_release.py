"""python -m unittest discover -s scripts/release"""
import hashlib, http.server, json, sys, tempfile, threading, unittest, urllib.error
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).parent))
sys.path.insert(0, str(Path(__file__).parents[1] / "limac"))
import build_unix, check_tests, dotnet_version, fetch, publish_all

V = "1.19.0"


class DotnetVersionTests(unittest.TestCase):
    def pick(self, *known):
        return dotnet_version.newest([{"Identity": "Microsoft.NETCore.App", "TargetFramework": f"net{v.rsplit('.', 1)[0]}", "LatestRuntimeFrameworkVersion": v} for v in known], "net10.0")

    def test_a_later_dotnet_on_the_build_computer_stays_out_of_the_package(self):
        self.assertEqual("10.0.17", self.pick("11.0.1", "10.0.17", "9.0.30"))

    def test_never_older_than_the_one_that_starts_on_fedora_45(self):
        self.assertEqual("10.0.16", self.pick("11.0.1", "10.0.12"))


class FetchTests(unittest.TestCase):
    def fetch(self, *answers):
        """What a server that gives these answers in turn leaves in the folder, and how often it was asked."""
        class Server(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                code = left.pop(0)
                self.send_response(code)
                self.send_header("Content-Length", "4")
                self.end_headers()
                self.wfile.write(b"file")

            def log_message(self, *_):
                pass

        left = list(answers)
        with tempfile.TemporaryDirectory() as place, http.server.HTTPServer(("127.0.0.1", 0), Server) as server:
            threading.Thread(target=server.serve_forever, daemon=True).start()
            path = Path(place) / "a.tar.gz"
            with mock.patch("builtins.print"):
                try:
                    fetch.fetch(f"http://127.0.0.1:{server.server_port}/a", path, waits=(0, 0))
                except urllib.error.HTTPError as error:
                    self.assertFalse(path.exists())
                    return error.code, len(answers) - len(left)
                finally:
                    server.shutdown()
            return path.read_bytes(), len(answers) - len(left)

    def test_a_busy_server_is_asked_again(self):
        self.assertEqual((b"file", 3), self.fetch(503, 503, 200))

    def test_a_server_that_stays_busy_ends_the_build(self):
        self.assertEqual((503, 3), self.fetch(503, 503, 503, 200))

    def test_a_missing_file_is_not_asked_for_again(self):
        self.assertEqual((404, 1), self.fetch(404, 200))


class PublishTests(unittest.TestCase):
    def setUp(self):
        place = tempfile.TemporaryDirectory()
        self.addCleanup(place.cleanup)
        self.folder = Path(place.name)
        for name in publish_all.required(V):
            (self.folder / name).write_text(name)
        (self.folder / "release-notes.md").write_text("Notes")
        self.calls, self.page, self.spoil = [], [], lambda assets: assets

    def gh(self, *arguments):
        self.calls.append(arguments[:2])
        if arguments[0] == "api":
            return json.dumps(self.page)
        if arguments[1] == "create":
            self.assertIn("--draft", arguments)
            self.page.append({"tag_name": arguments[2], "draft": True, "assets": []})
        elif arguments[1] == "upload":
            paths = [Path(item) for item in arguments[3:arguments.index("--repo")]]
            self.page[-1]["assets"] = self.spoil([{"name": path.name, "size": path.stat().st_size, "state": "uploaded",
                                                   "digest": "sha256:" + hashlib.sha256(path.read_bytes()).hexdigest()} for path in paths])
        elif arguments[1] == "edit":
            self.page[-1]["draft"] = False
        return ""

    def publish(self, *more):
        with mock.patch.object(publish_all, "gh", self.gh), mock.patch.object(sys, "argv", ["x", str(self.folder), V, "abc", *more]), mock.patch("builtins.print"):
            publish_all.main()

    def test_all_systems_go_out_together(self):
        for name in (f"Axiom-v{V}-delta-from-v1.18.0.axdelta", f"Axiom-v{V}-osx-arm64-delta-from-v1.18.0.axdelta"):
            (self.folder / name).write_text(name)
        self.publish()
        self.assertFalse(self.page[0]["draft"])
        self.assertEqual(12, len(self.page[0]["assets"]))

    def test_a_missing_system_stops_everything(self):
        for name in publish_all.required(V):
            with self.subTest(name):
                (self.folder / name).rename(self.folder.parent / (name + ".away"))
                with self.assertRaisesRegex(SystemExit, "Missing: " + name.replace(".", r"\.")):
                    self.publish()
                (self.folder.parent / (name + ".away")).rename(self.folder / name)
        self.assertEqual([], self.calls)

    def test_an_unknown_or_empty_file_stops_everything(self):
        for name, text in (("notes.txt", "x"), (f"Axiom-v{V}-win-x64-delta-from-v1.18.0.axdelta", "x"), ("Axiom-v1.18.0-delta-from-v1.17.0.axdelta", "x"), (f"Yardcat-Setup-v{V}-win-x64.exe", "")):
            with self.subTest(name):
                path = self.folder / name
                old = path.read_text() if path.exists() else None
                path.write_text(text)
                with self.assertRaises(SystemExit):
                    self.publish()
                path.unlink() if old is None else path.write_text(old)
        self.assertEqual([], self.calls)

    def test_a_damaged_or_lost_upload_stays_a_draft(self):
        def damaged(assets):
            assets[0]["digest"] = "sha256:0"
            return assets
        for spoil in (damaged, lambda assets: assets[1:], lambda assets: [{**assets[0], "state": "starter"}, *assets[1:]]):
            self.page, self.spoil = [], spoil
            with self.assertRaisesRegex(SystemExit, "stays a draft"):
                self.publish()
            self.assertTrue(self.page[0]["draft"])

    def test_an_existing_release_or_draft_is_never_touched(self):
        for draft in (True, False):
            self.calls, self.page = [], [{"tag_name": "v" + V, "draft": draft, "assets": []}]
            with self.assertRaisesRegex(SystemExit, "exists already"):
                self.publish()
            self.assertEqual([("api", self.calls[0][1])], self.calls)

    def test_check_only_asks_github_nothing(self):
        self.publish("--check-only")
        self.assertEqual([], self.calls)



class CheckTests(unittest.TestCase):
    def test_only_a_finished_run_without_failures_counts(self):
        good = "   Axiom.Core.Tests  Total: 1565, Errors: 0, Failed: 0, Skipped: 96, Not Run: 0"
        self.assertIsNone(check_tests.problem(good))
        for text in ("", "Starting", good.replace("1565", "0"), good.replace("Failed: 0", "Failed: 2"), good.replace("Errors: 0", "Errors: 1"), "X.Y [FAIL]\n" + good):
            self.assertIsNotNone(check_tests.problem(text), text)


class BuildUnixTests(unittest.TestCase):
    def build(self, environment, previous="1.18.0", published=("linux-x64",)):
        place = tempfile.TemporaryDirectory()
        self.addCleanup(place.cleanup)
        out, self.commands = Path(place.name) / ".out", []

        def run(*command):
            command = [str(part) for part in command]
            self.commands.append(command)
            script, runtime = Path(command[1]).name, next(name for name in publish_all.SYSTEMS if any(name in part for part in command))
            if script == "package.py":
                (out / f"Axiom-v{V}-{runtime}.tar.gz").write_text("package")
                if "--from" in command:
                    (out / f"Axiom-v{V}-{runtime}-delta-from-v{command[command.index('--from') + 1]}.axdelta").write_text("small")
            else:
                folder = out / "release" if script == "make-dmg.sh" else out
                (folder / f"Yardcat-Setup-v{V}-{runtime}.{'dmg' if script == 'make-dmg.sh' else 'run'}").write_text("setup")

        with (mock.patch.object(build_unix, "OUT", out), mock.patch.object(build_unix, "ROOT", Path(place.name)), mock.patch.object(build_unix, "run", run),
              mock.patch.object(build_unix, "fetch_previous", lambda version, runtime, work: bool(version) and runtime in published),
              mock.patch.dict(build_unix.os.environ, {"GATEWAY": "", "GITHUB_APP": "", "REQUIRE_BUILTINS": "", **environment})):
            build_unix.main(V, previous, *publish_all.SYSTEMS[1:])
        return {path.name for path in (out / "release").iterdir()}

    def test_makes_exactly_what_the_publishing_step_wants(self):
        names = self.build({})
        self.assertEqual(publish_all.required(V) | {f"Axiom-v{V}-linux-x64-delta-from-v1.18.0.axdelta"},
                         names | {f"Axiom-v{V}-win-x64-clean.zip", f"Yardcat-Setup-v{V}-win-x64.exe"})
        self.assertTrue(all(publish_all.is_small_update(name, V) for name in names if name.endswith(".axdelta")))

    def test_the_first_release_has_no_small_update(self):
        self.assertEqual(8, len(self.build({}, previous="")))

    def test_a_real_release_needs_the_built_in_values(self):
        with self.assertRaisesRegex(SystemExit, "GITHUB_APP"):
            self.build({"REQUIRE_BUILTINS": "1", "GATEWAY": "https://example.test/v1"})
        self.assertEqual([], self.commands)

    def test_built_in_values_reach_the_package_in_files_only(self):
        self.build({"REQUIRE_BUILTINS": "1", "GATEWAY": "https://example.test/v1", "GITHUB_APP": "abc123abc123"})
        package = next(command for command in self.commands if "package.py" in command[1])
        self.assertIn("--gateway-file", package)
        self.assertIn("--connectors-file", package)
        self.assertNotIn("example.test", " ".join(package))


if __name__ == "__main__":
    unittest.main()
