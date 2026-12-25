namespace SunoExporter;

internal static class ExportFiles
{
    public record Entry(FileInfo File, string Extension)
    {
        public bool Convertible => Extension is ".m4a" or ".wav";
    }

    public static List<Entry> List(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles()
                .Select(file => new Entry(file, file.Extension.ToLowerInvariant()))
                .Where(e => e.Convertible || e.Extension is ".mp3" or ".txt" or ".lrc")
                .OrderByDescending(e => e.File.LastWriteTimeUtc)
                .ThenBy(e => e.File.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (DirectoryNotFoundException) { return new(); }
    }
}
