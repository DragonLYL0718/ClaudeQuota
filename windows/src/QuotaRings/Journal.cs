using System.Diagnostics;
using System.IO;
using System.Text;

namespace QuotaRings;

/// <summary>A running record of what the widgets did and why (docking, opening, clicks, drops), written to
/// events.log next to the settings, so an odd moment can be looked up afterwards. Past 1 MB the file moves to
/// events.old.log and a new one starts.</summary>
internal static class Journal
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string File => Path.Combine(Paths.AppData, "events.log");
    private static string Old => Path.Combine(Paths.AppData, "events.old.log");

    /// <summary>Writes one line, tagged with the widget it is about (its id's first characters).</summary>
    public static void Log(Guid? widget, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {(widget is { } id ? id.ToString()[..4] : "app ")}  {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.AppData);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > MaxBytes)
                {
                    System.IO.File.Copy(File, Old, overwrite: true);
                    System.IO.File.Delete(File);
                }
                System.IO.File.AppendAllText(File, line, Encoding.UTF8);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The app's own methods that led here, nearest first, e.g. "Save ← ExpandToWindow ← OnClicked".</summary>
    public static string Callers(int skip = 1, int count = 5)
    {
        var names = new StackTrace(skip + 1).GetFrames()
            .Select(f => f.GetMethod())
            .Where(m => m?.DeclaringType?.Namespace?.StartsWith("QuotaRings") == true)
            .Select(m => m!.Name.StartsWith('<') ? m.Name.Split('>')[0].TrimStart('<') + "(lambda)" : m.Name)
            .Take(count);
        return string.Join(" ← ", names);
    }
}
