using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Cora.UI
{
    /// <summary>
    /// Системний діалог «Зберегти як» / «Відкрити»: у редакторі — EditorUtility, у збірці під Windows — comdlg32
    /// (звичайне вікно провідника). На інших платформах діалогу немає — повертає null і Supported = false.
    /// Виклик блокує кадр, поки відкрите вікно (так працює й сам діалог Windows).
    /// </summary>
    public static class NativeFileDialog
    {
        public const string Extension = "cora";

        public static bool Supported
        {
            get
            {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>Шлях для збереження або null (скасовано / не підтримується).</summary>
        public static string SaveFile(string title, string defaultName)
        {
            string dir = LastDirectory();
#if UNITY_EDITOR
            string p = UnityEditor.EditorUtility.SaveFilePanel(title, dir, defaultName, Extension);
            return Remember(string.IsNullOrEmpty(p) ? null : p);
#elif UNITY_STANDALONE_WIN
            return Remember(Win32.Show(true, title, dir, defaultName));
#else
            return null;
#endif
        }

        /// <summary>Шлях файлу для відкриття або null.</summary>
        public static string OpenFile(string title)
        {
            string dir = LastDirectory();
#if UNITY_EDITOR
            string p = UnityEditor.EditorUtility.OpenFilePanelWithFilters(title, dir, new[] { "Cora preset", Extension, "Text", "txt", "All files", "*" });
            return Remember(string.IsNullOrEmpty(p) ? null : p);
#elif UNITY_STANDALONE_WIN
            return Remember(Win32.Show(false, title, dir, null));
#else
            return null;
#endif
        }

        private const string DirPrefKey = "Cora.PresetDirectory";

        private static string LastDirectory()
        {
            string d = PlayerPrefs.GetString(DirPrefKey, "");
            if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) return d;
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private static string Remember(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                string d = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(d)) { PlayerPrefs.SetString(DirPrefKey, d); PlayerPrefs.Save(); }
            }
            catch (Exception) { /* шлях дивний — просто не запам'ятовуємо */ }
            return path;
        }

#if !UNITY_EDITOR && UNITY_STANDALONE_WIN
        private static class Win32
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct OpenFileName
            {
                public int lStructSize;
                public IntPtr hwndOwner;
                public IntPtr hInstance;
                public string lpstrFilter;
                public string lpstrCustomFilter;
                public int nMaxCustFilter;
                public int nFilterIndex;
                public IntPtr lpstrFile;
                public int nMaxFile;
                public string lpstrFileTitle;
                public int nMaxFileTitle;
                public string lpstrInitialDir;
                public string lpstrTitle;
                public int Flags;
                public short nFileOffset;
                public short nFileExtension;
                public string lpstrDefExt;
                public IntPtr lCustData;
                public IntPtr lpfnHook;
                public string lpTemplateName;
                public IntPtr pvReserved;
                public int dwReserved;
                public int FlagsEx;
            }

            [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool GetSaveFileNameW(ref OpenFileName ofn);

            [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

            [DllImport("user32.dll")]
            private static extern IntPtr GetActiveWindow();

            private const int OFN_OVERWRITEPROMPT = 0x2, OFN_NOCHANGEDIR = 0x8, OFN_PATHMUSTEXIST = 0x800,
                              OFN_FILEMUSTEXIST = 0x1000, OFN_EXPLORER = 0x80000;
            private const int MaxPath = 1024;

            public static string Show(bool save, string title, string dir, string defaultName)
            {
                IntPtr buf = Marshal.AllocHGlobal(MaxPath * 2);
                try
                {
                    var init = new char[MaxPath];
                    if (!string.IsNullOrEmpty(defaultName))
                    {
                        string n = defaultName.EndsWith("." + Extension) ? defaultName : defaultName + "." + Extension;
                        n.CopyTo(0, init, 0, Mathf.Min(n.Length, MaxPath - 1));
                    }
                    Marshal.Copy(init, 0, buf, MaxPath);
                    var ofn = new OpenFileName
                    {
                        lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                        hwndOwner = GetActiveWindow(),
                        lpstrFilter = "Cora preset (*.cora)\0*.cora\0Text (*.txt)\0*.txt\0All files (*.*)\0*.*\0\0",
                        nFilterIndex = 1,
                        lpstrFile = buf,
                        nMaxFile = MaxPath,
                        lpstrInitialDir = dir,
                        lpstrTitle = title,
                        lpstrDefExt = Extension,
                        Flags = OFN_EXPLORER | OFN_NOCHANGEDIR | OFN_PATHMUSTEXIST | (save ? OFN_OVERWRITEPROMPT : OFN_FILEMUSTEXIST),
                    };
                    bool ok = save ? GetSaveFileNameW(ref ofn) : GetOpenFileNameW(ref ofn);
                    return ok ? Marshal.PtrToStringUni(buf) : null;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    return null;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }
#endif
    }
}
