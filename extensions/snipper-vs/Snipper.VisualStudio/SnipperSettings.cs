using System;
using System.IO;

namespace Snipper.VisualStudio
{
    /// <summary>The options the server is started with; a change restarts it.</summary>
    internal sealed class SnipperSettings : IEquatable<SnipperSettings>
    {
        public SnipperSettings(string? serverPath, string? userSnippetsFolder)
        {
            ServerPath = string.IsNullOrWhiteSpace(serverPath) ? null : serverPath;
            UserSnippetsFolder = string.IsNullOrWhiteSpace(userSnippetsFolder) ? DefaultUserSnippetsFolder : userSnippetsFolder!;
        }

        public static string DefaultUserSnippetsFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snipper", "snippets");

        public string? ServerPath { get; }

        public string UserSnippetsFolder { get; }

        public bool Equals(SnipperSettings? other) =>
            other != null
            && string.Equals(ServerPath, other.ServerPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(UserSnippetsFolder, other.UserSnippetsFolder, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) => Equals(obj as SnipperSettings);

        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(UserSnippetsFolder);
    }
}
