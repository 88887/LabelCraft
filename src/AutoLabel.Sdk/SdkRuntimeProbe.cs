using AutoLabel.Rendering;

namespace AutoLabel.Sdk
{
    public static class SdkRuntimeProbe
    {
        public static bool VerifyNativeRuntime()
        {
            return RenderingRuntimeProbe.CanCreateNativeSurface();
        }
    }
}
