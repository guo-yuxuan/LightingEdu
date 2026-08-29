namespace LightingDesign.IO
{
    /// <summary>The loaded contents of an input folder: one storyboard image + one script.</summary>
    public sealed class SceneInput
    {
        public string StoryboardPath;
        public byte[] StoryboardBytes;
        public string StoryboardMimeType;

        public string ScriptPath;
        public string ScriptText;

        public bool HasImage => StoryboardBytes != null && StoryboardBytes.Length > 0;
        public bool HasScript => !string.IsNullOrEmpty(ScriptText);
    }
}
