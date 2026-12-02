using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace TaskbarWidget.Deskband
{
    internal static class BandConstants
    {
        public const string Clsid = "7E9C2B4A-5D31-4A8E-9B6F-2C1D8A7F3E01";
        public static readonly Guid ClsidGuid = new Guid(Clsid);
        public const string IpcPipeName = "TaskbarWidget.Ipc";
        public const string AppExeName = "TaskbarWidget.exe";

        // DESKBANDINFO.dwMask
        public const uint DBIM_MINSIZE = 0x0001;
        public const uint DBIM_MAXSIZE = 0x0002;
        public const uint DBIM_INTEGRAL = 0x0004;
        public const uint DBIM_ACTUAL = 0x0008;
        public const uint DBIM_TITLE = 0x0010;
        public const uint DBIM_MODEFLAGS = 0x0020;

        // DESKBANDINFO.dwModeFlags
        public const uint DBIMF_NORMAL = 0x0000;
        public const uint DBIMF_VARIABLEHEIGHT = 0x0008;
        public const uint DBIMF_NOGRIPPER = 0x0200;

        public const int E_NOTIMPL = unchecked((int)0x80004001);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;

        public POINT(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DESKBANDINFO
    {
        public uint dwMask;
        public POINT ptMinSize;
        public POINT ptMaxSize;
        public POINT ptIntegral;
        public POINT ptActual;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 255)]
        public string wszTitle;

        public uint dwModeFlags;
        public uint crBkgnd;
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("EB0FE172-1A3A-11D0-89B3-00A0C90A90AC")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDeskBand
    {
        [PreserveSig]
        int GetWindow(out IntPtr phwnd);

        [PreserveSig]
        int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);

        [PreserveSig]
        int ShowDW([MarshalAs(UnmanagedType.Bool)] bool bShow);

        [PreserveSig]
        int CloseDW(uint dwReserved);

        [PreserveSig]
        int ResizeBorderDW(IntPtr prcBorder, [MarshalAs(UnmanagedType.IUnknown)] object punkToolbarSite, [MarshalAs(UnmanagedType.Bool)] bool fReserved);

        [PreserveSig]
        int GetBandInfo(uint dwBandID, uint dwViewMode, ref DESKBANDINFO pdbi);
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IObjectWithSite
    {
        void SetSite([MarshalAs(UnmanagedType.IUnknown)] object pUnkSite);

        void GetSite(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvSite);
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("00000109-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPersistStream
    {
        void GetClassID(out Guid pClassID);

        [PreserveSig]
        int IsDirty();

        void Load(IStream pStm);

        void Save(IStream pStm, [MarshalAs(UnmanagedType.Bool)] bool fClearDirty);

        void GetSizeMax(out long pcbSize);
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("68284FA0-C1A7-11D0-8B5C-00C04FB9603F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInputObject
    {
        [PreserveSig]
        int UIActivateIO([MarshalAs(UnmanagedType.Bool)] bool fActivate, IntPtr pMsg);

        [PreserveSig]
        int HasFocusIO();

        [PreserveSig]
        int TranslateAcceleratorIO(IntPtr pMsg);
    }

    [ComVisible(true)]
    [Guid(BandConstants.Clsid)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class DeskBand : IDeskBand, IObjectWithSite, IPersistStream, IInputObject, IDisposable
    {
        private readonly StripControl _control;
        private object _site;
        private bool _disposed;

        public DeskBand()
        {
            _control = new StripControl();
        }

        public int GetWindow(out IntPtr phwnd)
        {
            phwnd = _control.Handle;
            return 0;
        }

        public int ContextSensitiveHelp(bool fEnterMode)
        {
            return 1; // S_FALSE
        }

        public int ShowDW(bool bShow)
        {
            if (_disposed)
            {
                return 0;
            }

            _control.Visible = bShow;
            if (bShow)
            {
                _control.Invalidate();
            }

            return 0;
        }

        public int CloseDW(uint dwReserved)
        {
            Dispose();
            return 0;
        }

        public int ResizeBorderDW(IntPtr prcBorder, object punkToolbarSite, bool fReserved)
        {
            return BandConstants.E_NOTIMPL;
        }

        public int GetBandInfo(uint dwBandID, uint dwViewMode, ref DESKBANDINFO pdbi)
        {
            const uint mask = BandConstants.DBIM_MINSIZE | BandConstants.DBIM_MAXSIZE | BandConstants.DBIM_ACTUAL |
                              BandConstants.DBIM_TITLE | BandConstants.DBIM_MODEFLAGS;

            if ((pdbi.dwMask & BandConstants.DBIM_MINSIZE) != 0)
            {
                pdbi.ptMinSize = new POINT(180, 24);
            }

            if ((pdbi.dwMask & BandConstants.DBIM_MAXSIZE) != 0)
            {
                pdbi.ptMaxSize = new POINT(3200, 64);
            }

            if ((pdbi.dwMask & BandConstants.DBIM_ACTUAL) != 0)
            {
                pdbi.ptActual = new POINT(460, 40);
            }

            if ((pdbi.dwMask & BandConstants.DBIM_TITLE) != 0)
            {
                pdbi.wszTitle = "TaskbarWidget";
            }

            if ((pdbi.dwMask & BandConstants.DBIM_MODEFLAGS) != 0)
            {
                pdbi.dwModeFlags = BandConstants.DBIMF_NORMAL | BandConstants.DBIMF_VARIABLEHEIGHT | BandConstants.DBIMF_NOGRIPPER;
            }

            pdbi.dwMask = mask;
            return 0;
        }

        public void SetSite(object pUnkSite)
        {
            _site = pUnkSite;
        }

        public void GetSite(ref Guid riid, out object ppvSite)
        {
            if (_site == null)
            {
                ppvSite = null;
                Marshal.ThrowExceptionForHR(unchecked((int)0x80004005)); // E_FAIL
            }

            ppvSite = _site;
        }

        public void GetClassID(out Guid pClassID)
        {
            pClassID = BandConstants.ClsidGuid;
        }

        public int IsDirty()
        {
            return 1; // S_FALSE
        }

        public void Load(IStream pStm)
        {
            // No persisted state.
        }

        public void Save(IStream pStm, bool fClearDirty)
        {
            // No persisted state.
        }

        public void GetSizeMax(out long pcbSize)
        {
            pcbSize = 0;
        }

        public int UIActivateIO(bool fActivate, IntPtr pMsg)
        {
            return 0;
        }

        public int HasFocusIO()
        {
            return _control.ContainsFocus ? 0 : 1;
        }

        public int TranslateAcceleratorIO(IntPtr pMsg)
        {
            return 1; // S_FALSE
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _control.Dispose();
        }
    }

    internal static class PanelLauncher
    {
        public static void Toggle()
        {
            if (TrySend("toggle"))
            {
                return;
            }

            var exe = FindAppExe();
            if (exe == null)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(exe, "--panel") { UseShellExecute = true });
            }
            catch
            {
                // ignored
            }
        }

        private static bool TrySend(string command)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", BandConstants.IpcPipeName, PipeDirection.Out))
                {
                    client.Connect(400);
                    using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string FindAppExe()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\TaskbarWidget"))
                {
                    if (key?.GetValue("AppPath") is string configured && File.Exists(configured))
                    {
                        return configured;
                    }
                }
            }
            catch
            {
                // ignored
            }

            var baseDir = Path.GetDirectoryName(typeof(DeskBand).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new[]
            {
                Path.Combine(baseDir, BandConstants.AppExeName),
                Path.Combine(baseDir, "..", BandConstants.AppExeName),
                Path.Combine(baseDir, "..", "App", "TaskbarWidget.App.exe"),
                Path.Combine(baseDir, "TaskbarWidget.App.exe")
            };

            foreach (var candidate in candidates)
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(full))
                {
                    return full;
                }
            }

            return null;
        }
    }
}
