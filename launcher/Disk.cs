namespace MKVSDCLauncher;

/// <summary>Moving and deleting with patience: antivirus programs hold new files for a moment.</summary>
public static class Disk
{
    static void Try(Action a)
    {
        for (int i = 0; ; i++)
        {
            try { a(); return; }
            catch (Exception ex) when (i < 15 && ex is (IOException or UnauthorizedAccessException) && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(200); }
        }
    }

    public static void Move(string from, string to, bool replace = false) => Try(() => File.Move(from, to, replace));
    public static void MoveFolder(string from, string to) => Try(() => Directory.Move(from, to));
    public static void DeleteFolder(string dir) => Try(() => { if (Directory.Exists(dir)) Directory.Delete(dir, true); });
}
