using LabelCraft.Core;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public class CoreSmokeTests
    {
        [Fact]
        public void ModuleInfo_ReturnsExpectedName()
        {
            Assert.Equal("LabelCraft.Core", CoreModuleInfo.Name);
        }
    }
}
