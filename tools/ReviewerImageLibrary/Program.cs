using System.IO;
using System.Text.Json;
using FlyerMonkey.ImageLibrary;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: ReviewerImageLibrary <Reviewer database> <Reviewer ProductImages directory>");
    return 2;
}

try
{
    Console.WriteLine(JsonSerializer.Serialize(BackfillPreview.Read(args[0], args[1]),
        new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
{
    Console.Error.WriteLine($"Preview failed ({ex.GetType().Name}). Check the database and Reviewer archive paths.");
    return 1;
}
