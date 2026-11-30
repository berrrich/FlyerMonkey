using System.IO;

namespace FlyerMonkey.ImageLibrary;

internal static class ImmutableImageFile
{
    public static void Store(string root, string key, byte[] bytes)
    {
        var path = Path.Combine(root, key);
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        for (DirectoryInfo? parent = directory; parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Version storage cannot traverse a reparse point.");
        }
        directory.Create();
        if (File.Exists(path))
        {
            VerifyExisting();
            return;
        }
        var temporary = Path.Combine(directory.FullName, $".{Guid.NewGuid():N}.tmp");
        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            catch
            {
                output.Dispose();
                File.Delete(temporary);
                throw;
            }
        }
        try
        {
            try { File.Move(temporary, path, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { VerifyExisting(); }
        }
        finally
        {
            File.Delete(temporary);
        }

        void VerifyExisting()
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new IOException("Existing version storage does not match the verified bytes.");
        }
    }
}
