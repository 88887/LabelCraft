using AutoLabel.Core;
using Xunit;

namespace AutoLabel.Core.Tests
{
    public class CoreSmokeTests
    {
        [Fact]
        public void ModuleInfo_ReturnsExpectedName()
        {
            Assert.Equal("AutoLabel.Core", CoreModuleInfo.Name);
        }
    }
}
