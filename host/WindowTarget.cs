using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Qiyao
{
    internal sealed class WindowTarget
    {
        delegate bool EnumCallback(IntPtr window,IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback,IntPtr state);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int max);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr window,string name,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr window,string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr window,string name);

        internal readonly IntPtr Handle;
        internal readonly int ProcessId;
        internal readonly long ProcessStart;
        internal readonly string Title,Application;

        WindowTarget(IntPtr handle,int pid,long start,string title,string application){
            Handle=handle;ProcessId=pid;ProcessStart=start;Title=title;Application=application;
        }

        static WindowTarget Read(IntPtr handle){
            int pid;
            if(!IsWindow(handle)||!IsWindowVisible(handle)||GetWindowThreadProcessId(handle,out pid)==0)return null;
            var title=new StringBuilder(301);
            if(GetWindowText(handle,title,title.Capacity)==0)return null;
            try{
                using(var proc=Process.GetProcessById(pid))
                    return new WindowTarget(handle,pid,proc.StartTime.ToUniversalTime().Ticks,title.ToString(),proc.ProcessName);
            }catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}catch(System.ComponentModel.Win32Exception){return null;}
        }

        internal static List<WindowTarget> Running(int skipProcess){
            var result=new List<WindowTarget>();
            EnumWindows((window,state)=>{
                var target=Read(window);
                if(target!=null&&target.ProcessId!=skipProcess)result.Add(target);
                return result.Count<120;
            },IntPtr.Zero);
            return result;
        }

        internal string Grant(){
            string marker="Qiyao.Windows."+Guid.NewGuid().ToString("N");
            if(!SetProp(Handle,marker,new IntPtr(1)))throw new InvalidOperationException("无法授权该窗口。请选普通权限运行的应用。");
            return marker;
        }
        internal void Revoke(string marker){RemoveProp(Handle,marker);}

        internal static WindowTarget Verify(IntPtr handle,int pid,long start,string marker){
            var target=Read(handle);
            if(target==null||target.ProcessId!=pid||target.ProcessStart!=start||GetProp(handle,marker)!=new IntPtr(1))
                throw new InvalidOperationException("授权窗口已关闭或已更换，请重新授权。");
            return target;
        }

        public override string ToString(){return Title+"  ·  "+Application;}
    }
}
