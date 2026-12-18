using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public static class ShellViewService
    {
        private static readonly Guid ClsidImmersiveShell = new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239");
        private static readonly Guid IidIApplicationViewCollection = new Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5");
        private static readonly Guid ClsidVirtualDesktopManagerInternal = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        private static readonly Guid IidVirtualDesktopManagerInternal24H2 = new Guid("53F5CA0B-158F-4124-900C-057158060B27");

        private const int AdjacentDesktopLeft = 3;
        private const int AdjacentDesktopRight = 4;

        public static IntPtr FindAssociatedCoreWindow(IntPtr frameHwnd)
        {
            if (frameHwnd == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            IntPtr foundChild = IntPtr.Zero;
            NativeMethods.EnumChildWindows(frameHwnd, delegate(IntPtr childHwnd, IntPtr lParam)
            {
                string cls = NativeMethods.GetWindowClassName(childHwnd);
                if (string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                {
                    foundChild = childHwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (foundChild != IntPtr.Zero)
            {
                return foundChild;
            }

            string title = NativeMethods.GetWindowTitle(frameHwnd);
            if (!string.IsNullOrEmpty(title))
            {
                IntPtr topCore = NativeMethods.FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Windows.UI.Core.CoreWindow", title);
                if (topCore != IntPtr.Zero)
                {
                    return topCore;
                }
            }

            return IntPtr.Zero;
        }

        public static bool TryHideUwpFrame(
            IntPtr frameHwnd,
            out IntPtr coreHwnd,
            out Guid originalDesktopId,
            out bool movedDesktop,
            ref Guid createdParkingDesktopId)
        {
            coreHwnd = IntPtr.Zero;
            originalDesktopId = Guid.Empty;
            movedDesktop = false;

            if (frameHwnd == IntPtr.Zero)
            {
                return false;
            }

            coreHwnd = FindAssociatedCoreWindow(frameHwnd);

            object shell = null;
            object viewCollObj = null;
            IApplicationView frameView = null;
            IApplicationView coreView = null;
            object vdmObj = null;
            IVirtualDesktopManagerInternal24H2 vdm = null;
            IVirtualDesktop currentDesktop = null;
            IVirtualDesktop parkingDesktop = null;

            try
            {
                if (!TryGetShellCollection(out shell, out viewCollObj))
                {
                    return false;
                }

                IApplicationViewCollection coll = viewCollObj as IApplicationViewCollection;
                if (coll == null || coll.GetViewForHwnd(frameHwnd, out frameView) != 0 || frameView == null)
                {
                    return false;
                }

                if (coreHwnd != IntPtr.Zero)
                {
                    IApplicationView tempCoreView;
                    if (coll.GetViewForHwnd(coreHwnd, out tempCoreView) == 0)
                    {
                        coreView = tempCoreView;
                    }
                }

                IServiceProviderCom sp = shell as IServiceProviderCom;
                if (sp != null)
                {
                    Guid sid = ClsidVirtualDesktopManagerInternal;
                    Guid iid = IidVirtualDesktopManagerInternal24H2;
                    if (sp.QueryService(ref sid, ref iid, out vdmObj) == 0 && vdmObj != null)
                    {
                        vdm = vdmObj as IVirtualDesktopManagerInternal24H2;
                    }
                }

                if (vdm != null)
                {
                    if (frameView.GetVirtualDesktopId(out originalDesktopId) != 0 || originalDesktopId == Guid.Empty)
                    {
                        if (vdm.GetCurrentDesktop(out currentDesktop) == 0 && currentDesktop != null)
                        {
                            currentDesktop.GetId(out originalDesktopId);
                        }
                    }

                    if (currentDesktop == null)
                    {
                        vdm.GetCurrentDesktop(out currentDesktop);
                    }

                    parkingDesktop = AcquireParkingDesktop(vdm, currentDesktop, originalDesktopId, ref createdParkingDesktopId);
                    if (parkingDesktop != null)
                    {
                        // Variant B: MoveViewToDesktop + SetCloak(1, 2) WITHOUT SetShowInSwitchers(0) or SetVirtualDesktopId
                        int hrMove = vdm.MoveViewToDesktop(frameView, parkingDesktop);
                        if (hrMove == 0)
                        {
                            movedDesktop = true;
                            frameView.SetCloak(1, 2);
                            if (coreView != null)
                            {
                                coreView.SetCloak(1, 2);
                            }
                            TaskbarListService.DeleteTab(frameHwnd);
                            return true;
                        }
                    }
                }

                // Fallback for OS builds without matching IVirtualDesktopManagerInternal vtable
                frameView.SetShowInSwitchers(0);
                frameView.SetCloak(1, 2);
                if (!WindowEnumerator.IsCloakedWindow(frameHwnd))
                {
                    frameView.SetCloak(2, 2);
                }
                if (coreView != null)
                {
                    coreView.SetShowInSwitchers(0);
                    coreView.SetCloak(1, 2);
                }
                TaskbarListService.DeleteTab(frameHwnd);
                return WindowEnumerator.IsCloakedWindow(frameHwnd);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (parkingDesktop != null) Marshal.ReleaseComObject(parkingDesktop);
                if (currentDesktop != null) Marshal.ReleaseComObject(currentDesktop);
                if (vdmObj != null) Marshal.ReleaseComObject(vdmObj);
                if (coreView != null) Marshal.ReleaseComObject(coreView);
                if (frameView != null) Marshal.ReleaseComObject(frameView);
                if (viewCollObj != null) Marshal.ReleaseComObject(viewCollObj);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        public static bool TryRestoreUwpFrame(
            IntPtr frameHwnd,
            IntPtr coreHwnd,
            Guid originalDesktopId,
            bool movedDesktop)
        {
            if (frameHwnd == IntPtr.Zero)
            {
                return false;
            }

            if (coreHwnd == IntPtr.Zero || !NativeMethods.IsWindow(coreHwnd))
            {
                coreHwnd = FindAssociatedCoreWindow(frameHwnd);
            }

            object shell = null;
            object viewCollObj = null;
            IApplicationView frameView = null;
            IApplicationView coreView = null;
            object vdmObj = null;
            IVirtualDesktopManagerInternal24H2 vdm = null;
            IVirtualDesktop targetDesktop = null;

            try
            {
                if (!TryGetShellCollection(out shell, out viewCollObj))
                {
                    return false;
                }

                IApplicationViewCollection coll = viewCollObj as IApplicationViewCollection;
                if (coll == null || coll.GetViewForHwnd(frameHwnd, out frameView) != 0 || frameView == null)
                {
                    return false;
                }

                if (coreHwnd != IntPtr.Zero && NativeMethods.IsWindow(coreHwnd))
                {
                    IApplicationView tempCoreView;
                    if (coll.GetViewForHwnd(coreHwnd, out tempCoreView) == 0)
                    {
                        coreView = tempCoreView;
                    }
                }

                if (coreView != null)
                {
                    coreView.SetCloak(1, 0);
                    coreView.SetCloak(2, 0);
                    coreView.SetCloak(0, 0);
                    int coreSw;
                    if (coreView.GetShowInSwitchers(out coreSw) == 0 && coreSw == 0)
                    {
                        coreView.SetShowInSwitchers(1);
                    }
                }

                frameView.SetCloak(1, 0);
                frameView.SetCloak(2, 0);
                frameView.SetCloak(0, 0);
                int frameSw;
                if (frameView.GetShowInSwitchers(out frameSw) == 0 && frameSw == 0)
                {
                    frameView.SetShowInSwitchers(1);
                }

                if (movedDesktop || originalDesktopId != Guid.Empty)
                {
                    IServiceProviderCom sp = shell as IServiceProviderCom;
                    if (sp != null)
                    {
                        Guid sid = ClsidVirtualDesktopManagerInternal;
                        Guid iid = IidVirtualDesktopManagerInternal24H2;
                        if (sp.QueryService(ref sid, ref iid, out vdmObj) == 0 && vdmObj != null)
                        {
                            vdm = vdmObj as IVirtualDesktopManagerInternal24H2;
                        }
                    }

                    if (vdm != null)
                    {
                        // Prefer active desktop on restore so hidden UWP windows reappear where the user currently is
                        if (vdm.GetCurrentDesktop(out targetDesktop) != 0 || targetDesktop == null)
                        {
                            if (originalDesktopId != Guid.Empty)
                            {
                                vdm.FindDesktop(ref originalDesktopId, out targetDesktop);
                            }
                        }

                        if (targetDesktop != null)
                        {
                            vdm.MoveViewToDesktop(frameView, targetDesktop);
                        }
                    }
                }

                TaskbarListService.AddTab(frameHwnd);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (targetDesktop != null) Marshal.ReleaseComObject(targetDesktop);
                if (vdmObj != null) Marshal.ReleaseComObject(vdmObj);
                if (coreView != null) Marshal.ReleaseComObject(coreView);
                if (frameView != null) Marshal.ReleaseComObject(frameView);
                if (viewCollObj != null) Marshal.ReleaseComObject(viewCollObj);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        public static void TryCleanupParkingDesktop(ref Guid createdParkingDesktopId)
        {
            if (createdParkingDesktopId == Guid.Empty)
            {
                return;
            }

            object shell = null;
            object vdmObj = null;
            IVirtualDesktop parkingDesktop = null;
            IVirtualDesktop fallbackDesktop = null;
            IVirtualDesktop currentDesktop = null;

            try
            {
                Type shellType = Type.GetTypeFromCLSID(ClsidImmersiveShell);
                if (shellType == null)
                {
                    return;
                }

                shell = Activator.CreateInstance(shellType);
                IServiceProviderCom sp = shell as IServiceProviderCom;
                if (sp == null)
                {
                    return;
                }

                Guid sid = ClsidVirtualDesktopManagerInternal;
                Guid iid = IidVirtualDesktopManagerInternal24H2;
                if (sp.QueryService(ref sid, ref iid, out vdmObj) != 0 || vdmObj == null)
                {
                    return;
                }

                IVirtualDesktopManagerInternal24H2 vdm = vdmObj as IVirtualDesktopManagerInternal24H2;
                if (vdm == null)
                {
                    return;
                }

                Guid parkingId = createdParkingDesktopId;
                if (vdm.FindDesktop(ref parkingId, out parkingDesktop) != 0 || parkingDesktop == null)
                {
                    createdParkingDesktopId = Guid.Empty;
                    return;
                }

                if (vdm.GetCurrentDesktop(out currentDesktop) == 0 && currentDesktop != null)
                {
                    Guid curId;
                    if (currentDesktop.GetId(out curId) == 0 && curId != parkingId)
                    {
                        fallbackDesktop = currentDesktop;
                        currentDesktop = null;
                    }
                }

                if (fallbackDesktop == null)
                {
                    if (vdm.GetAdjacentDesktop(parkingDesktop, AdjacentDesktopLeft, out fallbackDesktop) != 0 || fallbackDesktop == null)
                    {
                        vdm.GetAdjacentDesktop(parkingDesktop, AdjacentDesktopRight, out fallbackDesktop);
                    }
                }

                if (fallbackDesktop != null)
                {
                    vdm.RemoveDesktop(parkingDesktop, fallbackDesktop);
                    createdParkingDesktopId = Guid.Empty;
                }
            }
            catch
            {
            }
            finally
            {
                if (currentDesktop != null) Marshal.ReleaseComObject(currentDesktop);
                if (fallbackDesktop != null) Marshal.ReleaseComObject(fallbackDesktop);
                if (parkingDesktop != null) Marshal.ReleaseComObject(parkingDesktop);
                if (vdmObj != null) Marshal.ReleaseComObject(vdmObj);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        public static void TryActivateView(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            object shell = null;
            object viewCollObj = null;
            IApplicationView view = null;

            try
            {
                if (!TryGetViewForHwnd(hwnd, out shell, out viewCollObj, out view))
                {
                    return;
                }

                view.SwitchTo();
                view.SetFocus();
            }
            catch
            {
            }
            finally
            {
                if (view != null) Marshal.ReleaseComObject(view);
                if (viewCollObj != null) Marshal.ReleaseComObject(viewCollObj);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        private static IVirtualDesktop AcquireParkingDesktop(
            IVirtualDesktopManagerInternal24H2 vdm,
            IVirtualDesktop currentDesktop,
            Guid currentDesktopId,
            ref Guid createdParkingDesktopId)
        {
            IVirtualDesktop candidate = null;

            if (createdParkingDesktopId != Guid.Empty && createdParkingDesktopId != currentDesktopId)
            {
                Guid existingId = createdParkingDesktopId;
                if (vdm.FindDesktop(ref existingId, out candidate) == 0 && candidate != null)
                {
                    return candidate;
                }
                createdParkingDesktopId = Guid.Empty;
            }

            if (currentDesktop != null)
            {
                if (vdm.GetAdjacentDesktop(currentDesktop, AdjacentDesktopRight, out candidate) == 0 && candidate != null)
                {
                    return candidate;
                }
                if (vdm.GetAdjacentDesktop(currentDesktop, AdjacentDesktopLeft, out candidate) == 0 && candidate != null)
                {
                    return candidate;
                }
            }

            List<Guid> regIds = ReadDesktopIdsFromRegistry();
            for (int i = 0; i < regIds.Count; i++)
            {
                Guid regId = regIds[i];
                if (regId != Guid.Empty && regId != currentDesktopId)
                {
                    if (vdm.FindDesktop(ref regId, out candidate) == 0 && candidate != null)
                    {
                        return candidate;
                    }
                }
            }

            if (vdm.CreateDesktop(out candidate) == 0 && candidate != null)
            {
                Guid newId;
                if (candidate.GetId(out newId) == 0 && newId != Guid.Empty && newId != currentDesktopId)
                {
                    createdParkingDesktopId = newId;
                    return candidate;
                }
                Marshal.ReleaseComObject(candidate);
            }

            return null;
        }

        private static List<Guid> ReadDesktopIdsFromRegistry()
        {
            List<Guid> result = new List<Guid>();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops", false))
                {
                    if (key == null)
                    {
                        return result;
                    }

                    byte[] raw = key.GetValue("VirtualDesktopIDs") as byte[];
                    if (raw == null || raw.Length < 16)
                    {
                        return result;
                    }

                    int count = raw.Length / 16;
                    for (int i = 0; i < count; i++)
                    {
                        byte[] slice = new byte[16];
                        Buffer.BlockCopy(raw, i * 16, slice, 0, 16);
                        result.Add(new Guid(slice));
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        private static bool TryGetShellCollection(out object shellObj, out object viewCollObj)
        {
            shellObj = null;
            viewCollObj = null;

            Type shellType = Type.GetTypeFromCLSID(ClsidImmersiveShell);
            if (shellType == null)
            {
                return false;
            }

            shellObj = Activator.CreateInstance(shellType);
            IServiceProviderCom sp = shellObj as IServiceProviderCom;
            if (sp == null)
            {
                return false;
            }

            Guid sid = IidIApplicationViewCollection;
            Guid iid = IidIApplicationViewCollection;
            if (sp.QueryService(ref sid, ref iid, out viewCollObj) != 0 || viewCollObj == null)
            {
                return false;
            }

            return true;
        }

        private static bool TryGetViewForHwnd(
            IntPtr hwnd,
            out object shellObj,
            out object viewCollObj,
            out IApplicationView view)
        {
            view = null;
            if (!TryGetShellCollection(out shellObj, out viewCollObj))
            {
                return false;
            }

            IApplicationViewCollection coll = viewCollObj as IApplicationViewCollection;
            if (coll == null)
            {
                return false;
            }

            if (coll.GetViewForHwnd(hwnd, out view) != 0 || view == null)
            {
                return false;
            }

            return true;
        }

        [ComImport]
        [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProviderCom
        {
            [PreserveSig]
            int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
        }

        [ComImport]
        [Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationViewCollection
        {
            [PreserveSig]
            int GetViews([MarshalAs(UnmanagedType.IUnknown)] out object array);

            [PreserveSig]
            int GetViewsByZOrder([MarshalAs(UnmanagedType.IUnknown)] out object array);

            [PreserveSig]
            int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.IUnknown)] out object array);

            [PreserveSig]
            int GetViewForHwnd(IntPtr hwnd, out IApplicationView view);
        }

        [ComImport]
        [Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationView
        {
            [PreserveSig]
            int GetIids(out uint iidCount, out IntPtr iids);

            [PreserveSig]
            int GetRuntimeClassName(out IntPtr className);

            [PreserveSig]
            int GetTrustLevel(out int trustLevel);

            [PreserveSig]
            int SetFocus();

            [PreserveSig]
            int SwitchTo();

            [PreserveSig]
            int TryInvokeBack(IntPtr callback);

            [PreserveSig]
            int GetThumbnailWindow(out IntPtr hwnd);

            [PreserveSig]
            int GetMonitor(out IntPtr immersiveMonitor);

            [PreserveSig]
            int GetVisibility(out int visibility);

            [PreserveSig]
            int SetCloak(int cloakType, int flags);

            [PreserveSig]
            int GetPosition(ref Guid guid, out IntPtr position);

            [PreserveSig]
            int SetPosition(IntPtr position);

            [PreserveSig]
            int InsertAfterWindow(IntPtr hwnd);

            [PreserveSig]
            int GetExtendedFramePosition(out NativeMethods.RECT rect);

            [PreserveSig]
            int GetAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] out string id);

            [PreserveSig]
            int SetAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id);

            [PreserveSig]
            int IsEqualByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out int isEqual);

            [PreserveSig]
            int GetViewState(out uint state);

            [PreserveSig]
            int SetViewState(uint state);

            [PreserveSig]
            int GetNeediness(out int neediness);

            [PreserveSig]
            int GetLastActivationTimestamp(out ulong timestamp);

            [PreserveSig]
            int SetLastActivationTimestamp(ulong timestamp);

            [PreserveSig]
            int GetVirtualDesktopId(out Guid guid);

            [PreserveSig]
            int SetVirtualDesktopId(ref Guid guid);

            [PreserveSig]
            int GetShowInSwitchers(out int flag);

            [PreserveSig]
            int SetShowInSwitchers(int flag);
        }

        [ComImport]
        [Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktop
        {
            [PreserveSig]
            int IsViewVisible([MarshalAs(UnmanagedType.IUnknown)] object view, out int visible);

            [PreserveSig]
            int GetId(out Guid guid);
        }

        [ComImport]
        [Guid("53F5CA0B-158F-4124-900C-057158060B27")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManagerInternal24H2
        {
            [PreserveSig]
            int GetCount(out int count);

            [PreserveSig]
            int MoveViewToDesktop([MarshalAs(UnmanagedType.IUnknown)] object view, IVirtualDesktop desktop);

            [PreserveSig]
            int CanViewMoveDesktops([MarshalAs(UnmanagedType.IUnknown)] object view, out int canMove);

            [PreserveSig]
            int GetCurrentDesktop(out IVirtualDesktop desktop);

            [PreserveSig]
            int GetDesktops([MarshalAs(UnmanagedType.IUnknown)] out object desktops);

            [PreserveSig]
            int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop);

            [PreserveSig]
            int SwitchDesktop(IVirtualDesktop desktop);

            [PreserveSig]
            int SwitchDesktopAndMoveForegroundView(IVirtualDesktop desktop);

            [PreserveSig]
            int CreateDesktop(out IVirtualDesktop desktop);

            [PreserveSig]
            int MoveDesktop(IVirtualDesktop desktop, int nIndex);

            [PreserveSig]
            int RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);

            [PreserveSig]
            int FindDesktop(ref Guid desktopId, out IVirtualDesktop desktop);
        }
    }
}
