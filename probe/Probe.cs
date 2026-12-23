// Temporary experiment: can a notification's contents be copied while it is hidden?
using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.IO;
using System.Runtime.InteropServices; using System.Text; using System.Threading; using System.Windows.Automation; using System.Windows.Forms;
static class Probe {
 delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder t,int m);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder t,int m);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out RECT r);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string c,string t);
 [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);
 [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int i);
 [DllImport("user32.dll",SetLastError=true)] static extern int SetWindowLong(IntPtr h,int i,int v);
 [DllImport("user32.dll",SetLastError=true)] static extern bool SetLayeredWindowAttributes(IntPtr h,uint k,byte a,uint f);
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int a,out int v,int s);
 [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
 [StructLayout(LayoutKind.Sequential)] struct RECT{public int L,T,R,B;}
 static void Dump(string name, Bitmap b){ using(MemoryStream m=new MemoryStream()){ b.Save(m,ImageFormat.Png); string s=Convert.ToBase64String(m.ToArray()); for(int i=0;i<s.Length;i+=4000) Console.WriteLine("IMG "+name+" "+s.Substring(i,Math.Min(4000,s.Length-i))); } }
 static Bitmap Screen_(Rectangle r){ Bitmap b=new Bitmap(r.Width,r.Height,PixelFormat.Format24bppRgb); using(Graphics g=Graphics.FromImage(b)) g.CopyFromScreen(r.Location,Point.Empty,r.Size); return b; }
 static Bitmap Print(IntPtr h,Rectangle r,uint f){ Bitmap b=new Bitmap(r.Width,r.Height,PixelFormat.Format32bppArgb); using(Graphics g=Graphics.FromImage(b)){ IntPtr dc=g.GetHdc(); bool ok=PrintWindow(h,dc,f); g.ReleaseHdc(dc); Console.WriteLine("PrintWindow "+f+" "+ok);} return b; }
 static void Wait(int ms){ int t=Environment.TickCount; while(Environment.TickCount-t<ms){ Application.DoEvents(); Thread.Sleep(10);} }
 [STAThread] static void Main(){
  SetProcessDpiAwarenessContext(new IntPtr(-4)); Console.WriteLine(Environment.OSVersion+" "+Screen.PrimaryScreen.Bounds);
  NotifyIcon n=new NotifyIcon(); n.Icon=SystemIcons.Information; n.Text="Probe"; n.Visible=true; Wait(1500);
  n.ShowBalloonTip(20000,"Test title","This is the body of the test notification",ToolTipIcon.Info);
  IntPtr h=IntPtr.Zero; for(int i=0;i<60;i++){ Wait(200); h=FindWindow("Windows.UI.Core.CoreWindow","New notification"); if(h!=IntPtr.Zero&&IsWindowVisible(h)) break; }
  Wait(1500);
  EnumWindows(delegate(IntPtr w,IntPtr l){ StringBuilder c=new StringBuilder(200),t=new StringBuilder(200); GetClassName(w,c,200); GetWindowText(w,t,200); if(IsWindowVisible(w)){ int k; DwmGetWindowAttribute(w,14,out k,4); RECT q; GetWindowRect(w,out q); Console.WriteLine("WIN "+c+" | "+t+" cloak="+k+" "+q.L+","+q.T+" "+(q.R-q.L)+"x"+(q.B-q.T)); } return true; },IntPtr.Zero);
  Rectangle all=Screen.PrimaryScreen.Bounds; Rectangle right=new Rectangle(all.Right-500,all.Bottom-350,500,350); Dump("screen",Screen_(right));
  if(h==IntPtr.Zero){ Console.WriteLine("NO TOAST"); n.Visible=false; return; }
  RECT z; GetWindowRect(h,out z); Rectangle r=Rectangle.FromLTRB(z.L,z.T,z.R,z.B);
  try{ foreach(AutomationElement e in AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition)){ System.Windows.Rect b=e.Current.BoundingRectangle; Console.WriteLine("UIA "+e.Current.ControlType.ProgrammaticName+" id="+e.Current.AutomationId+" name="+e.Current.Name+" "+b); } }catch(Exception x){Console.WriteLine(x);}
  Dump("print2",Print(h,r,2));
  Console.WriteLine("exstyle "+GetWindowLong(h,-20).ToString("x"));
  SetWindowLong(h,-20,GetWindowLong(h,-20)|0x80000); Console.WriteLine("setlong err "+Marshal.GetLastWin32Error()+" now "+GetWindowLong(h,-20).ToString("x"));
  Console.WriteLine("alpha "+SetLayeredWindowAttributes(h,0,1,2)); Wait(500);
  Dump("screenhidden",Screen_(r)); Dump("printhidden",Print(h,r,2));
  SetLayeredWindowAttributes(h,0,255,2); n.Visible=false; }
}
