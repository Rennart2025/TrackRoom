using System.Diagnostics;

namespace Rennart.TrackRoom.Launcher;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var dataDirectory = Path.Combine(AppContext.BaseDirectory, "data");
        var application = Path.Combine(dataDirectory, "Rennart.TrackRoom.Desktop.exe");
        if (!File.Exists(application)) return 2;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = application,
                WorkingDirectory = dataDirectory,
                UseShellExecute = true
            };
            foreach (var argument in args) startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            return process is null ? 1 : 0;
        }
        catch
        {
            return 1;
        }
    }
}
