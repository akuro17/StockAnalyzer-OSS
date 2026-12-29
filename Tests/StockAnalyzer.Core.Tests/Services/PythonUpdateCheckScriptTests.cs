using System;
using System.Diagnostics;
using System.IO;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services
{
    /// <summary>
    /// Runs <see cref="PythonService.UpdateCheckScript"/> in the embedded interpreter with the installed version and the PyPI answer replaced
    /// by fixed values, so the range rule is checked offline. Without the embedded interpreter the tests are reported as skipped.
    /// </summary>
    [Collection("ChildProcess")]
    [Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
    public class PythonUpdateCheckScriptTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;
        public PythonUpdateCheckScriptTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

        private const string UpdateAvailable = "UPDATE_AVAILABLE";
        private const string NoUpdate = "NO_UPDATE";

        // 2.3.5 is yanked (all files), 3.1.0rc1 and 2.4.0rc1 are pre-releases, 3.1.0 is the global latest.
        private const string PypiAnswer =
            "{'info': {'version': '3.1.0'}, 'releases': {" +
            "'2.2.0': [{}], '2.3.3': [{}], '2.3.4': [{}], '2.3.5': [{'yanked': True}], '2.4.0rc1': [{}], " +
            "'3.0.0': [{}], '3.1.0rc1': [{}], '3.1.0': [{}], '1.0': [{}], '1.0.0': [{}], '0.9.0': []}}";

        [EmbeddedPythonTheory]
        [InlineData("2.3.3", "2.3.3", 3, UpdateAvailable)]
        // REV-03 reproduction: the global latest (3.1.0) is newer, but nothing newer exists inside the range.
        [InlineData("2.3.4", "2.3.3", 3, NoUpdate)]
        // Installed above the range (user updated to 3.x): never a downgrade.
        [InlineData("3.0.0", "2.3.3", 3, NoUpdate)]
        // Installed below the pin: update to the latest inside the range.
        [InlineData("2.2.0", "2.3.3", 3, UpdateAvailable)]
        // Trailing zeros are not a difference.
        [InlineData("1.0", "1.0", 2, NoUpdate)]
        public void InsideRange_ComparesWithTheLatestReleaseOfTheRange(string installed, string pin, int upperMajor, string expected)
        {
            Assert.Equal(expected, RunScript(installed, pin, upperMajor));
        }

        // N-04 A: without a pin the comparison is the global latest, as before.
        [EmbeddedPythonFact]
        public void WithoutRange_ComparesWithTheGlobalLatest()
        {
            Assert.Equal(UpdateAvailable, RunScript("2.3.4", pin: null, upperMajor: null));
        }

        private const int Limit = 5 * 1024 * 1024;
        private const string AnswerBytes = "json.dumps(_answer).encode()";

        [EmbeddedPythonTheory]
        [InlineData(-1, "None", UpdateAvailable)]
        [InlineData(0, "'0005242880'", UpdateAvailable)]
        [InlineData(0, "'0' * 5000 + '5242880'", UpdateAvailable)]
        [InlineData(0, "'malformed'", UpdateAvailable)]
        [InlineData(0, "'+' + str(5242881)", UpdateAvailable)]
        [InlineData(0, "chr(0xff19) * 9", UpdateAvailable)]
        [InlineData(1, "None", "ERROR:")]
        [InlineData(1, "'1'", "ERROR:")]
        [InlineData(1, "'invalid'", "ERROR:")]
        public void BoundedRead_EnforcesActualBytes(int offset, string length, string marker)
        {
            int size = Limit + offset;
            string output = RunScript("2.3.4", null, null, $"{AnswerBytes}.ljust({size})", length, 4093, size);
            if (marker == UpdateAvailable)
                Assert.Equal(marker, output);
            else
                AssertFailedCheck(output);
        }

        [EmbeddedPythonTheory]
        [InlineData("'5242881'")]
        [InlineData("'9' * 5000")]
        public void BoundedRead_RejectsDeclaredExcessWithoutReading(string length)
        {
            AssertFailedCheck(RunScript("2.3.4", null, null, AnswerBytes, length, 1, 0, expectNoReads: true));
        }

        [EmbeddedPythonTheory]
        [InlineData("b'{\"label\":\"' + bytes.fromhex('e282ac') + b'\",\"info\":{\"version\":\"3\"}}'", true)]
        [InlineData("b'{\"label\":\"' + bytes.fromhex('ff') + b'\",\"info\":{\"version\":\"3\"}}'", false)]
        [InlineData("b''", false)]
        [InlineData("b'{'", false)]
        [InlineData("None", false)] // Body read raises an I/O error.
        public void BoundedRead_DecodesAfterShortReadsAndClassifiesFailures(string body, bool valid)
        {
            string output = RunScript("2.3.4", null, null, body, "None", 1);
            if (valid)
                Assert.Equal(UpdateAvailable, output);
            else
                AssertFailedCheck(output);
        }

        [EmbeddedPythonTheory]
        [InlineData("Content-Length: 64\\r\\n", null, "2.3.4", "ERROR:")]
        [InlineData("Content-Length: 64\\r\\n", null, "3.0.0", "ERROR:")]
        [InlineData("Content-Length: +64\\r\\n", null, "2.3.4", "ERROR:")]
        [InlineData("Content-Length: 24\\r\\n", null, "2.3.4", UpdateAvailable)]
        [InlineData("", null, "2.3.4", UpdateAvailable)]
        [InlineData("Content-Length: invalid\\r\\n", null, "2.3.4", UpdateAvailable)]
        [InlineData("Transfer-Encoding: chunked\\r\\nContent-Length: 64\\r\\n", "\\r\\n0\\r\\n\\r\\n", "2.3.4", UpdateAvailable)]
        [InlineData("Transfer-Encoding: chunked\\r\\n", "\\r\\n", "2.3.4", "ERROR:")]
        public void BoundedRead_UsesEffectiveHttpFraming(string headers, string? chunkEnding, string installed, string expected)
        {
            const string payload = """b'{"info":{"version":"3"}}'"""; // Exactly 24 bytes.
            var framedBody = chunkEnding is null ? payload : $"b'18\\r\\n' + {payload} + b'{chunkEnding}'";
            var wire = $"b'HTTP/1.1 200 OK\\r\\n{headers}\\r\\n' + {framedBody}";
            var output = RunScript(installed, null, null, transportWire: wire);
            if (expected == UpdateAvailable)
                Assert.Equal(expected, output);
            else
                AssertFailedCheck(output);
        }

        private static void AssertFailedCheck(string output)
        {
            Assert.StartsWith("ERROR:", output);
            Assert.Equal(UpdateCheckState.CheckFailed, UpdateCheckProbe.Classify(false, false, 0, output).State);
        }

        private string RunScript(string installed, string? pin, int? upperMajor, string body = AnswerBytes,
            string length = "None", int shortRead = 4093, int? expectedBytes = null, bool expectNoReads = false, string? transportWire = null)
        {
            var pythonExe = PythonEmbeddedInstaller.ExecutablePath(PythonEmbeddedDistribution.PythonExecutableName);

            var stub = $$"""
                import importlib.metadata, io, json, sys, urllib.request
                _answer = {{PypiAnswer}}
                _body = {{body}}
                _length = {{length}}
                class _Response(io.BytesIO):
                    headers = {} if _length is None else {'Content-Length': _length}
                    length = None
                    reads = 0
                    bounded = True
                    def read(self, n=-1):
                        self.reads += 1
                        self.bounded &= 0 < n <= {{Limit}} - self.tell() + 1
                        if _body is None:
                            raise OSError('offline read failure')
                        return super().read(min(n, {{shortRead}}) if n >= 0 else n)
                    def __exit__(self, *args):
                        print(self.tell(), self.reads, self.bounded, file=sys.stderr)
                        return super().__exit__(*args)
                urllib.request.urlopen = lambda *a, **k: _Response(_body or b'')
                importlib.metadata.version = lambda name: '{{installed}}'
                """ + "\n";

            if (transportWire is not null)
            {
                // Use the real stdlib HTTPResponse parser and reader, substituting only its socket stream.
                stub += $$"""
                    import http.client
                    class _Socket:
                        def makefile(self, *args): return io.BytesIO({{transportWire}})
                    class _WireResponse(http.client.HTTPResponse):
                        total = 0
                        reads = 0
                        bounded = True
                        def read(self, n=-1):
                            self.reads += 1
                            self.bounded &= 0 < n <= {{Limit}} - self.total + 1
                            block = super().read(n)
                            self.total += len(block)
                            return block
                        def __exit__(self, *args):
                            print(self.total, self.reads, self.bounded, self.length, self.chunked, file=sys.stderr)
                            return super().__exit__(*args)
                    def _open_wire(*args, **kwargs):
                        response = _WireResponse(_Socket())
                        response.begin()
                        return response
                    urllib.request.urlopen = _open_wire
                    """ + "\n";
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("-B");
            startInfo.ArgumentList.Add("-");
            startInfo.ArgumentList.Add("pandas");
            startInfo.ArgumentList.Add(new StockAnalyzer.Core.Models.Settings.PythonPackageCheckSettings().UpdateCheckRequestTimeoutSeconds.ToString());
            if (pin is not null && upperMajor is not null)
            {
                startInfo.ArgumentList.Add(pin);
                startInfo.ArgumentList.Add(upperMajor.Value.ToString());
            }

            using var process = Process.Start(startInfo)!;
            process.StandardInput.Write(stub + PythonService.UpdateCheckScript);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEnd().Trim();
            var error = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(30_000), "the script did not finish");
            Assert.True(process.ExitCode == 0, error);
            _output.WriteLine("body={0}; length={1}; shortRead={2}; installed={3}; pin={4}; output={5}; wire={6}; bytes/reads/bounded[/effective length/chunked]={7}",
                body, length, shortRead, installed, pin ?? "(none)", output, transportWire ?? "(none)", error.Trim());
            var trace = error.Trim().Split(' ');
            Assert.Equal(transportWire is null ? 3 : 5, trace.Length);
            Assert.Equal("True", trace[2]);
            if (expectedBytes is int bytes)
                Assert.Equal(bytes.ToString(System.Globalization.CultureInfo.InvariantCulture), trace[0]);
            Assert.Equal(expectNoReads, trace[1] == "0");

            return output;
        }
    }
}
