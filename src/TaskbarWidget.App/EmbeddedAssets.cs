using System;
using System.IO;
using System.Reflection;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public static class EmbeddedAssets
    {
        public static string UiDirectory
        {
            get { return Path.Combine(AppPaths.Root, "Ui"); }
        }

        public static string LoaderDirectory
        {
            get { return Path.Combine(AppPaths.Root, "Runtime"); }
        }

        public static string DeskbandDllPath
        {
            get { return Path.Combine(AppPaths.Root, "Deskband", "TaskbarWidget.Deskband.dll"); }
        }

        public static void EnsureExtracted()
        {
            Extract("TaskbarWidget.App.Ui.index.html", Path.Combine(UiDirectory, "index.html"));
            Extract("TaskbarWidget.App.Ui.style.css", Path.Combine(UiDirectory, "style.css"));
            Extract("TaskbarWidget.App.Ui.app.js", Path.Combine(UiDirectory, "app.js"));
            Extract("TaskbarWidget.WebView2Loader.dll", Path.Combine(LoaderDirectory, "WebView2Loader.dll"));
            Extract("TaskbarWidget.Deskband.dll", DeskbandDllPath);
        }

        private static void Extract(string resourceName, string targetPath)
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                using (var stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                    {
                        AppPaths.Log("missing resource: " + resourceName);
                        return;
                    }

                    var directory = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    byte[] content;
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        content = memory.ToArray();
                    }

                    if (File.Exists(targetPath))
                    {
                        var existing = File.ReadAllBytes(targetPath);
                        if (existing.Length == content.Length && BytesEqual(existing, content))
                        {
                            return;
                        }
                    }

                    File.WriteAllBytes(targetPath, content);
                }
            }
            catch (Exception ex)
            {
                // Deskband DLL can be locked by explorer while it is loaded. Keep the old file and
                // continue; registration still points at the same path.
                AppPaths.Log("extract failed: " + targetPath + " -> " + ex.Message);
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            for (var i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
