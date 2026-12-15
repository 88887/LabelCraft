using AutoLabel.Rendering;
using Xunit;

namespace AutoLabel.Rendering.Tests
{
    public class RenderingSmokeTests
    {
        [Fact]
        public void NativeSurfaceProbe_Succeeds()
        {
            Assert.True(RenderingRuntimeProbe.CanCreateNativeSurface());
        }
    }
}
