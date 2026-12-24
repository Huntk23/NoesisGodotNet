#nullable disable
using System;

namespace NoesisGodot;

/// <summary>
/// The GLSL program that draws everything Noesis asks for. Godot compiles it for the graphics API in use.
///
/// Specialization constants pick what a pipeline draws. So there is one shader to compile, and the graphics driver still removes the code that a
/// pipeline does not need.
/// </summary>
internal static class NoesisShaderSource
{
    /// <summary>What to do with the paint (SHAPE in the shader).</summary>
    public enum Shape
    {
        /// <summary>Paint every pixel of the triangles.</summary>
        Path = 0,

        /// <summary>The same, with smooth edges from a coverage value in the vertices.</summary>
        SmoothPath = 1,

        /// <summary>Text: the image is a distance field.</summary>
        Glyph = 2,

        /// <summary>Draw an image, and take only the opacity from the paint.</summary>
        Image = 3,

        /// <summary>One colour, for the debug views of Noesis.</summary>
        Debug = 4,

        /// <summary>Transparent black: for clearing, and for masks that only change the stencil buffer.</summary>
        Empty = 5,

        // Blurring in steps, and the effects that use the result
        Downsample = 6,
        Upsample = 7,
        Shadow = 8,
        Blur = 9,

        /// <summary>Not a Noesis shader: copies pixels from the vertex buffer into a part of a texture.</summary>
        TextureUpdate = 10,
    }

    /// <summary>Where the colour comes from (PAINT in the shader), in the order of the variants of each Noesis shader, *_Solid to *_Pattern_Mirror.</summary>
    public enum Paint
    {
        Color = 0,
        LinearGradient = 1,
        RadialGradient = 2,
        Pattern = 3,
        PatternClamp = 4,
        PatternRepeat = 5,
        PatternMirrorU = 6,
        PatternMirrorV = 7,
        PatternMirror = 8,
    }

    /// <summary>What is different about the image of a brush (batch.image_flags in the shader).</summary>
    [Flags]
    public enum ImageFlags
    {
        None = 0,

        /// <summary>It has no transparency, so its border has none either.</summary>
        OpaqueBorder = 1,

        /// <summary>The colours are not multiplied with their alpha.</summary>
        StraightAlpha = 2,

        /// <summary>The colours are linear instead of sRGB.</summary>
        Linear = 4,
    }

    // Layout of the push constants, in bytes
    public const int ProjectionOffset = 0;
    public const int ParametersOffset = 64;
    public const int ParametersSize = 32;
    public const int FirstVertexOffset = 96;
    public const int FirstIndexOffset = 100;
    public const int BorderLevelsOffset = 104;
    public const int ImageFlagsOffset = 108;
    public const int PushConstantSize = 112;

    public const string Vertex = Version + "#define VARYING out\n" + Common + """

        // 16-bit indices, two in each word
        layout(set = 0, binding = 1, std430) restrict readonly buffer Indices {
            uint words[];
        } indices;

        uint cursor;

        uint read_word() {
            return vertices.words[cursor++];
        }

        vec2 read_vec2() {
            float x = uintBitsToFloat(read_word());
            float y = uintBitsToFloat(read_word());
            return vec2(x, y);
        }

        bool has(uint flag) {
            return (ATTRIBUTES & flag) != 0;
        }

        void main() {
            color = vec4(0.0);
            paint_uv = vec2(0.0);
            image_uv = vec2(0.0);
            coverage = 1.0;
            rect = vec4(0.0);
            tile = vec4(0.0, 0.0, 1.0, 1.0);

            if (SHAPE == SHAPE_TEXTURE_UPDATE) {
                // One triangle that covers the whole texture. The scissor rectangle limits it to the updated part.
                gl_Position = vec4(gl_VertexIndex == 1 ? 3.0 : -1.0, gl_VertexIndex == 2 ? 3.0 : -1.0, 0.0, 1.0);
                return;
            }

            // Noesis changes the vertex layout with almost every batch. Reading the vertices here, instead of describing each layout to the
            // graphics API, needs no vertex array objects.
            uint index_position = batch.first_index + uint(gl_VertexIndex);
            uint index_pair = indices.words[index_position >> 1];
            uint index = (index_position & 1u) == 0u ? index_pair & 0xFFFFu : index_pair >> 16;
            cursor = batch.first_vertex + index * VERTEX_WORDS;

            // The attributes are packed in this order.
            vec2 position = read_vec2();
            if (has(ATTRIBUTE_COLOR)) {
                color = unpackUnorm4x8(read_word());
            }
            if (has(ATTRIBUTE_TEX0)) {
                paint_uv = read_vec2();
            }
            if (has(ATTRIBUTE_TEX1)) {
                image_uv = read_vec2();
            }
            if (has(ATTRIBUTE_COVERAGE)) {
                coverage = uintBitsToFloat(read_word());
            }
            if (has(ATTRIBUTE_RECT)) {
                rect.xy = unpackUnorm2x16(read_word());
                rect.zw = unpackUnorm2x16(read_word());
            }
            if (has(ATTRIBUTE_TILE)) {
                tile.xy = read_vec2();
                tile.zw = read_vec2();
            }

            gl_Position = vec4(position, 0.0, 1.0) * batch.projection;
        }
        """;

