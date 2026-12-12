namespace ChatGPTDesktopManager.App.Services;

public sealed class LanguageSettings(string directory)
{
    private readonly string _path = Path.Combine(directory, "language.txt");

    public string Read()
    {
        try
        {
            if (!File.Exists(_path))
                return "";
            using var file = File.OpenRead(_path);
            Span<byte> language = stackalloc byte[8];
            var length = file.ReadAtLeast(language, language.Length, throwOnEndOfStream: false);
            if (language[..length].SequenceEqual("en-US"u8))
                return "en-US";
            return language[..length].SequenceEqual("zh-Hans"u8) ? "zh-Hans" : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    public void Save(string language)
    {
        if (language is not ("" or "en-US" or "zh-Hans"))
            throw new ArgumentOutOfRangeException(nameof(language));
        Directory.CreateDirectory(directory);
        var pending = Path.Combine(directory, $"language-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(pending, language);
            File.Move(pending, _path, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
