using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services
{
    public class PythonServiceInstallArgumentsTests
    {
        private const string Install = "-m pip install --only-binary :all:";

        // The security upgrade (pip, certifi) enforces binary wheels via PipSecurityUpgradeArgumentList while keeping the legacy string constant intact.
        [Fact]
        public void SecurityUpgrade_SharesTheCommandStartAndEnforcesBinaryWheelsInArgumentList()
        {
            Assert.Equal($"-m pip install --upgrade \"pip>={PythonService.MinimumPipVersion}\" certifi", PythonService.PipSecurityUpgradeArguments);
            Assert.StartsWith(PythonPackageSets.PipInstallCommand + " ", PythonService.PipSecurityUpgradeArguments);
            Assert.DoesNotContain("--no-build-isolation", PythonService.PipSecurityUpgradeArguments);
            Assert.StartsWith(PythonPackageSets.PipInstallCommand + " ", PythonPackageSets.PipInstallPrefix);
            Assert.Contains("--only-binary", PythonService.PipSecurityUpgradeArgumentList);
            Assert.Contains(":all:", PythonService.PipSecurityUpgradeArgumentList);
        }

        [Fact]
        public void BuildInstallArgumentList_ReturnsTokenizedArgumentsWithoutShellQuotes()
        {
            var args = PythonService.BuildInstallArgumentList("pandas", "2.3.3", shouldUpdate: true, forceUpgrade: false);
            Assert.Equal(
                new[] { "-m", "pip", "install", "--only-binary", ":all:", "--upgrade", "pandas>=2.3.3,<3.0.0" },
                args);
        }

        [Fact]
        public void FreshInstallOfPinnedPackage_UsesExactPin()
        {
            Assert.Equal($"{Install} pandas==2.3.3", PythonService.BuildInstallArguments("pandas", "2.3.3", shouldUpdate: false, forceUpgrade: false));
        }

        [Fact]
        public void AutomaticUpdateOfPinnedPackage_StaysInsideTheMajor()
        {
            Assert.Equal($"{Install} --upgrade \"pandas>=2.3.3,<3.0.0\"", PythonService.BuildInstallArguments("pandas", "2.3.3", shouldUpdate: true, forceUpgrade: false));
            Assert.Equal($"{Install} --upgrade \"yfinance>=1.0,<2.0.0\"", PythonService.BuildInstallArguments("yfinance", "1.0", shouldUpdate: true, forceUpgrade: false));
        }

        // N-04 A: a user-initiated forced upgrade stays unbounded.
        [Fact]
        public void ForcedUpgradeOfPinnedPackage_IsUnbounded()
        {
            Assert.Equal($"{Install} --upgrade pandas", PythonService.BuildInstallArguments("pandas", "2.3.3", shouldUpdate: true, forceUpgrade: true));
        }

        // N-04 A: a package without a pin has no range to stay in.
        [Fact]
        public void UnpinnedPackage_KeepsTheCurrentArguments()
        {
            Assert.Equal($"{Install} numpy", PythonService.BuildInstallArguments("numpy", null, shouldUpdate: false, forceUpgrade: false));
            Assert.Equal($"{Install} --upgrade numpy", PythonService.BuildInstallArguments("numpy", null, shouldUpdate: true, forceUpgrade: false));
        }

        [Fact]
        public void Torch_KeepsTheCpuIndexArguments()
        {
            var index = PythonPackageSets.TorchIndexUrl;
            Assert.Equal($"{Install} torch --index-url {index}", PythonService.BuildInstallArguments("torch", null, shouldUpdate: false, forceUpgrade: false));
            Assert.Equal($"{Install} --upgrade torch --index-url {index}", PythonService.BuildInstallArguments("torch", null, shouldUpdate: true, forceUpgrade: false));
        }

        [Theory]
        [InlineData("AAPL --force-metadata")]
        [InlineData("../evil")]
        [InlineData("..\\evil")]
        [InlineData("AAPL\0evil")]
        [InlineData(" ")]
        [InlineData("-bad")]
        public async System.Threading.Tasks.Task RunUpdatePipelineAsync_InvalidSymbol_ThrowsArgumentException(string invalidSymbol)
        {
            var settings = new StubScreenerSettings();
            var service = new PythonService(settings);

            await Assert.ThrowsAsync<System.ArgumentException>(() =>
                service.RunUpdatePipelineAsync(invalidSymbol));

            var config = new SyncSessionConfig(true, true, false, false, 2.0m, 5.0m, 5);
            await Assert.ThrowsAsync<System.ArgumentException>(() =>
                service.RunUpdatePipelineAsync(invalidSymbol, config));
        }

        [Theory]
        [InlineData("-evil", false)]
        [InlineData("--index-url=http://evil.invalid", false)]
        [InlineData("-r", false)]
        [InlineData("pkg-", false)]
        [InlineData(".pkg", false)]
        [InlineData("pandas foo", false)]
        [InlineData("", false)]
        [InlineData("a", true)]
        [InlineData("pandas", true)]
        [InlineData("scikit-learn", true)]
        [InlineData("zope.interface", true)]
        [InlineData("typing_extensions", true)]
        public void IsValidPyPiPackageName_RejectsLeadingHyphenAndInvalidTokens(string name, bool expected)
        {
            Assert.Equal(expected, PythonService.IsValidPyPiPackageName(name));
        }

        [Theory]
        [InlineData("--upgrade")]
        [InlineData("-r")]
        [InlineData("--index-url=https://evil.example")]
        public void BuildInstallArgumentList_LeadingHyphenOptionInjection_ThrowsArgumentException(string badPackage)
        {
            Assert.Throws<System.ArgumentException>(() =>
                PythonService.BuildInstallArgumentList(badPackage, null, shouldUpdate: false, forceUpgrade: false));
        }

        [Fact]
        public async System.Threading.Tasks.Task ExecutePipAttemptWithResilienceAsync_TransientFailure_RetriesAndCompletesFreshAttempt()
        {
            var settings = new StubScreenerSettings();
            await using var service = new PythonService(settings);
            int attempts = 0;

            await service.ExecutePipAttemptWithResilienceAsync(_ =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new System.IO.IOException("transient pipe failure");
                }
                return System.Threading.Tasks.Task.FromResult(0);
            }, System.Threading.CancellationToken.None);

            Assert.Equal(2, attempts);
        }
    }
}
