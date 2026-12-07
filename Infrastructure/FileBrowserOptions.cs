namespace TestProject.Infrastructure {
    /// <summary>
    /// Settings bound from the "FileBrowser" section of appsettings.json.
    /// Every value can be overridden with an environment variable, for example
    /// FileBrowser__HomeDirectory=/data/share.
    /// </summary>
    public sealed class FileBrowserOptions {
        public const string SectionName = "FileBrowser";

        /// <summary>The folder that the API exposes as "/". Relative paths are resolved against the content root.</summary>
        public string HomeDirectory { get; set; } = "SampleHome";

        /// <summary>Largest single upload, in bytes.</summary>
        public long MaxUploadBytes { get; set; } = 1L << 30; // 1 GiB

        /// <summary>Upper bound on the number of hits one search returns.</summary>
        public int MaxSearchResults { get; set; } = 500;

        /// <summary>Keep an in-memory index of the tree so search does not walk the disk.</summary>
        public bool EnableSearchIndex { get; set; } = true;
    }
}
