namespace QobearVPN.Core.Storage;

public static class AppPaths
{
    private static readonly Lazy<string> DataDirLazy = new(() =>
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = AppContext.BaseDirectory;
        var dir = Path.Combine(baseDir, "QobearVPN");
        Directory.CreateDirectory(dir);
        return dir;
    });

    private static readonly Lazy<string> ServiceDataDirLazy = new(() =>
    {
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(common))
            common = DataDirLazy.Value;
        var dir = Path.Combine(common, "QobearVPN");
        Directory.CreateDirectory(dir);
        return dir;
    });

    public static string DataDir() => DataDirLazy.Value;
    public static string ServiceDataDir() => ServiceDataDirLazy.Value;
}
