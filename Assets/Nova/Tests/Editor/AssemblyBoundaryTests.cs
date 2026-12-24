using System.Linq;
using Nova.Editor.Analyzers;
using NUnit.Framework;

namespace Nova.Framework.Tests
{
    public sealed class AssemblyBoundaryTests
    {
        [TestCase("Nova.Hotfix", "Nova.Business", true)]
        [TestCase("Nova.Business", "Nova.Framework", true)]
        [TestCase("Nova.Framework", "Nova.Core", true)]
        [TestCase("Nova.Framework", "Nova.Components", true)]
        [TestCase("Nova.Rendering.URP", "Nova.Framework", true)]
        [TestCase("Nova.Tests.Editor", "Nova.Editor", true)]
        [TestCase("Nova.Business", "Nova.Hotfix", false)]
        [TestCase("Nova.Framework", "Nova.Business", false)]
        [TestCase("Nova.Core", "Nova.Framework", false)]
        [TestCase("Nova.Components", "Nova.Core", false)]
        [TestCase("Nova.Framework", "Nova.Editor", false)]
        [TestCase("Nova.Business", "Nova.Tests.Editor", false)]
        [TestCase("Nova.Core", "Nova.Rendering.URP", false)]
        [TestCase("Nova.Framework", "Nova.Rendering.HDRP", false)]
        [TestCase("Nova.Rendering.Timeline", "Nova.Business", false)]
        [TestCase("Nova.ReleaseCrypto.BouncyCastle", "Nova.Hotfix", false)]
        public void AssemblyReferencesFollowRuntimeDirection(string from, string to, bool allowed)
            => Assert.That(NovaLayerDependencyValidator.AssemblyDependencyAllowed(from, to), Is.EqualTo(allowed));

        [TestCase("Services/GameBootstrap.cs", "Nova.Framework.UI")]
        [TestCase("Services/StartupScreenBootStep.cs", "Nova.Framework.UI")]
        [TestCase("Services/BootSteps.cs", "Nova.Framework.UI")]
        [TestCase("Data/LocalSaveStore.cs", "Nova.Framework.Assets")]
        public void CompositionExceptionOnlyPermitsItsDeclaredTarget(string file, string allowed)
        {
            var findings = NovaLayerDependencyValidator.AnalyzeSourceFixture(
                "Assets/Nova/Runtime/Framework/" + file,
                "using " + allowed + ";\nusing Nova.Business;\nusing Nova.Hotfix;");

            Assert.That(findings.Count(f => f.rule == "LAYER_EXCEPTION"), Is.EqualTo(1));
            Assert.That(findings.Count(f => f.rule == "LAYER_DEPENDENCY" && f.toLayer == "L8 Business"),
                Is.EqualTo(2));
        }

        [Test]
        public void ProjectSourcesAndAssemblyDefinitionsRespectLayerRules()
        {
            var report = NovaLayerDependencyValidator.ValidateCurrentProject();
            Assert.That(report.sourceFiles, Is.Positive);
            Assert.That(report.asmdefCount, Is.GreaterThanOrEqualTo(5));
            Assert.That(report.passed, Is.True, string.Join("\n", report.findings
                .Where(f => f.severity == "Error").Select(f => f.file + ": " + f.message)));
        }
    }
}
