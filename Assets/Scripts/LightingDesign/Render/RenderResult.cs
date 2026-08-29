namespace LightingDesign.Render
{
    /// <summary>The relit image produced by a renderer.</summary>
    public sealed class RenderResult
    {
        /// <summary>Encoded image bytes (PNG).</summary>
        public byte[] ImageBytes;

        /// <summary>Filled in by the pipeline once the image is written to disk.</summary>
        public string SavedPath;
    }
}
