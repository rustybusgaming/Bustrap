using System;
using System.IO;

namespace Bustrap.Tests
{
    /// <summary>A scratch folder that is gone again after the test.</summary>
    internal sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "BustrapTests", Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string Write(string relativePath, string contents = "x")
        {
            string full = Combine(relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, contents);
            return full;
        }

        public string Combine(string relativePath) =>
            System.IO.Path.Combine(Path, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));

        public bool Exists(string relativePath) => File.Exists(Combine(relativePath));

        public string Read(string relativePath) => File.ReadAllText(Combine(relativePath));

        public void Dispose()
        {
            foreach (string file in Directory.GetFiles(Path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(Path, true);
        }
    }
}
