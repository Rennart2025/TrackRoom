using System.Diagnostics;
using Microsoft.VisualBasic.FileIO;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Platform.Windows;

public sealed class WindowsSystemFileOperations : ISystemFileOperations
{
    public void MoveToRecycleBin(string path, bool isDirectory)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Recycle Bin operations are supported on Windows only.");
        if (isDirectory)
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }

    public void ShowInFileManager(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("This operation is supported on Windows only.");
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }
}
