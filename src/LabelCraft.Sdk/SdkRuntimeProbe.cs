using LabelCraft.Rendering;

namespace LabelCraft.Sdk
{
    public static class SdkRuntimeProbe
    {
        public static bool VerifyNativeRuntime()
        {
            return RenderingRuntimeProbe.CanCreateNativeSurface();
        }
    }
}
