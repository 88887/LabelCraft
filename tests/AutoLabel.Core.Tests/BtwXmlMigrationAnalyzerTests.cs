using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using AutoLabel.Core.Migration;
using Xunit;

namespace AutoLabel.Core.Tests
{
    public sealed class BtwXmlMigrationAnalyzerTests
    {
        [Fact]
        public void TC_HW_05_ReadOnlyParse_SampleYAndM_FlagsVbScriptAndMultiSegmentWithoutModifyingOriginals()
        {
            // Locate docs/reference/samples relative to repo root
            var repoRoot = ResolveRepoRoot();
            var sampleY = Path.Combine(repoRoot, "docs", "reference", "samples", "y00001-33-btxml-response.xml");
            var sampleM = Path.Combine(repoRoot, "docs", "reference", "samples", "m00001-15-btxml-response.xml");

            Assert.True(File.Exists(sampleY), $"Sample Y XML not found at {sampleY}");
            Assert.True(File.Exists(sampleM), $"Sample M XML not found at {sampleM}");

            var hashYBefore = Sha256(sampleY);
            var hashMBefore = Sha256(sampleM);

            var analyzer = new BtwXmlMigrationAnalyzer();
            var resY = analyzer.AnalyzeBtxmlResponseFile(sampleY, 80.01, 50.013);
            var resM = analyzer.AnalyzeBtxmlResponseFile(sampleM, 80.01, 50.013);

            // Original files strictly untouched
            Assert.Equal(hashYBefore, Sha256(sampleY));
            Assert.Equal(hashMBefore, Sha256(sampleM));

            Assert.True(resY.TextObjectCount > 0 && resY.BarcodeObjectCount > 0);
            Assert.True(resM.TextObjectCount > 0 && resM.BarcodeObjectCount > 0);
            Assert.NotEmpty(resY.Risks);
            Assert.Contains(resM.Risks, r => r.RiskType == "VBScript");
        }

        private static string ResolveRepoRoot([CallerFilePath] string sourceFilePath = "")
        {
            var candidates = new[]
            {
                AppContext.BaseDirectory,
                Directory.GetCurrentDirectory(),
                string.IsNullOrWhiteSpace(sourceFilePath)
                    ? string.Empty
                    : (Path.GetDirectoryName(sourceFilePath) ?? string.Empty)
            };

            foreach (var startDir in candidates)
            {
                if (string.IsNullOrWhiteSpace(startDir))
                {
                    continue;
                }

                var current = new DirectoryInfo(Path.GetFullPath(startDir));
                while (current != null)
                {
                    var slnPath = Path.Combine(current.FullName, "AutoLabel.sln");
                    var samplesDir = Path.Combine(current.FullName, "docs", "reference", "samples");
                    if (File.Exists(slnPath) && Directory.Exists(samplesDir))
                    {
                        return current.FullName;
                    }

                    current = current.Parent;
                }
            }

            throw new DirectoryNotFoundException(
                $"Unable to locate repository root containing AutoLabel.sln and docs\\reference\\samples. BaseDirectory={AppContext.BaseDirectory}, CurrentDirectory={Directory.GetCurrentDirectory()}, SourceFilePath={sourceFilePath}");
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs));
            }
        }
    }
}
