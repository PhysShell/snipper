using System.Diagnostics;

namespace Snipper.VisualStudio
{
    internal static class SnipperProcess
    {
        public static Process Start(string serverPath)
        {
            var info = new ProcessStartInfo(serverPath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            return Process.Start(info)!;
        }
    }
}
