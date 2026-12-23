using System.Collections.Generic;
using Godot;

namespace NoesisGodot;

/// <summary>
/// The materials that show the picture of a view in the game. Noesis multiplies its sRGB colors with their alpha. Godot's own materials cannot
/// undo that, so the UI would glow while it fades out, and its half transparent parts would be too dark where Godot blends linear colors.
/// </summary>
internal static class NoesisViewMaterial
{
    /// <summary>Set this while the viewport blends linear colors.</summary>
    public const string BlendsLinearColors = "blends_linear_colors";

    public const string Picture = "picture";

    /// <summary>Set this when the first row of the picture is the lowest one.</summary>
    public const string Flipped = "flipped";

    private const string CanvasCode = """
        shader_type canvas_item;
        render_mode blend_premul_alpha;

        uniform bool blends_linear_colors = false;
        varying vec4 modulate_color;

        vec3 to_srgb(vec3 color) {
            return mix(color * 12.92, 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, color));
        }

        vec3 to_linear(vec3 color) {
            return mix(color / 12.92, pow((color + 0.055) / 1.055, vec3(2.4)), step(0.04045, color));
        }

        void vertex() {
            modulate_color = vec4(COLOR.rgb * COLOR.a, COLOR.a);
        }

        void fragment() {
            vec4 color = texture(TEXTURE, UV);
            if (blends_linear_colors) {
                // Godot has made the color linear after Noesis had multiplied it with the alpha.
                color.rgb = to_linear(min(to_srgb(color.rgb) / max(color.a, 0.001), 1.0)) * color.a;
            }
            COLOR = color * modulate_color;
        }
        """;

    private const string PanelCode = """
        shader_type spatial;
        render_mode {MODES};

        uniform sampler2D picture : filter_linear, repeat_disable;
        uniform bool flipped = false;

        vec3 to_linear(vec3 color) {
            return mix(color / 12.92, pow((color + 0.055) / 1.055, vec3(2.4)), step(0.04045, color));
        }

        void fragment() {
            vec4 color = texture(picture, vec2(UV.x, flipped ? 1.0 - UV.y : UV.y));
            color.rgb = min(color.rgb / max(color.a, 0.001), 1.0);
            ALBEDO = OUTPUT_IS_SRGB ? color.rgb : to_linear(color.rgb);
            ALPHA = color.a;
        }
        """;

    private static readonly Dictionary<string, Shader> Shaders = []; // shared, because Godot compiles every shader object on its own

    public static ShaderMaterial CreateForCanvas() => Create(CanvasCode);

    public static ShaderMaterial CreateForPanel(bool unshaded, bool doubleSided) =>
        Create(PanelCode.Replace("{MODES}", (doubleSided ? "cull_disabled" : "cull_back") + (unshaded ? ", unshaded" : "")));

    private static ShaderMaterial Create(string code)
    {
        if (!Shaders.TryGetValue(code, out Shader shader))
        {
            Shaders[code] = shader = new Shader { Code = code };
        }

        return new ShaderMaterial { Shader = shader };
    }
}