    public const string Fragment = Version + "#define VARYING in\n" + Common + """

        layout(set = 1, binding = 0) uniform sampler2D paint_texture; // gradient ramps, one in each row, or the image of a brush
        layout(set = 2, binding = 0) uniform sampler2D image_texture; // glyphs as distance fields, or an image to compose
        layout(set = 3, binding = 0) uniform sampler2D blurred_texture; // a blurred copy of that image

        layout(location = 0) out vec4 result; // premultiplied alpha, like every colour here

        // Keeps scaled-down images sharp, as Noesis's own devices do. Not part of the samplers, because Metal ignores it there before macOS 26.
        const float MIPMAP_BIAS = -0.75;

        // Where this pixel is between the focal point (0) and the circle (1) of a radial gradient.
        // With paint_uv = the way from the focal point to this pixel and f = the way from the centre to the focal point, both in radii, the ray
        // through this pixel meets the circle where |f + paint_uv / t| = 1. Solved for t, with k = 1 / (1 - |f|^2):
        // t = k * dot(paint_uv, f) + k * sqrt(|paint_uv|^2 - cross(paint_uv, f)^2)
        float radial_offset() {
            vec2 k_f = batch.parameters[0].xy;
            float k = batch.parameters[0].z;
            vec2 f_yx = batch.parameters[1].xy;
            float cross_product = paint_uv.x * f_yx.x - paint_uv.y * f_yx.y;
            return dot(paint_uv, k_f) + k * sqrt(max(dot(paint_uv, paint_uv) - cross_product * cross_product, 0.0));
        }

        bool has_flag(uint flag) {
            return (batch.image_flags & flag) != 0u;
        }

        // Textures of the game can have other colours than Noesis wants.
        vec4 convert(vec4 image) {
            if (has_flag(IMAGE_LINEAR)) {
                vec3 linear = clamp(image.rgb / max(image.a, 0.0001), 0.0, 1.0);
                image.rgb = mix(1.055 * pow(linear, vec3(1.0 / 2.4)) - 0.055, linear * 12.92, lessThan(linear, vec3(0.0031308))) * image.a;
            }
            if (has_flag(IMAGE_STRAIGHT_ALPHA)) {
                image.rgb *= image.a;
            }
            return image;
        }

        // Does what the border of a sampler does: filtering blends it with the outermost texels, so the image fades over the last half of a texel.
        vec4 add_border(vec4 image, vec2 uv, vec2 gradient_x, vec2 gradient_y) {
            vec2 size = vec2(textureSize(paint_texture, 0));
            float texels_per_pixel = max(length(gradient_x * size), length(gradient_y * size));
            float level = min(log2(max(texels_per_pixel, 1.0)), float(batch.border_levels - 1u));
            vec2 level_size = max(size * exp2(-level), 1.0);
            vec2 share = clamp(min(uv, 1.0 - uv) * level_size + 0.5, 0.0, 1.0);
            return mix(vec4(0.0, 0.0, 0.0, has_flag(IMAGE_OPAQUE_BORDER) ? 1.0 : 0.0), image, share.x * share.y);
        }

        // The image of a brush, repeated in tiles and limited to the part of the texture that belongs to it.
        vec4 tiled_pattern() {
            // Of the coordinates before they wrap: at the edge of a tile the wrapped ones jump, which would select the smallest mipmap there.
            vec2 gradient_x = dFdx(paint_uv) * exp2(MIPMAP_BIAS);
            vec2 gradient_y = dFdy(paint_uv) * exp2(MIPMAP_BIAS);

            vec2 uv = paint_uv;
            if (PAINT != PAINT_PATTERN_CLAMP) {
                vec2 cell = (paint_uv - tile.xy) / tile.zw;
                vec2 repeated = fract(cell);
                vec2 mirrored = 1.0 - abs(mod(cell, 2.0) - 1.0);
                bool mirror_u = PAINT == PAINT_PATTERN_MIRROR_U || PAINT == PAINT_PATTERN_MIRROR;
                bool mirror_v = PAINT == PAINT_PATTERN_MIRROR_V || PAINT == PAINT_PATTERN_MIRROR;
                uv = tile.xy + vec2(mirror_u ? mirrored.x : repeated.x, mirror_v ? mirrored.y : repeated.y) * tile.zw;
            }

            bool inside = all(greaterThanEqual(uv, rect.xy)) && all(lessThanEqual(uv, rect.zw));
            if (!inside) {
                return vec4(0.0);
            }
            vec4 image = convert(textureGrad(paint_texture, uv, gradient_x, gradient_y));
            return batch.border_levels == 0u ? image : add_border(image, uv, gradient_x, gradient_y);
        }

        vec4 paint() {
            if (PAINT == PAINT_COLOR) {
                return color;
            }
            if (PAINT == PAINT_RADIAL_GRADIENT) {
                return texture(paint_texture, vec2(radial_offset(), batch.parameters[1].z)) * batch.parameters[0].w;
            }
            if (PAINT == PAINT_LINEAR_GRADIENT) {
                return texture(paint_texture, paint_uv, MIPMAP_BIAS) * batch.parameters[0].x;
            }
            if (PAINT == PAINT_PATTERN) {
                return convert(texture(paint_texture, paint_uv, MIPMAP_BIAS)) * batch.parameters[0].x;
            }
            return tiled_pattern() * batch.parameters[0].x;
        }

        float glyph_coverage() {
            // The glyph texture stores 128 + 32 * the distance to the outline, in texels.
            float outline_distance = (texture(image_texture, image_uv).r * 255.0 - 128.0) / 32.0;
            vec2 texel = image_uv * vec2(textureSize(image_texture, 0));
            float texels_per_pixel = max(length(dFdx(texel)), 0.0001);
            // Small text would look too thin, so it grows: by 0 texels at 4 texels per pixel, up to 0.65 texels at 8 and more.
            float growth = 0.65 * clamp(2.0 - 8.0 / texels_per_pixel, 0.0, 1.0);
            return smoothstep(-0.65, 0.65, (outline_distance + growth) / texels_per_pixel);
        }

        // Pixels for a texture, stored row by row where the vertices are
        vec4 texture_update() {
            uvec2 texel = uvec2(gl_FragCoord.xy) - uvec2(batch.parameters[0].xy);
            uint texel_index = texel.y * uint(batch.parameters[0].z) + texel.x;
            bool single_channel = batch.parameters[0].w == 1.0;
            if (single_channel) {
                uint word = vertices.words[batch.first_vertex + (texel_index >> 2)];
                return vec4(float((word >> ((texel_index & 3u) * 8u)) & 0xFFu) / 255.0);
            }
            return unpackUnorm4x8(vertices.words[batch.first_vertex + texel_index]);
        }

        void main() {
            if (SHAPE == SHAPE_TEXTURE_UPDATE) {
                result = texture_update();
            } else if (SHAPE == SHAPE_EMPTY) {
                result = vec4(0.0);
            } else if (SHAPE == SHAPE_DEBUG) {
                result = batch.parameters[0];
            } else if (SHAPE == SHAPE_DOWNSAMPLE) {
                // image_uv is the distance of the four samples from the centre.
                result = 0.25 * (texture(paint_texture, paint_uv + image_uv) + texture(paint_texture, paint_uv - image_uv)
                        + texture(paint_texture, paint_uv + vec2(image_uv.x, -image_uv.y)) + texture(paint_texture, paint_uv + vec2(-image_uv.x, image_uv.y)));
            } else if (SHAPE == SHAPE_UPSAMPLE) {
                result = mix(texture(image_texture, image_uv), texture(paint_texture, paint_uv), color.a);
            } else if (SHAPE == SHAPE_BLUR) {
                result = mix(texture(image_texture, image_uv), texture(blurred_texture, image_uv), batch.parameters[0].x) * color.a;
            } else if (SHAPE == SHAPE_SHADOW) {
                vec4 shadow_color = batch.parameters[0];
                vec2 shadow_offset = batch.parameters[1].xy;
                float blur = batch.parameters[1].z;
                vec4 image = texture(image_texture, clamp(image_uv, rect.xy, rect.zw));
                vec2 shadow_uv = clamp(image_uv - shadow_offset, rect.xy, rect.zw);
                float shadow = mix(texture(image_texture, shadow_uv).a, texture(blurred_texture, shadow_uv).a, blur);
                result = (image + (1.0 - image.a) * shadow * shadow_color) * color.a;
            } else if (SHAPE == SHAPE_IMAGE) {
                result = texture(image_texture, image_uv, MIPMAP_BIAS) * paint().a;
            } else if (SHAPE == SHAPE_GLYPH) {
                result = paint() * glyph_coverage();
            } else {
                result = paint() * coverage;
            }
        }
        """;

