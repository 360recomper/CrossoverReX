#include "copy_common.hlsli"

// One stencil bit (the pipeline's stencil test picks the pixels, the bits add up): Param0 = its value.
float4 main() : SV_Target
{
    return g_PushConstants.Param0.xxxx;
}
