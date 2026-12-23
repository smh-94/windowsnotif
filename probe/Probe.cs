// Temporary: runs the real app against real notifications and prints pictures of the result.
using System; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.IO; using System.Reflection;
using System.Runtime.InteropServices; using System.Threading; using System.Windows.Forms;
static class Probe {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string c,string t);
 [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h,out uint k,out byte a,out uint f);
 [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int i);
 [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] static extern void mouse_event(uint f,uint x,uint y,uint d,IntPtr e);
 const BindingFlags F=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance;
 static object Get(string n){ return typeof(Program).GetField(n,F).GetValue(null); }
 static void Dump(string name, Bitmap b){ using(MemoryStream m=new MemoryStream()){ b.Save(m,ImageFormat.Png); string s=Convert.ToBase64String(m.ToArray()); for(int i=0;i<s.Length;i+=4000) Console.WriteLine("IMG "+name+" "+s.Substring(i,Math.Min(4000,s.Length-i))); } }
 static void State(string n){ IntPtr h=FindWindow("Windows.UI.Core.CoreWindow","New notification"); uint k,f; byte a=0; if(h!=IntPtr.Zero) GetLayeredWindowAttributes(h,out k,out a,out f); Console.WriteLine("STATE "+n+" hwnd="+(h!=IntPtr.Zero)+" alpha="+a+" ex="+(h==IntPtr.Zero?0:GetWindowLong(h,-20)).ToString("x")+" hidden="+Get("toastHidden")+" supported="+GlassToast.Supported+" X="+((Rectangle[])Get("closeButtons")).Length); }
 [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint a);
 static void Shot(Control ui,string name,Rectangle? only){ ui.Invoke((MethodInvoker)delegate{ State(name); Form[] g3=(Form[])Get("glassToasts"); Form[] all=new Form[]{(Form)Get("settings"),g3[0],g3[1],g3[2],(Form)Get("openToast")};
   foreach(Form f in all){ if(f.Visible) Console.WriteLine("FORM "+f.GetType().Name+" "+f.Bounds); SetWindowDisplayAffinity(f.Handle,0); } Thread.Sleep(120);
   Rectangle c=only??new Rectangle(Screen.PrimaryScreen.Bounds.Width-500,0,500,330); using(Bitmap b=new Bitmap(c.Width,c.Height,PixelFormat.Format24bppRgb)){ using(Graphics g=Graphics.FromImage(b)) g.CopyFromScreen(c.Location,Point.Empty,c.Size); foreach(Form f in all) SetWindowDisplayAffinity(f.Handle,0x11); Thread.Sleep(60); foreach(Form f in all) f.Refresh(); Dump(name,b);} }); }
 [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
 static void Diag(Control ui,string n){ ui.Invoke((MethodInvoker)delegate{ Form f=(Form)Get("openToast"); uint k,fl; byte a; GetLayeredWindowAttributes(f.Handle,out k,out a,out fl); IntPtr w=WindowFromPoint(Cursor.Position); var c=new System.Text.StringBuilder(200); var t=new System.Text.StringBuilder(200); GetClassName(w,c,200); GetWindowText(w,t,200); Console.WriteLine("STATE diag "+n+" visible="+f.Visible+" "+f.Bounds+" alpha="+a+" ex="+GetWindowLong(f.Handle,-20).ToString("x")+" mouse="+Cursor.Position+" under="+(w==f.Handle?"OPEN":w==((Form[])Get("glassToasts"))[0].Handle?"GLASS0":c+"|"+t)); }); }
 delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder t,int m);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,System.Text.StringBuilder t,int m);
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out RECT r);
 [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int a,out int v,int s);
 [StructLayout(LayoutKind.Sequential)] struct RECT{public int L,T,R,B;}
 static void Windows(){ EnumWindows(delegate(IntPtr w,IntPtr l){ var c=new System.Text.StringBuilder(200); var t=new System.Text.StringBuilder(200); GetClassName(w,c,200); GetWindowText(w,t,200); int k; DwmGetWindowAttribute(w,14,out k,4); RECT q; GetWindowRect(w,out q); if(IsWindowVisible(w)||c.ToString().Contains("CoreWindow")) Console.WriteLine("STATE WIN "+c+" | "+t+" vis="+IsWindowVisible(w)+" cloak="+k+" "+q.L+","+q.T+" "+(q.R-q.L)+"x"+(q.B-q.T)); return true; },IntPtr.Zero);
  IntPtr h=FindWindow("Windows.UI.Core.CoreWindow","New notification"); if(h==IntPtr.Zero) return; RECT z; GetWindowRect(h,out z);
  try{ foreach(System.Windows.Automation.AutomationElement e in System.Windows.Automation.AutomationElement.FromHandle(h).FindAll(System.Windows.Automation.TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition)) Console.WriteLine("STATE UIA "+e.Current.ControlType.ProgrammaticName+" id="+e.Current.AutomationId+" name="+e.Current.Name+" "+e.Current.BoundingRectangle); }catch(Exception x){Console.WriteLine("FAIL uia "+x.Message);}
  if(z.R>z.L&&z.B>z.T) using(Bitmap b=new Bitmap(z.R-z.L,z.B-z.T,PixelFormat.Format32bppRgb)){ using(Graphics g=Graphics.FromImage(b)){ IntPtr dc=g.GetHdc(); PrintWindow(h,dc,2); g.ReleaseHdc(dc);} Dump("print",b);} }
 static void Click(Control ui,string field,bool x){ Point at=Point.Empty; ui.Invoke((MethodInvoker)delegate{ object o=Get(field); GlassToast t=o as GlassToast??((GlassToast[])o)[0]; Rectangle a; if(x){ object c=typeof(GlassToast).GetField("card",F).GetValue(t); if(c==null){Console.WriteLine("STATE no card");return;} a=((ToastPicture.Card)c).Close; } else a=(Rectangle)typeof(GlassToast).GetField("arrow",F).GetValue(t); int m=(int)typeof(GlassToast).GetField("margin",F).GetValue(t); at=new Point(t.Left+m+a.X+a.Width/2,t.Top+m+a.Y+a.Height/2); Console.WriteLine("STATE click "+field+" "+a+" at "+at); }); SetCursorPos(at.X,at.Y); Thread.Sleep(250); Diag(ui,"before click"); mouse_event(2,0,0,0,IntPtr.Zero); Thread.Sleep(60); mouse_event(4,0,0,0,IntPtr.Zero); }
 [DllImport("user32.dll")] static extern void keybd_event(byte k,byte s,uint f,IntPtr e);
 static void AllowToasts(){ int build=int.Parse((string)Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuild","0")); Console.WriteLine("STATE build "+build); if(build<22000) return; for(int round=0;round<4;round++){ Thread.Sleep(4000); keybd_event(0x1B,0,0,IntPtr.Zero); keybd_event(0x1B,0,2,IntPtr.Zero); Thread.Sleep(1500); SetCursorPos(950,744); Thread.Sleep(300); mouse_event(2,0,0,0,IntPtr.Zero); Thread.Sleep(80); mouse_event(4,0,0,0,IntPtr.Zero); Thread.Sleep(3500); if(Bell()) break; } }
 static bool Bell(){ bool done=false;
  using(Bitmap b=new Bitmap(1,1)){ using(Graphics g=Graphics.FromImage(b)) g.CopyFromScreen(new Point(906,40),Point.Empty,new Size(1,1)); Color c=b.GetPixel(0,0); Console.WriteLine("STATE bell "+c); if(c.B>150&&c.R<90){ SetCursorPos(912,32); Thread.Sleep(300); mouse_event(2,0,0,0,IntPtr.Zero); Thread.Sleep(80); mouse_event(4,0,0,0,IntPtr.Zero); done=true; } }
  Thread.Sleep(1000); if(done){ keybd_event(0x1B,0,0,IntPtr.Zero); keybd_event(0x1B,0,2,IntPtr.Zero); Thread.Sleep(1500);} return done; }
 static Form Back(int kind){ Form f=null; ManualResetEvent ready=new ManualResetEvent(false); Thread t=new Thread(delegate(){ f=new Form(); f.FormBorderStyle=FormBorderStyle.None; f.Bounds=new Rectangle(Screen.PrimaryScreen.Bounds.Width-724,0,724,660); f.StartPosition=FormStartPosition.Manual; f.Tag=kind; f.TopMost=true;
   f.Paint+=delegate(object o,PaintEventArgs e){ Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; if((int)f.Tag==0){ using(Brush b=new LinearGradientBrush(f.ClientRectangle,Color.FromArgb(255,95,109),Color.FromArgb(43,26,122),70f)) g.FillRectangle(b,f.ClientRectangle); g.FillEllipse(Brushes.Gold,300,-40,170,170); g.FillEllipse(Brushes.MediumTurquoise,560,60,190,190); for(int i=0;i<8;i++) g.DrawLine(new Pen(Color.White,3),200+i*70,0,260+i*70,300);} else { g.Clear(Color.White); for(int i=0;i<40;i++) g.DrawString("line "+i+" of a plain white document with ordinary body text running across the whole of the page, end of the line here, and more words to fill it out",new Font("Segoe UI",10),Brushes.Black,10,i*20); } };
   f.Shown+=delegate{ready.Set();}; Application.Run(f);}); t.SetApartmentState(ApartmentState.STA); t.IsBackground=true; t.Start(); ready.WaitOne(); return f; }
 [STAThread] static void Main(){
  Thread d=new Thread(delegate(){ try{
    Thread.Sleep(4000); try{AllowToasts();}catch(Exception e){Console.WriteLine("FAIL dnd "+e.Message);} { Rectangle s=Screen.PrimaryScreen.Bounds; using(Bitmap b=new Bitmap(s.Width,s.Height,PixelFormat.Format24bppRgb)){ using(Graphics g=Graphics.FromImage(b)) g.CopyFromScreen(Point.Empty,Point.Empty,s.Size); using(Bitmap m=new Bitmap(b,s.Width/2,s.Height/2)) Dump("desktop",m);} } Console.WriteLine("STATE live="+typeof(SettingsForm).GetField("live",F).GetValue(Get("settings"))); Form back=Back(0); Form ui=(Form)Get("settings");
    ui.Invoke((MethodInvoker)delegate{Program.SendTest();}); 
    for(int i=0;i<40&&!(bool)Get("toastHidden");i++) Thread.Sleep(50); State("early"); Thread.Sleep(3500); Windows();
    Shot(ui,"color",null);
    back.Invoke((MethodInvoker)delegate{back.Tag=1;back.Invalidate();}); Thread.Sleep(500); Shot(ui,"paper",null);
    Thread.Sleep(7000); back.Invoke((MethodInvoker)delegate{back.Tag=0;back.Invalidate();}); ui.Invoke((MethodInvoker)delegate{Program.SendTest();}); for(int i=0;i<200&&!((Form[])Get("glassToasts"))[0].Visible;i++) Thread.Sleep(15); Thread.Sleep(760); Shot(ui,"glow",null); Thread.Sleep(500); Shot(ui,"glowfade",null); Thread.Sleep(1000); Click(ui,"glassToasts",false); Thread.Sleep(1200); Diag(ui,"opened"); SetCursorPos(5,5); Thread.Sleep(8000); Diag(ui,"8s"); Click(ui,"openToast",false); Thread.Sleep(500); Diag(ui,"collapsed"); Click(ui,"openToast",false); Thread.Sleep(500); Diag(ui,"reopened"); Shot(ui,"open",null); Thread.Sleep(1000); Shot(ui,"later",null);
    ui.Invoke((MethodInvoker)delegate{Program.SendTest();}); Thread.Sleep(3000); Shot(ui,"stack",new Rectangle(Screen.PrimaryScreen.Bounds.Width-500,0,500,500));
    Click(ui,"openToast",false); Thread.Sleep(600); Diag(ui,"c2"); Shot(ui,"collapsed",null); Click(ui,"openToast",true); Thread.Sleep(600); Diag(ui,"x"); Shot(ui,"dismissed",null);
    Rectangle[] xs=(Rectangle[])Get("closeButtons"); if(xs.Length>0){ SetCursorPos(xs[0].X+xs[0].Width/2,xs[0].Y+xs[0].Height/2); Thread.Sleep(300); State("overX"); mouse_event(2,0,0,0,IntPtr.Zero); mouse_event(4,0,0,0,IntPtr.Zero); Thread.Sleep(1500); State("afterX"); Shot(ui,"closed",null);} 
    SetCursorPos(5,5); back.Invoke((MethodInvoker)delegate{back.Tag=0;back.Invalidate();});
    ui.Invoke((MethodInvoker)delegate{ Program.ToastFrost=10; Program.Glow=40; Program.ApplySettings(); Program.SendTest(); }); for(int i=0;i<200&&!((Form[])Get("glassToasts"))[0].Visible;i++) Thread.Sleep(15); Thread.Sleep(760); Shot(ui,"clear",null);
    back.Invoke((MethodInvoker)delegate{back.TopMost=false;}); ui.Invoke((MethodInvoker)delegate{typeof(Program).GetMethod("ShowSettings",F).Invoke(null,null);}); Thread.Sleep(800); Shot(ui,"settings",new Rectangle(280,20,460,700));
    ui.Invoke((MethodInvoker)delegate{Program.CheckForUpdates(true);}); Thread.Sleep(5000); foreach(Form f in new Form[]{ui}) Shot(ui,"update",new Rectangle(280,20,460,700));
   }catch(Exception e){Console.WriteLine("FAIL "+e);} Environment.Exit(0); }); d.IsBackground=true; d.Start();
  typeof(Program).GetMethod("Main",F).Invoke(null,new object[]{new string[]{"/tray"}}); }
}
