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
 static void State(string n){ IntPtr h=FindWindow("Windows.UI.Core.CoreWindow","New notification"); uint k,f; byte a=0; if(h!=IntPtr.Zero) GetLayeredWindowAttributes(h,out k,out a,out f); Console.WriteLine("STATE "+n+" hwnd="+(h!=IntPtr.Zero)+" alpha="+a+" ex="+(h==IntPtr.Zero?0:GetWindowLong(h,-20)).ToString("x")+" hidden="+Get("toastHidden")+" failed="+Get("glassFailed")+" supported="+GlassToast.Supported+" X="+((Rectangle[])Get("closeButtons")).Length); }
 static void Shot(Control ui,string name,Rectangle? only){ ui.Invoke((MethodInvoker)delegate{ State(name); Rectangle s=Screen.PrimaryScreen.Bounds; Bitmap b=new Bitmap(s.Width,s.Height,PixelFormat.Format24bppRgb); using(Graphics g=Graphics.FromImage(b)){ g.CopyFromScreen(Point.Empty,Point.Empty,s.Size);
   Form[] all=(Form[])Get("glassToasts"); foreach(Form f in new Form[]{(Form)Get("settings"),all[0],all[1],all[2]}) if(f.Visible){ Console.WriteLine("FORM "+f.GetType().Name+" "+f.Bounds); using(Bitmap w=new Bitmap(f.Width,f.Height)){ f.DrawToBitmap(w,new Rectangle(Point.Empty,f.Size)); g.DrawImageUnscaled(w,f.Location);} } }
   Rectangle c=only??new Rectangle(524,0,500,240); using(Bitmap o=b.Clone(c,PixelFormat.Format24bppRgb)) Dump(name,o); }); }
 static Form Back(int kind){ Form f=null; ManualResetEvent ready=new ManualResetEvent(false); Thread t=new Thread(delegate(){ f=new Form(); f.FormBorderStyle=FormBorderStyle.None; f.Bounds=new Rectangle(300,0,724,660); f.StartPosition=FormStartPosition.Manual; f.Tag=kind; f.TopMost=true;
   f.Paint+=delegate(object o,PaintEventArgs e){ Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; if((int)f.Tag==0){ using(Brush b=new LinearGradientBrush(f.ClientRectangle,Color.FromArgb(255,95,109),Color.FromArgb(43,26,122),70f)) g.FillRectangle(b,f.ClientRectangle); g.FillEllipse(Brushes.Gold,300,-40,170,170); g.FillEllipse(Brushes.MediumTurquoise,560,60,190,190); for(int i=0;i<8;i++) g.DrawLine(new Pen(Color.White,3),200+i*70,0,260+i*70,300);} else { g.Clear(Color.White); for(int i=0;i<40;i++) g.DrawString("line "+i+" of a plain white document with ordinary body text running across the whole of the page, end of the line here, and more words to fill it out",new Font("Segoe UI",10),Brushes.Black,10,i*20); } };
   f.Shown+=delegate{ready.Set();}; Application.Run(f);}); t.SetApartmentState(ApartmentState.STA); t.IsBackground=true; t.Start(); ready.WaitOne(); return f; }
 [STAThread] static void Main(){
  Thread d=new Thread(delegate(){ try{
    Thread.Sleep(4000); Console.WriteLine("STATE live="+typeof(SettingsForm).GetField("live",F).GetValue(Get("settings"))); Form back=Back(0); Form ui=(Form)Get("settings");
    ui.Invoke((MethodInvoker)delegate{Program.SendTest();}); 
    for(int i=0;i<40&&!(bool)Get("toastHidden");i++) Thread.Sleep(50); State("early"); Thread.Sleep(1800);
    Shot(ui,"color",null);
    back.Invoke((MethodInvoker)delegate{back.Tag=1;back.Invalidate();}); Thread.Sleep(500); Shot(ui,"paper",null);
    Rectangle[] xs=(Rectangle[])Get("closeButtons"); if(xs.Length>0){ SetCursorPos(xs[0].X+xs[0].Width/2,xs[0].Y+xs[0].Height/2); Thread.Sleep(300); State("overX"); mouse_event(2,0,0,0,IntPtr.Zero); mouse_event(4,0,0,0,IntPtr.Zero); Thread.Sleep(1500); State("afterX"); Shot(ui,"closed",null);} 
    SetCursorPos(5,5); back.Invoke((MethodInvoker)delegate{back.Tag=0;back.Invalidate();});
    ui.Invoke((MethodInvoker)delegate{ Program.Opacity=30; Program.ApplySettings(); Program.SendTest(); }); Thread.Sleep(3500); Shot(ui,"clear",null);
    back.Invoke((MethodInvoker)delegate{back.TopMost=false;}); ui.Invoke((MethodInvoker)delegate{typeof(Program).GetMethod("ShowSettings",F).Invoke(null,null);}); Thread.Sleep(800); Shot(ui,"settings",new Rectangle(280,40,460,680));
    ui.Invoke((MethodInvoker)delegate{Program.CheckForUpdates(true);}); Thread.Sleep(5000); foreach(Form f in new Form[]{ui}) Shot(ui,"update",new Rectangle(280,40,460,680));
   }catch(Exception e){Console.WriteLine("FAIL "+e);} Environment.Exit(0); }); d.IsBackground=true; d.Start();
  typeof(Program).GetMethod("Main",F).Invoke(null,new object[]{new string[]{"/tray"}}); }
}
