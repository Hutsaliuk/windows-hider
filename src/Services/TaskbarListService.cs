using System;
using System.Runtime.InteropServices;

namespace WindowsHider.Services
{
    public static class TaskbarListService
    {
        private static readonly Guid ClsidTaskbarList = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090");

        public static bool DeleteTab(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            ITaskbarList taskbarList = null;
            try
            {
                taskbarList = CreateInitializedTaskbarList();
                if (taskbarList == null)
                {
                    return false;
                }
                return taskbarList.DeleteTab(hwnd) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (taskbarList != null)
                {
                    Marshal.ReleaseComObject(taskbarList);
                }
            }
        }

        public static bool AddTab(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            ITaskbarList taskbarList = null;
            try
            {
                taskbarList = CreateInitializedTaskbarList();
                if (taskbarList == null)
                {
                    return false;
                }
                return taskbarList.AddTab(hwnd) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (taskbarList != null)
                {
                    Marshal.ReleaseComObject(taskbarList);
                }
            }
        }

        private static ITaskbarList CreateInitializedTaskbarList()
        {
            Type t = Type.GetTypeFromCLSID(ClsidTaskbarList);
            if (t == null)
            {
                return null;
            }

            ITaskbarList list = Activator.CreateInstance(t) as ITaskbarList;
            if (list == null)
            {
                return null;
            }

            list.HrInit();
            return list;
        }

        [ComImport]
        [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            [PreserveSig]
            int HrInit();

            [PreserveSig]
            int AddTab(IntPtr hwnd);

            [PreserveSig]
            int DeleteTab(IntPtr hwnd);

            [PreserveSig]
            int ActivateTab(IntPtr hwnd);

            [PreserveSig]
            int SetActiveAlt(IntPtr hwnd);
        }
    }
}
