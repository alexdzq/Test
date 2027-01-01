namespace PhotoCleaner.App;

/// <summary>只记住一件事：上次选的备份文件夹。</summary>
public class Settings
{
    private static string FilePath => Path.Combine(CrashLog.Folder, "backup-folder.txt");

    public virtual string BackupFolder
    {
        get
        {
            try { if (File.Exists(FilePath) && File.ReadAllText(FilePath).Trim() is { Length: > 0 } s) return s; }
            catch (IOException) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iPhone 备份");
        }
        set
        {
            try { Directory.CreateDirectory(CrashLog.Folder); File.WriteAllText(FilePath, value); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
