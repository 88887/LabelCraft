using LabelCraft.Rendering;
using Xunit;

namespace LabelCraft.Rendering.Tests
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
