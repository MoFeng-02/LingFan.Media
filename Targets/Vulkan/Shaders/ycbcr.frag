#version 450

// Single-sample YCbCr path for Android hardware buffers imported with an
// external format (VK_ANDROID_external_memory_android_hardware_buffer).
// The sampler attached to binding 0 carries a VkSamplerYcbcrConversion, so a
// plain texture() fetch returns fully converted RGB -- no manual YUV math.
// The image view must reference the same conversion object.

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 outColor;

layout(binding = 0) uniform sampler2D texYcbcr;

// Source-crop rectangle in normalized texture coords (bottom-left origin).
// Default (scale=1, offset=0) samples the full frame; UniformToFill passes the
// centered cover-crop so the GPU samples only the visible source region.
layout(push_constant) uniform CropRect
{
    vec2 uvScale;
    vec2 uvOffset;
} crop;

void main()
{
    // Vertex shader emits per-vertex uv in {0,2}; barycentric interpolation
    // across the fullscreen triangle yields inUV in [0,1] for the visible
    // region. The vertical flip matches the software-frame and NV12 converter
    // paths (clip-space top-left maps to texture bottom-left after flip).
    vec2 uv = vec2(inUV.x, 1.0 - inUV.y);
    uv = crop.uvOffset + uv * crop.uvScale;
    outColor = vec4(texture(texYcbcr, uv).rgb, 1.0);
}