    // The first version with storage buffers. For newer ones, Godot's compiler needs twice as long to start, and the first view waits for it.
    private const string Version = "#version 430\n";

    private const string Common = """

        // Unsigned, because Godot cannot translate signed specialization constants for Direct3D 12.
        // The vertex layout: one bit for each attribute (as in Noesis.Shader.Vertex.Format.Attr), and the size of a vertex in words of 32 bits.
        layout(constant_id = 0) const uint ATTRIBUTES = 0;
        layout(constant_id = 1) const uint VERTEX_WORDS = 2;
        // The values of NoesisShaderSource.Shape and NoesisShaderSource.Paint
        layout(constant_id = 2) const uint SHAPE = 0;
        layout(constant_id = 3) const uint PAINT = 0;

        const uint ATTRIBUTE_COLOR = 2;
        const uint ATTRIBUTE_TEX0 = 4;
        const uint ATTRIBUTE_TEX1 = 8;
        const uint ATTRIBUTE_COVERAGE = 16;
        const uint ATTRIBUTE_RECT = 32;
        const uint ATTRIBUTE_TILE = 64;

        const uint SHAPE_GLYPH = 2;
        const uint SHAPE_IMAGE = 3;
        const uint SHAPE_DEBUG = 4;
        const uint SHAPE_EMPTY = 5;
        const uint SHAPE_DOWNSAMPLE = 6;
        const uint SHAPE_UPSAMPLE = 7;
        const uint SHAPE_SHADOW = 8;
        const uint SHAPE_BLUR = 9;
        const uint SHAPE_TEXTURE_UPDATE = 10;

        const uint PAINT_COLOR = 0;
        const uint PAINT_LINEAR_GRADIENT = 1;
        const uint PAINT_RADIAL_GRADIENT = 2;
        const uint PAINT_PATTERN = 3;
        const uint PAINT_PATTERN_CLAMP = 4;
        const uint PAINT_PATTERN_MIRROR_U = 6;
        const uint PAINT_PATTERN_MIRROR_V = 7;
        const uint PAINT_PATTERN_MIRROR = 8;

        // The values of NoesisShaderSource.ImageFlags
        const uint IMAGE_OPAQUE_BORDER = 1;
        const uint IMAGE_STRAIGHT_ALPHA = 2;
        const uint IMAGE_LINEAR = 4;

        layout(push_constant, std430) uniform Batch {
            mat4 projection; // stored row by row
            vec4 parameters[2]; // the pixel shader values that Noesis sends with the batch
            uint first_vertex; // in words
            uint first_index;
            uint border_levels; // the mipmap levels of a paint that needs add_border(), otherwise 0
            uint image_flags;
        } batch;

        layout(set = 0, binding = 0, std430) restrict readonly buffer Vertices {
            uint words[];
        } vertices;

        layout(location = 0) flat VARYING vec4 color;
        layout(location = 1) VARYING vec2 paint_uv;
        layout(location = 2) VARYING vec2 image_uv;
        layout(location = 3) VARYING float coverage;
        layout(location = 4) flat VARYING vec4 rect;
        layout(location = 5) flat VARYING vec4 tile;

        """;
}
