#nullable disable
using System;

namespace NoesisGodot;

/// <summary>
/// A rendering strategy for a Noesis view. Implementations, in selection order:
///  - RenderingDeviceBackend: zero-copy on Godot's own graphics device (Forward+ and Mobile renderers, all platforms)
///  - SharedGLBackend: zero-copy through OpenGL context sharing (Compatibility renderer, Windows and Linux)
///  - GLReadbackBackend: OpenGL and a copy through the CPU (all renderers, Windows and Linux)
/// </summary>
internal interface INoesisRenderBackend : IDisposable
{
    Noesis.RenderDevice Device { get; }

    /// <summary>Lets the views show textures of the game.</summary>
    IGodotTextureImporter Importer { get; }

    /// <summary>True if the output texture uses GL's bottom-up row order; the displaying node compensates while sampling.</summary>
    bool OutputIsFlipped { get; }

    void Init(int width, int height);

    void Resize(int width, int height);

    /// <summary>
    /// Makes this backend's OpenGL context current, if it has one. Every call to a Noesis renderer needs it: Noesis can release textures in all
    /// of them, and OpenGL deletes those in whatever context is current. In the wrong one that would delete Godot's textures.
    /// </summary>
    void BeginContext();

    /// <summary>Restores the caller's OpenGL context.</summary>
    void EndContext();

    /// <summary>The rendered frame. It stays the same object when the size changes.</summary>
    Godot.Texture2D Texture { get; }

    /// <summary>
    /// Calls View.Update() with the right OpenGL context. Event handlers run in there, and Noesis can release textures. Returns false when the UI
    /// did not change.
    /// </summary>
    bool Update(Noesis.View view, double time);

    /// <summary>Whether the game has changed a texture in the last picture, and Noesis does not notice that.</summary>
    bool HasOldTexture { get; }

    /// <summary>Call this in every frame in which the player sees the view. The viewports of the game that are in its picture go on rendering then.</summary>
    void MarkVisible();

    /// <summary>False when drawing now would be useless, for example because Godot has not shown the previous frame yet.</summary>
    bool CanDraw { get; }

    /// <summary>Draws the current render tree of a view. Called between BeginContext() and EndContext().</summary>
    void Draw(Noesis.Renderer renderer);

    /// <summary>Makes the drawn frame visible in <see cref="Texture"/>. Called after EndContext().</summary>
    void Publish();
}
