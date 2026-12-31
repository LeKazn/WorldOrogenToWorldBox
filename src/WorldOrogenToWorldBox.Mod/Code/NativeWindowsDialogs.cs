using System;
using System.IO;
using System.Runtime.InteropServices;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// Native Windows file and folder pickers using direct Win32 / Shell COM interop.
    /// Avoids System.Windows.Forms dependencies inside Unity's Mono runtime.
    /// </summary>
    public static class NativeWindowsDialogs
    {
        private const int MaxFileBufferChars = 2048;

        private const int OfnExplorer = 0x00080000;
        private const int OfnFileMustExist = 0x00001000;
        private const int OfnPathMustExist = 0x00000800;
        private const int OfnNoChangeDir = 0x00000008;

        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosPathMustExist = 0x00000800;
        private const uint FosNoChangeDir = 0x00000008;
        private const uint SigdnFileSysPath = 0x80058000;

        public static string PickFile(string title, string initialDirectory)
        {
            IntPtr fileBuffer = IntPtr.Zero;
            try
            {
                if (!IsWindows()) return null;

                fileBuffer = Marshal.AllocHGlobal(MaxFileBufferChars * 2);
                Marshal.WriteInt16(fileBuffer, 0, 0);

                var ofn = new OpenFileNameParams();
                ofn.structSize = Marshal.SizeOf(typeof(OpenFileNameParams));
                ofn.ownerHandle = GetActiveWindow();
                ofn.filterSpec = "World Orogen Exports (*.zip;*.png)\0*.zip;*.png\0ZIP Archives (*.zip)\0*.zip\0PNG Images (*.png)\0*.png\0All Files (*.*)\0*.*\0\0";
                ofn.filePath = fileBuffer;
                ofn.maxFileChars = MaxFileBufferChars;
                ofn.initialDir = Directory.Exists(initialDirectory) ? initialDirectory : null;
                ofn.dialogTitle = string.IsNullOrEmpty(title) ? "Select World Orogen Export" : title;
                ofn.flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir;

                if (GetOpenFileNameW(ref ofn))
                {
                    string selected = Marshal.PtrToStringUni(fileBuffer);
                    return string.IsNullOrWhiteSpace(selected) ? null : selected;
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Native file dialog error: " + ex.Message);
            }
            finally
            {
                if (fileBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(fileBuffer);
                }
            }
            return null;
        }

        public static string PickFolder(string title, string initialDirectory)
        {
            object rawDialog = null;
            object rawStartItem = null;
            object rawResultItem = null;

            try
            {
                if (!IsWindows()) return null;

                Type dialogType = Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"));
                if (dialogType == null) return null;

                rawDialog = Activator.CreateInstance(dialogType);
                var dialog = (IModalFolderDialog)rawDialog;

                dialog.GetOptions(out uint currentOpts);
                dialog.SetOptions(currentOpts | FosPickFolders | FosForceFileSystem | FosPathMustExist | FosNoChangeDir);

                if (!string.IsNullOrEmpty(title))
                {
                    dialog.SetTitle(title);
                }

                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    Guid itemIid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    if (SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, ref itemIid, out rawStartItem) == 0 && rawStartItem != null)
                    {
                        dialog.SetFolder((IShellItemPath)rawStartItem);
                    }
                }

                int hr = dialog.Show(GetActiveWindow());
                if (hr != 0) return null;

                dialog.GetResult(out IShellItemPath resultItem);
                rawResultItem = resultItem;
                if (resultItem == null) return null;

                resultItem.GetDisplayName(SigdnFileSysPath, out IntPtr namePtr);
                if (namePtr == IntPtr.Zero) return null;

                try
                {
                    return Marshal.PtrToStringUni(namePtr);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(namePtr);
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Native folder dialog error: " + ex.Message);
                return null;
            }
            finally
            {
                ReleaseCom(rawResultItem);
                ReleaseCom(rawStartItem);
                ReleaseCom(rawDialog);
            }
        }

        private static bool IsWindows()
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT;
        }

        private static void ReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try
                {
                    Marshal.ReleaseComObject(obj);
                }
                catch
                {
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileNameParams lpofn);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            IntPtr bindCtx,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object shellItem);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileNameParams
        {
            public int structSize;
            public IntPtr ownerHandle;
            public IntPtr instanceHandle;
            public string filterSpec;
            public IntPtr customFilter;
            public int maxCustomFilter;
            public int filterIndex;
            public IntPtr filePath;
            public int maxFileChars;
            public IntPtr fileTitle;
            public int maxFileTitleChars;
            public string initialDir;
            public string dialogTitle;
            public int flags;
            public short fileOffset;
            public short fileExtension;
            public string defaultExt;
            public IntPtr customData;
            public IntPtr hookProc;
            public string templateName;
            public IntPtr reservedPtr;
            public int reservedInt;
            public int flagsEx;
        }

        [ComImport]
        [Guid("D57C7288-D4AD-4768-BE02-9D969532D960")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IModalFolderDialog
        {
            [PreserveSig]
            int Show(IntPtr parentWindow);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItemPath folder);
            void SetFolder(IShellItemPath folder);
            void GetFolder(out IShellItemPath folder);
            void GetCurrentSelection(out IShellItemPath item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItemPath item);
        }

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemPath
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItemPath parent);
            void GetDisplayName(uint sigdnName, out IntPtr namePtr);
        }
    }
}
